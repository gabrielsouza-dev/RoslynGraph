# CLAUDE.md

Guia para agentes (Claude Code etc.) trabalhando neste repositório.

## Convenções

- **Código em inglês** (tipos, membros, variáveis, nomes de testes, mensagens de erro de API/MCP).
- **Comentários e documentação em português** (`//`, `///`, `docs/`, README).
- **Commits com prefixo** (Conventional Commits): `feat:`, `fix:`, `refactor:`, `test:`, `docs:`, `chore:`, `build:`.
  Mensagem em português, curta, no imperativo. Ex.: `fix: diferencia overloads no id de símbolo`.
- Commitar a cada progresso estável (build verde + testes verdes), em branch de feature, nunca direto na `main`.
  Confira o resultado real do build/teste antes de commitar (não filtre a saída a ponto de esconder erros).
- **TDD nas partes críticas** (veja `docs/testing.md`): teste vermelho → implementação → refatoração.
  Todo defeito corrigido ganha um teste `// Regressão D-XX` e uma linha em `docs/defects.md`.
- Bibliotecas (`RoslynGraph`, plugins) **nunca escrevem em `Console`**: o servidor MCP usa stdout como canal do protocolo.

## Comandos

```bash
dotnet build RoslynGraphCLI.slnx                                # solução inteira (deve ficar com 0 avisos)
dotnet test RoslynGraph.Tests                                   # todos os testes
dotnet test RoslynGraph.Tests --filter "Category!=Integration"  # só unitários, rápidos (ciclo TDD)
dotnet test RoslynGraph.Tests --filter "FullyQualifiedName~Nome" # um teste/grupo
dotnet run --project RoslynGraphCLI -- --path=samples/SampleApp/SampleApp.slnx
dotnet publish RoslynGraph.Mcp -c Release -o ./artifacts/mcp
```

Os testes de integração fazem `dotnet restore` em `samples/SampleApp` (precisa de NuGet na primeira vez).

## Mapa do código

- `RoslynGraph/Model`: `GraphNode` (genérico: `Kind` + `Properties`), `GraphEdge`, `CodeGraph` (índices), `NodeKinds`/`EdgeKinds`,
  `NodeIds` (ids com prefixo) e `SymbolIds` (ids de símbolo C#; **contrato público**, mudar exige subir `GraphJsonStore.SchemaVersion`).
- `RoslynGraph/Building`: `GraphBuilder` (pipeline), `CSharpDocumentExtractor` (um documento → `GraphFragment`),
  `ConfigurationKeyExtractor`, `ISolutionLoader` (`MsBuildSolutionLoader`, `InMemorySolutionLoader`), `IGraphEnricher`, `GraphBuildOptions`.
- `RoslynGraph/Documents`: `IDocumentNodeProvider` (extensão para formatos), `JsonDocumentNodeProvider`, `ProjectFileScanner`, `ConfigurationLinker`.
- `RoslynGraph/Querying`: `GraphQuery` (Resolve/Search/GetNeighbors/GetChildren/GetOverview).
- `RoslynGraph/Persistence`: `GraphJsonStore` (cache em `.roslyngraph/`, nunca no caminho da solução).
- `RoslynGraph/Hosting`: `RoslynGraphBuilder` (fluente) e `GraphSession` (fachada thread-safe usada pelos front-ends).
- `RoslynGraph.Plugins.SemanticGraph`: `LayerClassifier`, `SemanticGraphEnricher`, `LayerAnalysis`, `AddSemanticGraph()`.
- `RoslynGraph.Mcp`: `Program.cs` (host stdio, logs em stderr), `ServerArguments` (args + instruções enviadas à LLM),
  `Tools/GraphTools.cs`, `Tools/SemanticTools.cs`, `Tools/ToolJson.cs` (formato compacto das respostas).
- `RoslynGraphCLI`: `CommandShell` (comandos) + `Program.cs`.
- `RoslynGraph.Tests/Support/TestSolution.cs`: fixture de soluções em memória (use nos unitários, não MSBuild).

Pastas antigas (`RoslynGraph/{Core,Extensions,Interfaces,Models,Utils}`, `RoslynGraph.Plugins.SemanticGraph/{Core,Graph,Utils}`,
`RoslynGraph.Shared`) são **legado fora da compilação**: não edite nem reutilize. Veja `docs/defects.md`.

## Ao estender

- Novo formato de arquivo: `IDocumentNodeProvider` + testes no molde de `JsonDocumentProviderTests` (ADR-001).
- Nova análise: `IGraphEnricher` + extensão `AddXxx(this RoslynGraphBuilder)`.
- Nova ferramenta MCP: método em classe `[McpServerToolType]` com `Name` snake_case e `[Description]` em inglês,
  devolvendo JSON via `ToolJson` (erros como `ToolJson.Error`, nunca exceção crua). Teste de contrato em `GraphToolsTests`
  e chamada no E2E. Se mudar o fluxo de uso, atualize `ServerArguments.Instructions` e `docs/mcp.md`.
- Mudou id/aresta/formato? Atualize `docs/architecture/overview.md` e `SchemaVersion`.

## Documentação

`docs/architecture/overview.md` · `docs/architecture/adr-001-documentos-nao-csharp.md` · `docs/mcp.md` · `docs/testing.md` · `docs/defects.md`
