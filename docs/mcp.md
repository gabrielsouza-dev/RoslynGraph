# Servidor MCP: guia de uso

O `RoslynGraph.Mcp` expõe o grafo de uma solução C# como ferramentas [MCP](https://modelcontextprotocol.io)
via **stdio**. Funciona com Claude Code, Claude Desktop e qualquer cliente MCP.

## 1. Compilar

Requisitos: .NET SDK 10 e um SDK capaz de compilar a solução analisada (o `MSBuildWorkspace` usa o MSBuild do SDK).
A solução analisada precisa estar **restaurada** (`dotnet restore`) para os pacotes NuGet serem resolvidos.

Escolha uma das opções:

```bash
# A) Publicar em uma pasta (recomendado)
dotnet publish RoslynGraph.Mcp -c Release -o ./artifacts/mcp
#    → executável: dotnet ./artifacts/mcp/roslyngraph-mcp.dll

# B) Instalar como ferramenta global do .NET
dotnet pack RoslynGraph.Mcp -c Release -o ./artifacts/pkg
dotnet tool install -g roslyngraph-mcp --add-source ./artifacts/pkg
#    → comando: roslyngraph-mcp
```

> Evite `dotnet run` na configuração do cliente: mensagens de build no stdout podem corromper o protocolo e
> cada inicialização recompila.

## 2. Argumentos

| Argumento | Efeito |
|---|---|
| `--path=<arquivo>` (ou `-p=`) | Pré-carrega `.sln`/`.slnx`/`.slnf`/`.csproj` em segundo plano, logo ao iniciar. Sem ele, a LLM chama `load_solution`. |
| `--cache` | No pré-carregamento, usa `.roslyngraph/*.graph.json` se existir. |
| `--no-documents` | Não indexa arquivos não-C# (JSON). |
| env `ROSLYNGRAPH_PATH` | Alternativa a `--path`. |

Logs vão para **stderr** (stdout é exclusivo do protocolo).

## 3. Registrar no cliente

### Claude Code

```bash
# global (todas as pastas), com a solução fixa:
claude mcp add roslyngraph -- dotnet D:/tools/roslyngraph/roslyngraph-mcp.dll --path=D:/src/MyApp/MyApp.slnx

# ou com a ferramenta global; a LLM escolhe a solução com load_solution:
claude mcp add roslyngraph -- roslyngraph-mcp
```

Ou por projeto, em `.mcp.json` na raiz do repositório analisado (versionável para o time):

```json
{
  "mcpServers": {
    "roslyngraph": {
      "command": "roslyngraph-mcp",
      "args": ["--path=MyApp.slnx", "--cache"]
    }
  }
}
```

Confira com `claude mcp list` ou `/mcp` dentro do Claude Code.

### Claude Desktop

Edite `claude_desktop_config.json` (Windows: `%APPDATA%\Claude\claude_desktop_config.json`;
macOS: `~/Library/Application Support/Claude/claude_desktop_config.json`) e reinicie o app:

```json
{
  "mcpServers": {
    "roslyngraph": {
      "command": "dotnet",
      "args": [
        "D:\\tools\\roslyngraph\\roslyngraph-mcp.dll",
        "--path=D:\\src\\MyApp\\MyApp.slnx"
      ]
    }
  }
}
```

### Testar rápido com o exemplo

```bash
dotnet restore samples/SampleApp/SampleApp.slnx
dotnet publish RoslynGraph.Mcp -c Release -o ./artifacts/mcp
npx @modelcontextprotocol/inspector dotnet ./artifacts/mcp/roslyngraph-mcp.dll --path=samples/SampleApp/SampleApp.slnx
```

## 4. Fluxo recomendado para a LLM

O servidor envia estas instruções no handshake (`ServerInstructions`). Em resumo:

1. `load_solution(path)`, uma vez (pule se o servidor foi iniciado com `--path`).
2. `get_overview` para se orientar (projetos, namespaces, contagens).
3. `search_nodes` / `list_children` para achar nós.
4. `get_node` / `get_neighbors` para entender as relações.
5. `get_source` só para os poucos nós cujo código é realmente necessário.

Todas as respostas são JSON compacto, sem campos nulos. Listagens são paginadas (`limit`, `offset`, `hasMore`).
Erros voltam como `{"error": "...", "suggestions": [...]}` para a LLM poder se corrigir.

## 5. Referência das ferramentas

Ids aceitos em todas as ferramentas que recebem `id`: id exato (`Sample.Domain.Order.AddLine(string, int, decimal)`),
id sem prefixo (`Sample.Domain` resolve para `namespace:Sample.Domain`) ou nome simples único (`OrderService`). Um overload
inexistente cai para o ancestral mais próximo (`resolvedFrom` indica isso).

### `load_solution`
Carrega e indexa. `path` (absoluto), `useCache` (bool, padrão false).
```json
// load_solution { "path": "D:/src/samples/SampleApp/SampleApp.slnx" }
{"loaded":"D:\\src\\samples\\SampleApp\\SampleApp.slnx","fromCache":false,"seconds":2.14,"nodes":58,"edges":45,
 "nodesByKind":{"class":5,"constructor":3,"field":5,"file":2,"folder":1,"interface":1,"json-array":1,"json-object":7,
 "json-value":9,"method":10,"namespace":7,"project":2,"property":3,"record":1,"solution":1},
 "projects":["Sample.App","Sample.Domain"],"diagnostics":[],"diagnosticCount":0}
```

### `get_overview`
Contagens por tipo de nó/aresta, projetos e namespaces de topo. Sem parâmetros.

### `search_nodes`
`query` (texto; vários termos = todos precisam casar), `kinds` (CSV: `class,method,json-value`...), `project`, `limit` (20), `offset`.
```json
// search_nodes { "query": "OrderService", "kinds": "class" }
{"total":1,"offset":0,"hasMore":false,"items":[{"id":"Sample.App.Application.OrderService","kind":"class",
 "name":"OrderService","parent":"namespace:Sample.App.Application","location":"Sample.App/Application/OrderService.cs:7-31",
 "layer":"Application"}]}
```

### `get_node`
Detalhes completos: assinatura, parâmetros, `location`, `properties`, contagem de arestas de entrada/saída por tipo.
`includeSource=true` inclui o código.
```json
// get_node { "id": "AddLine" }
{"node":{"id":"Sample.Domain.Order.AddLine(string, int, decimal)","stableId":"a99080e0b1229f20","kind":"method","name":"AddLine",
 "parent":"Sample.Domain.Order","project":"Sample.Domain","accessibility":"public",
 "signature":"void AddLine(string product, int quantity, decimal price)","returnType":"void",
 "parameters":[{"name":"product","type":"string"},{"name":"quantity","type":"int"},{"name":"price","type":"decimal"}],
 "location":"Sample.Domain/Order.cs:14-18","properties":{"layer":"Domain"}},
 "childCount":0,"outgoing":{"creates":2,"invokes":1},"incoming":{"invokes":1}}
```

### `list_children`
Navegação hierárquica. Sem `id`, retorna projetos e namespaces de topo. `namespace:X` → tipos; tipo → membros;
`project:X` → pastas/arquivos; `file:...json` → chaves JSON (na ordem do documento).
```json
// list_children { "id": "file:Sample.App/appsettings.json" }
{"parent":"file:Sample.App/appsettings.json","total":4,"offset":0,"hasMore":false,"items":[
 {"id":"json:Sample.App/appsettings.json#Logging","kind":"json-object","name":"Logging","parent":"file:Sample.App/appsettings.json","signature":"object[1]"},
 {"id":"json:Sample.App/appsettings.json#ConnectionStrings","kind":"json-object","name":"ConnectionStrings", "...": "…"}]}
```

### `get_neighbors`
`id`, `direction` (`out` = o que ele chama/usa; `in` = quem chama/usa ele; `both`), `edgeKinds` (CSV),
`depth` (1–4), `limit` (50), `includeExternal` (true).
```json
// get_neighbors { "id": "Sample.Domain.Order.AddLine(string, int, decimal)", "direction": "in" }
{"center":"Sample.Domain.Order.AddLine(string, int, decimal)","edges":[{"source":
 "Sample.App.Application.OrderService.PlaceAsync(System.Collections.Generic.IEnumerable<(string Product, int Quantity, decimal Price)>)",
 "target":"Sample.Domain.Order.AddLine(string, int, decimal)","kind":"invokes"}],"nodes":[{"id":"Sample.App.Application.OrderService.PlaceAsync(…)", "...": "…"}]}
```
Dica: `edgeKinds=invokes, direction=in, depth=3` mostra a cadeia de chamadores; `edgeKinds=uses,creates, direction=in` em
um tipo mostra quem depende dele.

### `get_source`
Código do disco: linhas da declaração (C#), JSON bruto da chave (`json-*`) ou o arquivo. `maxLines` (200).
```json
// get_source { "id": "json:Sample.App/appsettings.json#Orders" }
{"id":"json:Sample.App/appsettings.json#Orders","file":"D:\\…\\appsettings.json","startLine":1,"endLine":3,
 "text":"{\n    \"MaxItems\": 50\n  }"}
```

### `find_config_usages`
`key` (case-insensitive; sem match exato, retorna as chaves com esse prefixo), `limit`.
Retorna as chaves, o valor (segredos mascarados com `***`), quem as lê (`readBy`) e leituras de chaves que não existem (`unresolvedReads`).
```json
// find_config_usages { "key": "Orders:MaxItems" }
{"keys":[{"id":"json:Sample.App/appsettings.json#Orders:MaxItems","key":"Orders:MaxItems","valueType":"number","value":"50",
 "readBy":["Sample.App.Application.OrderService.OrderService(Sample.Domain.IOrderRepository, Microsoft.Extensions.Configuration.IConfiguration)"]}],
 "total":1,"unresolvedReads":[]}
```

### `refresh_graph`
Atualiza depois de editar arquivos: reanalisa só os documentos C# alterados (e os que referenciavam os nós deles) e relê
JSON/MSBuild. Cai para rebuild completo quando arquivos `.cs` foram criados/removidos ou um `.csproj`/`.sln` mudou.
```json
// refresh_graph {}
{"mode":"incremental","changedDocuments":1,"reanalyzedDocuments":3,"seconds":0.21,"nodes":59,"edges":46,"diagnostics":[]}
```

### `save_graph`
Salva o grafo (padrão `<dir da solução>/.roslyngraph/<nome>.<ext>.graph.json`). Na próxima vez, `load_solution(useCache=true)` é imediato.
Adicione `.roslyngraph/` ao `.gitignore` do projeto analisado.

### `get_layer_overview` (plugin semântico)
Tipos por camada (Domain, Application, Infrastructure, Presentation, Shared, Unknown), inferida de namespace, tipo base e sufixo do nome.

### `find_layer_violations` (plugin semântico)
Dependências que quebram a regra de camadas (Domain → Application/Infrastructure/Presentation;
Application → Infrastructure/Presentation; Infrastructure → Presentation), agrupadas por par de tipos, com até 3 arestas de exemplo.
```json
{"total":1,"offset":0,"hasMore":false,"items":[{"sourceType":"Sample.App.Application.OrderService","sourceLayer":"Application",
 "targetType":"Sample.App.Infrastructure.SqlOrderRepository","targetLayer":"Infrastructure","edgeCount":1,
 "examples":[{"source":"Sample.App.Application.OrderService.CreateDefault(Microsoft.Extensions.Configuration.IConfiguration)",
 "target":"Sample.App.Infrastructure.SqlOrderRepository","kind":"creates"}]}]}
```

## 6. Exemplos de perguntas e as chamadas correspondentes

| Pergunta do usuário | Chamadas típicas |
|---|---|
| "Onde fica a lógica de pedidos?" | `search_nodes("order", kinds="class")` → `list_children(<tipo>)` |
| "Quem chama `AddLine`?" | `get_neighbors("AddLine", direction="in", depth=2)` |
| "Se eu mudar `IOrderRepository`, o que quebra?" | `get_neighbors("IOrderRepository", direction="in", edgeKinds="implements,uses,invokes", depth=2)` |
| "Essa configuração ainda é usada?" | `find_config_usages("Features:Discounts")` |
| "Quais chaves de log existem?" | `list_children("json:Sample.App/appsettings.json#Logging:LogLevel")` |
| "A arquitetura está sendo respeitada?" | `find_layer_violations()` |
| "Quem usa o pacote Newtonsoft.Json? Há versões divergentes?" | `get_node("package:Newtonsoft.Json")` (`version`) + `get_neighbors(..., direction="in", edgeKinds="depends-on")` |
| "Quais classes de opções leem a seção `Orders`?" | `find_config_usages("Orders")` (inclui propriedades ligadas via `Configure<T>`) |
| "Acabei de editar arquivos" | `refresh_graph()` |

## 7. Problemas comuns

| Sintoma | Causa / solução |
|---|---|
| `diagnostics` com "assets file not found" ou referências faltando | Rode `dotnet restore` na solução analisada. |
| `The graph is still being built` | O pré-carregamento (`--path`) ainda não terminou. Tente de novo em alguns segundos. |
| Primeira carga lenta em solução grande | Normal: o MSBuild faz um design-time build. Use `save_graph` e depois `--cache`/`useCache=true`. |
| Cliente não conecta / "invalid JSON" | Algo escreveu em stdout. Não use `dotnet run` na config; confira se plugins próprios não usam `Console.Write`. |
| Grafo desatualizado | `refresh_graph` (incremental); se algo parecer errado, `load_solution` de novo (sem `useCache`). |
