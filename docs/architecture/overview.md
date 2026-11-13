# Arquitetura do RoslynGraph

## Conceito

O RoslynGraph transforma uma solução C# em um **grafo navegável** para dar contexto a agentes de código (LLMs).
Em vez de despejar arquivos inteiros no contexto, o agente consulta o grafo para responder perguntas como
"onde está X?", "quem chama X?", "o que X usa?" e "quem lê a chave `Orders:MaxItems`?". Só depois disso
ele busca o código dos poucos nós que realmente importam.

A análise é **semântica** (Roslyn `SemanticModel`), não textual. Os ids são nomes totalmente qualificados,
as chamadas são resolvidas para a declaração real (overloads, genéricos, extension methods) e as relações
atravessam projetos da mesma solução.

Além de C#, arquivos do projeto como `appsettings.json` entram no grafo como hierarquias navegáveis, e as leituras
de configuração no código são ligadas às chaves correspondentes. Veja a
[ADR-001](adr-001-documentos-nao-csharp.md).

## Componentes

```mermaid
flowchart LR
    subgraph Front-ends
        CLI[RoslynGraphCLI<br/>REPL / --command]
        MCP[RoslynGraph.Mcp<br/>servidor stdio]
    end

    subgraph Núcleo [RoslynGraph]
        Host[Hosting<br/>RoslynGraphBuilder → GraphSession]
        Load[Building<br/>ISolutionLoader]
        Build[Building<br/>GraphBuilder]
        CS[CSharpDocumentExtractor]
        Docs[Documents<br/>IDocumentNodeProvider<br/>JsonDocumentNodeProvider]
        Link[ConfigurationLinker]
        Model[Model<br/>CodeGraph / GraphNode / GraphEdge]
        Query[Querying<br/>GraphQuery]
        Store[Persistence<br/>GraphJsonStore]
    end

    subgraph Plugins
        Sem[SemanticGraph<br/>SemanticGraphEnricher<br/>LayerAnalysis]
    end

    CLI --> Host
    MCP --> Host
    Host --> Load --> Build
    Build --> CS & Docs --> Link
    Build -- IGraphEnricher --> Sem
    Build --> Model
    Host --> Query --> Model
    Host --> Store --> Model
    MCP -. ferramentas do plugin .-> Sem
```

| Projeto | Responsabilidade |
|---|---|
| `RoslynGraph` | Núcleo: modelo, construção, documentos, consultas, persistência e a fachada `GraphSession`. Não escreve em `Console`. |
| `RoslynGraph.Plugins.SemanticGraph` | Plugin de exemplo/referência: classifica tipos em camadas (Domain/Application/...) e detecta violações. |
| `RoslynGraph.Mcp` | Servidor MCP (stdio) que expõe as consultas como ferramentas para LLMs. |
| `RoslynGraphCLI` | CLI fina sobre a mesma `GraphSession` (REPL e comando único). |
| `RoslynGraph.Tests` | Testes unitários (AdhocWorkspace, em memória) e de integração (MSBuild + MCP E2E). |
| `samples/SampleApp` | Solução de exemplo: fixture dos testes de integração e demonstração. |

### Pastas do núcleo

| Pasta | Conteúdo |
|---|---|
| `Model/` | `GraphNode`, `GraphEdge`, `CodeGraph` (índices), `NodeKinds`, `EdgeKinds`, `NodeIds`, `SymbolIds`. |
| `Building/` | `BuildState` (estado incremental), `GraphBuildOptions`, `ISolutionLoader` (MSBuild / em memória), `GraphBuilder` (pipeline), `CSharpDocumentExtractor`, `ConfigurationKeyExtractor`, `IGraphEnricher`. |
| `Documents/` | `IDocumentNodeProvider`, `JsonDocumentNodeProvider`, `MsBuildProjectNodeProvider` (+ `PackageVersionEnricher`), `ProjectFileScanner`, `ConfigurationLinker`. |
| `Querying/` | `GraphQuery`: resolução de ids, busca ranqueada, vizinhança (BFS), filhos, overview. |
| `Persistence/` | `GraphJsonStore`: cache JSON versionado em `.roslyngraph/`, com escrita atômica. |
| `Hosting/` | `RoslynGraphBuilder` (configuração fluente) e `GraphSession` (carregar, consultar, ler código, salvar). |


## Fluxo de construção

```mermaid
sequenceDiagram
    participant FE as Front-end (CLI/MCP)
    participant S as GraphSession
    participant L as ISolutionLoader
    participant B as GraphBuilder
    participant E as Enrichers

    FE->>S: LoadAsync(path, mode)
    alt PreferCache e existe .roslyngraph/*.graph.json
        S-->>FE: grafo do cache
    else
        S->>L: LoadAsync(path) — MSBuildWorkspace
        L-->>S: Solution + diagnósticos
        S->>B: BuildAsync(solution)
        B->>B: nós solução/projeto
        B->>B: C# por documento (paralelo) → fragmentos
        B->>B: arquivos não-C# → provedores → fragmentos
        B->>B: merge determinístico + ConfigurationLinker
        B->>E: EnrichAsync (falha vira diagnóstico)
        B-->>S: GraphBuildResult
        S->>S: publica snapshot imutável (troca atômica)
    end
    FE->>S: Query.Search / GetNeighbors / GetSourceAsync ...
```

- **Paralelismo:** cada documento C# gera um `GraphFragment` independente (`Parallel.ForEachAsync`). Os fragmentos
  são mesclados na ordem (projeto, caminho), então a saída é determinística.
- **Concorrência:** carregamentos são serializados por um `SemaphoreSlim`. Consultas leem um snapshot publicado
  atomicamente e podem rodar em paralelo, inclusive durante uma recarga (enquanto ela não termina, o snapshot anterior continua valendo).
- **Incremental:** `GraphSession.RefreshAsync` (MCP `refresh_graph`, CLI `refresh`) usa o `BuildState` guardado na carga
  (fragmento + carimbo de cada documento). Reanalisa só os documentos C# alterados e os dependentes, aplica o texto novo
  com `Solution.WithDocumentText` e remonta o grafo a partir dos fragmentos, clonando os nós para não vazar estado de
  linker/enrichers. JSON/MSBuild são sempre relidos. Arquivo `.cs` novo/removido ou `.csproj`/`.sln` alterado → rebuild completo.
- **Ciclo de vida:** o `MSBuildWorkspace` fica vivo enquanto o snapshot correspondente estiver publicado e é descartado
  na troca ou no `DisposeAsync`.

## Modelo do grafo

Existe um único tipo de nó (`GraphNode`). O que diferencia um nó de outro é o `Kind` (string extensível) e o dicionário `Properties`.
Isso substitui a hierarquia polimórfica antiga e permite que plugins e provedores criem novos tipos de nó sem
mexer em discriminadores de JSON.

### Hierarquia (`ParentId`), navegável com `list_children`

```
solution
├── project:Sample.App
│   ├── folder:Sample.App/Config
│   │   └── file:Sample.App/Config/features.json
│   │       └── json:Sample.App/Config/features.json#flags → #flags:0 → #flags:0:name
│   └── file:Sample.App/appsettings.json
│       └── json:Sample.App/appsettings.json#Logging → #Logging:LogLevel → #Logging:LogLevel:Default
├── packages
│   └── package:Microsoft.Extensions.Configuration.Json   (version "10.0.0"; ← depends-on de project:Sample.App)
└── namespace:Sample
    ├── packages
│   └── package:Microsoft.Extensions.Configuration.Json   (version "10.0.0"; ← depends-on de project:Sample.App)
└── namespace:Sample.Domain
        └── Sample.Domain.Order                       (class)
            ├── Sample.Domain.Order.Order(System.Guid) (constructor)
            ├── Sample.Domain.Order.Total              (property)
            └── Sample.Domain.Order.AddLine(string, int, decimal) (method)
```

Há duas árvores: uma **lógica** (namespaces → tipos → membros) e uma **física** (projeto → pastas → arquivos → chaves).
Os nós C# têm `Project` e `Location` (arquivo + linhas), o que permite ir de uma árvore para a outra.

### Ids

| Tipo | Formato | Exemplo |
|---|---|---|
| Símbolo C# | nome qualificado + tipos dos parâmetros | `Sample.Domain.Order.AddLine(string, int, decimal)` |
| Genérico | definição original | `Shop.Repo<T>.Find(System.Func<T, bool>)` |
| Namespace | `namespace:` | `namespace:Sample.Domain` (global: `namespace:<global>`) |
| Projeto | `project:` | `project:Sample.App` |
| Pasta / arquivo | `folder:` / `file:` + caminho relativo ao projeto | `file:Sample.App/appsettings.json` |
| Chave JSON | `json:<projeto>/<arquivo>#<caminho:com:dois-pontos>` | `json:Sample.App/appsettings.json#Logging:LogLevel` |
| MSBuild | `msbuild:<projeto>/<arquivo>#Property:<Nome>` / `#PackageReference:<Id>` | `msbuild:Sample.App/Sample.App.csproj#Property:OutputType` |
| Pacote NuGet | `package:` (filho de `packages`) | `package:Microsoft.Extensions.Configuration.Json` |

`StableId` é um hash SHA-256 truncado (16 hex) do id. É determinístico entre varreduras.

### Arestas

| Kind | Significado |
|---|---|
| `invokes` | membro chama método/construtor/acessor |
| `creates` | membro instancia tipo (`new T()`, `new()`) |
| `inherits` | tipo herda de classe base (exceto `object`) |
| `implements` | tipo implementa interface (diretas) |
| `uses` | tipo da solução aparece na assinatura (parâmetros, retorno, campo, propriedade, primary constructor) |
| `accesses` | membro lê/escreve propriedade, indexador ou campo **da solução** (alvos da BCL são omitidos para reduzir ruído; `nameof` não conta) |
| `depends-on` | projeto → projeto (`ProjectReference`, via Roslyn) e projeto → `package:X` (`PackageReference`, externo) |
| `reads-config` | código lê chave de configuração existente em `appsettings*.json`; no options pattern, também tipo → seção e propriedade → `Seção:Propriedade` |

`IsExternal = true` indica que o alvo está fora do código-fonte da solução (BCL/NuGet). Nesse caso normalmente
não existe nó para o alvo.

## Pontos de extensão

| Extensão | Interface | Registro |
|---|---|---|
| Novo formato de arquivo (YAML, XML, Markdown...) | `IDocumentNodeProvider` | `builder.AddDocumentProvider(...)` |
| Análise pós-construção (camadas, métricas, convenções) | `IGraphEnricher` | `builder.AddEnricher(...)` ou extensão `AddXxx()` |
| Outra origem de solução (IDE, workspace customizado) | `ISolutionLoader` | `builder.UseSolutionLoader(...)` |
| Novo front-end | consome `GraphSession` | — |
| Novas ferramentas MCP | classe `[McpServerToolType]` recebendo `GraphSession` | descoberta automática (`WithToolsFromAssembly`) |

Exemplo de plugin:

```csharp
public sealed class TodoEnricher : IGraphEnricher
{
    public string Name => "todo";
    public Task EnrichAsync(GraphEnrichmentContext ctx, CancellationToken ct)
    {
        foreach (var node in ctx.Graph.Nodes.Where(n => n.IsCodeSymbol && n.Location != null))
        {
            // ... ler o trecho, marcar node.Set("todo", "true")
        }
        return Task.CompletedTask;
    }
}

await using var session = RoslynGraphHost.CreateBuilder()
    .Configure(o => o.IncludeMemberBodies = false)
    .AddSemanticGraph()
    .AddEnricher(new TodoEnricher())
    .Build();
await session.LoadAsync("MySolution.slnx");
var callers = session.Query.GetNeighbors(new() { Id = "My.Service.Run()", Direction = EdgeDirection.Incoming });
```

## Decisões principais

1. **Nó genérico em vez de hierarquia polimórfica.** O modelo antigo tinha `DeclarationNode` com subclasses
   e `[JsonDerivedType]`, e o plugin quebrava a serialização (D-24). Com `Kind` + `Properties` qualquer extensão funciona.
2. **Enrichers em vez de Channels.** O desenho antigo do plugin (engine paralela ouvindo canais) nunca chegou a funcionar
   (D-11). Um pipeline sequencial pós-build é mais simples, determinístico e testável.
3. **Código sob demanda.** Corpos de métodos não ficam no grafo por padrão (`IncludeMemberBodies = false`). `get_source`
   lê do disco. Isso mantém o JSON e as respostas pequenas.
4. **Bibliotecas não escrevem em stdout.** Requisito do transporte stdio do MCP (D-10).
5. **Cache explícito.** O grafo é salvo em `.roslyngraph/<nome>.<ext>.graph.json` com versão de schema e nunca no caminho da solução (D-01).

## Limitações conhecidas

- Fluxo de dados limitado: chaves de configuração precisam ser constantes. Seções guardadas em locais (inicializador) e
  em campos/propriedades (inicializador ou atribuição em construtor) são seguidas; parâmetros e valores vindos de outros
  métodos não. O options pattern (`Configure<T>`, `AddOptions<T>().Bind/BindConfiguration`, `Get<T>()`, `Bind(obj)`) liga as
  propriedades públicas de `T` (inclusive aninhadas e herdadas) a `Seção:Propriedade`. `[ConfigurationKeyName]` ainda não é lido.
- Lambdas e funções locais são atribuídas ao membro que as contém.
- Arquivos não-C# vêm da varredura do diretório do projeto (o Roslyn não expõe itens `Content`/`None`). Arquivos
  incluídos de fora do diretório só entram se forem `AdditionalFiles`.
- Análise incremental (`refresh`) usa data de modificação + tamanho do arquivo e reanalisa os documentos alterados
  mais os que tinham arestas para nós deles. Mudanças que alteram o binding em documentos **sem** aresta prévia para o
  arquivo editado (ex.: novo overload mais específico capturando chamadas de outro arquivo) só aparecem num `reload`.
