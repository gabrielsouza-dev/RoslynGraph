# RoslynGraph

Transforma uma solução C# em um **grafo navegável** (tipos, membros, chamadas, dependências e arquivos de configuração)
usando a análise semântica do Roslyn. O objetivo é dar a agentes de código (LLMs) um contexto preciso e econômico.
Em vez de ler arquivos inteiros, o agente pergunta ao grafo e lê só o código que importa.

Pode ser usado de três formas:

- **Servidor MCP** (`RoslynGraph.Mcp`): ferramentas para Claude Code, Claude Desktop ou qualquer cliente MCP. Veja **[docs/mcp.md](docs/mcp.md)**.
- **CLI** (`RoslynGraphCLI`): REPL ou comando único, com saída em JSON.
- **Biblioteca** (`RoslynGraph`): API em C# para construir e consultar o grafo, extensível por plugins.

## Funcionalidades

- Nós para projetos, namespaces, classes, interfaces, structs, records, enums, delegates, métodos, construtores,
  propriedades, campos, eventos e top-level statements.
- Arestas `invokes`, `creates`, `inherits`, `implements`, `uses` (tipos na assinatura e no primary constructor), `accesses`,
  `depends-on` e `reads-config`, resolvidas semanticamente (overloads, genéricos, extension methods, entre projetos).
- **Arquivos não-C#:** JSON (ex.: `appsettings.json`) vira uma hierarquia navegável `projeto → pasta → arquivo → chave`,
  com segredos mascarados. As leituras `config["A:B"]`, `GetSection`, `GetValue` e `GetConnectionString` são ligadas às chaves.
- Ids legíveis e estáveis (`Shop.OrderService.Place(decimal)`, `json:App/appsettings.json#Logging:LogLevel`) com resolução por nome simples.
- Busca ranqueada, navegação hierárquica, vizinhança com direção, profundidade e filtro, código sob demanda.
- Plugin **SemanticGraph**: camadas arquiteturais (Domain/Application/Infrastructure/Presentation/Shared) e violações de dependência.
- **MSBuild/NuGet:** propriedades e `PackageReference` dos `.csproj`/`.props` viram nós; pacotes ficam em `packages` com
  arestas `depends-on` (e versões divergentes visíveis); `ProjectReference` vira `depends-on` entre projetos.
- **Options pattern:** `Configure<T>(GetSection("X"))`, `AddOptions<T>().Bind/BindConfiguration`, `Get<T>()` e `Bind(obj)` ligam as
  propriedades de `T` às chaves `X:Propriedade`; seções guardadas em locais/campos mantêm o prefixo.
- Arestas `accesses` para leitura/escrita de propriedades, indexadores e campos da solução.
- **Atualização incremental** (`refresh`): só documentos alterados e dependentes são reanalisados.
- Cache JSON versionado em `.roslyngraph/`.

## Início rápido

```bash
dotnet build RoslynGraphCLI.slnx
dotnet restore samples/SampleApp/SampleApp.slnx

# CLI
dotnet run --project RoslynGraphCLI -- --path=samples/SampleApp/SampleApp.slnx
> search order
> in Sample.Domain.Order.AddLine(string, int, decimal)
> config Orders
> violations

# Comando único
dotnet run --project RoslynGraphCLI -- --path=samples/SampleApp/SampleApp.slnx "--command=children"

# Servidor MCP (Claude Code)
dotnet publish RoslynGraph.Mcp -c Release -o ./artifacts/mcp
claude mcp add roslyngraph -- dotnet ./artifacts/mcp/roslyngraph-mcp.dll --path=samples/SampleApp/SampleApp.slnx
```

## Uso como biblioteca

```csharp
using RoslynGraph.Hosting;
using RoslynGraph.Querying;
using RoslynGraph.Plugins.SemanticGraph;

await using var session = RoslynGraphHost.CreateBuilder()
    .Configure(o => o.IncludeMemberBodies = false)   // padrão: código lido sob demanda
    .AddSemanticGraph()                              // plugin opcional
    .Build();

await session.LoadAsync("MySolution.slnx");          // .sln, .slnx, .slnf ou .csproj

var hits    = session.Query.Search(new SearchRequest { Query = "OrderService", Limit = 10 });
var callers = session.Query.GetNeighbors(new NeighborRequest { Id = "My.OrderService.Place(decimal)", Direction = EdgeDirection.Incoming });
var source  = await session.GetSourceAsync("My.OrderService.Place(decimal)");
await session.SaveAsync();                           // .roslyngraph/MySolution.slnx.graph.json
```

## Estrutura

| Projeto | Papel |
|---|---|
| `RoslynGraph` | núcleo: modelo, construção, documentos, consultas, persistência, `GraphSession` |
| `RoslynGraph.Plugins.SemanticGraph` | plugin de camadas arquiteturais |
| `RoslynGraph.Mcp` | servidor MCP (stdio) |
| `RoslynGraphCLI` | CLI |
| `RoslynGraph.Tests` | testes xUnit (unitários, integração MSBuild, E2E MCP) |
| `samples/SampleApp` | solução de exemplo/fixture |

## Documentação

- [Arquitetura](docs/architecture/overview.md): conceito, componentes, fluxo, modelo do grafo, pontos de extensão.
- [ADR-001: documentos não-C#](docs/architecture/adr-001-documentos-nao-csharp.md): viabilidade, decisão e como adicionar formatos.
- [Servidor MCP](docs/mcp.md): instalação, configuração no Claude Code/Desktop e referência das ferramentas.
- [Testes e TDD](docs/testing.md): estratégia e o que cada parte crítica garante.
- [Defeitos corrigidos](docs/defects.md): análise do código anterior.

## Requisitos

.NET SDK 10. A solução analisada precisa estar restaurada (`dotnet restore`).
Pacotes: `Microsoft.CodeAnalysis.CSharp.Workspaces`, `Microsoft.CodeAnalysis.Workspaces.MSBuild` (5.3) e `ModelContextProtocol` (2.4).

## Próximos passos

`[ConfigurationKeyName]`, expansão de `$(Propriedades)` MSBuild, provedores YAML/Markdown/`.resx`. Veja `docs/testing.md`.

## Licença

MIT. Veja [LICENSE](./LICENSE).
