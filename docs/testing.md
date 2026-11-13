# Estratégia de testes e TDD

## Como rodar

```bash
dotnet test RoslynGraph.Tests                                   # tudo (~20 s)
dotnet test RoslynGraph.Tests --filter "Category!=Integration"  # só unitários (~3 s), para o ciclo TDD
dotnet test RoslynGraph.Tests --filter "Category=Integration"   # MSBuild real + servidor MCP E2E
dotnet test RoslynGraph.Tests --filter "FullyQualifiedName~ConfigurationLink"  # um grupo
```

Os testes de integração rodam `dotnet restore` em `samples/SampleApp` (precisa de acesso ao NuGet na 1ª vez).

## Pirâmide

| Camada | Onde | Como | Custo |
|---|---|---|---|
| Unitário | `Model/`, `Building/`, `Documents/`, `Querying/`, `Persistence/`, `Hosting/`, `Plugins/`, `Mcp/`, `Cli/` | Solução **em memória** (`Support/TestSolution` + `AdhocWorkspace`). Código C# inline, arquivos JSON em diretório temporário. | ms |
| Integração | `Integration/SampleSolutionTests` | `MSBuildWorkspace` real em `samples/SampleApp` (2 projetos, pacote NuGet, top-level statements, appsettings). | segundos |
| E2E | `Integration/McpServerE2ETests` | Sobe `roslyngraph-mcp.dll` como processo filho e conversa via stdio com o **cliente oficial** do SDK MCP. | segundos |

`TestSolution` é o fixture central:

```csharp
using var ts = new TestSolution()
    .Project("Lib", ("Lib.cs", "namespace L; public class Util { ... }"))
    .ProjectWithRefs("App", ["Lib"], ("App.cs", "..."))
    .File("App", "appsettings.json", "{ ... }");        // arquivo não-C# no disco
var graph = await ts.BuildGraphAsync(b => b.AddSemanticGraph().Configure(o => o.RedactSecrets = false));
```

## Ciclo TDD adotado

1. **Vermelho.** Escreva o teste do comportamento esperado (ou do defeito) e rode só ele
   (`--filter "FullyQualifiedName~NomeDoTeste"`). Confirme que falha **pelo motivo certo**: um assert falhando, não um erro de compilação de outra coisa.
2. **Verde.** Implemente o mínimo para passar.
3. **Refatorar.** Com a suíte unitária verde, limpe. Rode a suíte inteira antes de commitar.
4. **Commit** com prefixo (`fix:`/`feat:`/`test:`) e o teste junto da correção.

Todo defeito corrigido ganha um teste com o comentário `// Regressão D-XX: <o que acontecia>`, ligado a
[`defects.md`](defects.md). Exemplos do ciclo completo nesta refatoração: D-21 (top-level statements),
D-22 (seção em variável local) e D-23 (primary constructor). Os três apareceram ao rodar a solução de exemplo, foram
reproduzidos primeiro em teste unitário (vermelho) e depois corrigidos.

## O que cada parte crítica precisa garantir

### Ids (`SymbolIds`, `NodeIds`): contrato público
São usados pela LLM entre chamadas e pelo cache. **Mudar o formato é breaking change:** suba `GraphJsonStore.SchemaVersion`.
- Overloads distintos; genéricos/extensões apontam para a declaração (`Box<T>.Get(T)`, `Ext.Twice(int)`).
- `GetParentCandidate` respeita `()`, `<>` e `[]`.
- `StableId` determinístico.
- *Ao estender:* tuplas nomeadas, `ref`/`out`/`params`, operadores, indexadores (`this[]`), tipos aninhados genéricos.

### Extração C# (`CSharpDocumentExtractor`)
- Cada símbolo vira um nó **uma vez** (aninhados, partial, multi-target).
- `Location` aponta para as linhas certas (é o que `get_source` usa).
- Arestas resolvem para ids existentes no grafo quando o alvo está na solução; `IsExternal` só para fora da solução.
- Build determinístico (mesma entrada, mesma ordem de nós/arestas): teste `Build_is_deterministic`.
- *Ao estender:* escreva primeiro o teste com o menor C# possível que exercite o caso (ex.: `record struct`,
  `partial` em projetos diferentes, local functions, `await foreach`, `using` declarations, source generators).

### Documentos (`IDocumentNodeProvider`, `JsonDocumentNodeProvider`, `ProjectFileScanner`)
- Hierarquia `project → folder → file → chaves`, com ids no formato documentado.
- Conteúdo inválido **não derruba** o build (`parseError`).
- Limites (profundidade, nós por arquivo, tamanho de valor) respeitados.
- Segredos mascarados por padrão. Esse teste nunca deve ser relaxado sem decisão explícita.
- `bin/obj/node_modules` e arquivos gerados ignorados; arquivo pertence ao projeto mais profundo.
- *Novo provedor:* copie `JsonDocumentProviderTests` como modelo (estrutura, erro, limites, `CanHandle`).

### Link de configuração (`ConfigurationKeyExtractor`, `ConfigurationLinker`)
- Cada forma suportada tem um teste (`[]`, `GetSection` encadeado, `GetValue`, `GetConnectionString`, constante, local).
- Case-insensitive; chave inexistente vira `unresolvedConfigKeys`, nunca aresta pendurada.
- O shim de `Microsoft.Extensions.Configuration` no teste evita depender do pacote. Mantenha os nomes completos iguais aos reais.
- *Próximos casos (TDD):* `IOptions<T>` + `Configure<T>(GetSection("X"))` → ligar propriedades de `T` a `X:Prop`;
  `[ConfigurationKeyName]`; campos `readonly` inicializados no construtor.

### Consultas (`GraphQuery`)
- Ranking: id exato > nome exato > prefixo > contém. Multi-termo exige todos.
- Paginação estável (`Total` igual entre páginas, sem sobreposição).
- Vizinhança: direção, filtro de tipo, profundidade e `Limit` com `Truncated`.
- `Resolve`: exato → prefixo implícito → nome único (tipo vence construtor) → ancestral → sugestões.

### Persistência (`GraphJsonStore`)
- **Nunca** escreve no caminho da solução (D-01): teste parametrizado com `.sln`/`.slnx`/`.csproj`.
- Round-trip preserva tudo que as ferramentas usam (propriedades, parâmetros, location, índices).
- Versão de schema desconhecida é rejeitada.

### Sessão (`GraphSession`)
- Consulta sem carga dá erro claro.
- Cargas concorrentes não duplicam trabalho; cache (`PreferCache`) não chama o loader.
- Enricher com falha vira diagnóstico.
- *Ao estender (ex.: análise incremental):* teste primeiro que um documento alterado atualiza só os nós dele
  e que consultas concorrentes durante a recarga continuam vendo o snapshot antigo.

### Incremental (`BuildState`, `GraphBuilder.RefreshAsync`, `GraphSession.RefreshAsync`)
- Sem mudanças → nada reanalisado e grafo idêntico.
- Documento alterado → só ele (e dependentes) reanalisado; renomeação remove o nó antigo e reanalisa quem o chamava.
- `.cs` novo/removido, `.csproj`/`.sln` alterado → rebuild completo.
- Estado derivado (ex.: `unresolvedConfigKeys`) é recalculado: nós são clonados a cada montagem.
- Nos testes, force o carimbo com `File.SetLastWriteTimeUtc(..., +5s)`: a gravação rápida pode cair no mesmo tick.
- Coberto em memória (`IncrementalRefreshTests`) e com MSBuild real numa cópia do exemplo (`IncrementalMsBuildTests`).

### Ferramentas MCP (`GraphTools`, `SemanticTools`)
- Toda ferramenta tem nome `snake_case` e `[Description]` (teste por reflexão).
- Erros voltam como JSON `{"error", "suggestions"}`, nunca exceção crua. A LLM precisa conseguir se corrigir.
- Listagens não incluem corpo de código (economia de tokens).
- E2E: nada além do protocolo em stdout.
- *Nova ferramenta:* teste de contrato do JSON em `GraphToolsTests` + uma chamada no E2E.

## Observações para continuar com TDD

- Mantenha os unitários abaixo de ~5 s: use `TestSolution` e não MSBuild. Só vá para `Integration` o que depende de MSBuild/processo.
- Um teste deve falhar por **um** motivo: prefira vários `[Fact]` pequenos a um teste grande com muitos asserts independentes.
- Para bug achado em uso real: reproduza primeiro em `TestSolution` com o menor código possível. Se só reproduzir
  com MSBuild, adicione um caso em `samples/SampleApp` + `SampleSolutionTests`.
- Ao mudar o formato de id/aresta: atualize `docs/architecture/overview.md`, `ServerArguments.Instructions` (o que a LLM lê)
  e `SchemaVersion`, e rode o E2E.
- Lacunas conhecidas, boas candidatas para os próximos ciclos: `[ConfigurationKeyName]`, chaves vindas de parâmetros,
  expansão de `$(Propriedades)` MSBuild, `Directory.Packages.props` fora dos projetos, invalidação incremental por mudança
  de binding sem aresta prévia, timeout/cancelamento em `load_solution` para soluções grandes.
