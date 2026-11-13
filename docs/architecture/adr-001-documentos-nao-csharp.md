# ADR-001 — Nós para documentos não-C# (JSON e outros)

- **Status:** aceita e implementada (JSON). Outros formatos ficam como ponto de extensão.
- **Data:** 2026-11-12

## Contexto

Agentes precisam entender também o que **não** é C#: configuração (`appsettings*.json`), feature flags,
`launchSettings.json`, manifests. Perguntas típicas: "quais chaves de configuração existem?", "quem lê
`ConnectionStrings:Main`?", "essa chave ainda é usada?".

## Viabilidade

| Questão | Resposta |
|---|---|
| O Roslyn expõe esses arquivos? | Só em parte. `Project.AdditionalDocuments` tem os `AdditionalFiles`, e `AnalyzerConfigDocuments` tem `.editorconfig`/`.globalconfig`. Itens MSBuild comuns (`Content`, `None`, `EmbeddedResource`) **não** aparecem no `Project`. |
| Dá para obter os itens MSBuild? | Sim, avaliando o projeto com `Microsoft.Build`. Mas isso acopla o núcleo ao MSBuild de novo e não funciona com `AdhocWorkspace`. |
| Alternativa | Varredura do diretório de cada projeto, ignorando `bin/obj/node_modules/.git...`, mais os `AdditionalDocuments`. Na prática cobre os casos reais (globs padrão do SDK incluem o diretório do projeto). |
| Navegação "por namespace" | O equivalente natural em JSON é o **caminho de chave** da configuração do .NET (`Seção:Sub:Chave`). Ele é hierárquico, único por arquivo e é exatamente o que o código usa em `config["A:B"]`. |
| Ligação código → configuração | É viável estaticamente quando a chave é constante: indexadores e `GetSection`/`GetValue`/`GetConnectionString`/`Bind` sobre tipos `Microsoft.Extensions.Configuration.*`, reconhecidos pelo nome completo, sem depender do pacote. |

Conclusão: **viável**, com custo baixo e sem nova dependência.

## Decisão

1. Criar o ponto de extensão `IDocumentNodeProvider` (`CanHandle(path)` + `ExtractAsync(context)`).
2. O núcleo cria a hierarquia física `project → folder → file`. O provedor cria só a estrutura interna,
   como filhos do nó do arquivo.
3. Cada arquivo pertence ao **projeto mais profundo** cujo diretório o contém, para não duplicar arquivos em projetos aninhados.
4. Primeiro provedor: **JSON**.
   - Nó por chave, `kind` = `json-object` | `json-array` | `json-value`.
   - Id: `json:<projeto>/<caminho>#<Chave:Sub>`. Arrays usam índice (`Tags:0`).
   - Propriedades: `configKey`, `valueType`, `value` (escalares, truncado em `MaxJsonValueLength`) e `childCount`.
   - Aceita comentários e vírgulas finais (formato do `appsettings`). JSON inválido gera `parseError` no nó do arquivo, sem abortar.
   - Limites de profundidade (`MaxJsonDepth`) e de nós por arquivo (`MaxJsonNodesPerFile`). Arquivos gerados/enormes
     (`package-lock.json`, `*.deps.json`, `project.assets.json`...) são ignorados.
   - **Segredos são mascarados por padrão** (`RedactSecrets`): chaves cujo caminho contém `password`, `secret`, `token`,
     `apikey`, `connectionstring`... ficam com `***`. O grafo vai para o contexto de uma LLM, e segredos não devem ir junto.
5. `ConfigurationLinker` cria arestas `reads-config` entre membros C# e chaves JSON, só para arquivos que casam com
   `ConfigurationFilePatterns` (padrão: `appsettings*.json`, `*settings.json`, `*.config.json`). A comparação é case-insensitive,
   como no .NET. Chaves lidas que não existem viram a propriedade `unresolvedConfigKeys` no nó de origem, em vez de arestas penduradas.

## Como adicionar outro formato

```csharp
public sealed class YamlDocumentNodeProvider : IDocumentNodeProvider
{
    public string Name => "yaml";
    public bool CanHandle(string path) => path.EndsWith(".yml", StringComparison.OrdinalIgnoreCase)
                                       || path.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase);

    public Task<DocumentExtraction> ExtractAsync(DocumentContext ctx, CancellationToken ct)
    {
        var result = new DocumentExtraction();
        // parse ctx.Text; para cada chave:
        //   result.Nodes.Add(new GraphNode {
        //       Id = ctx.NodeId("yaml", "a:b"), Kind = "yaml-key", Name = "b",
        //       ParentId = <id do pai ou ctx.FileNodeId>, Project = ctx.ProjectName
        //   }.Set(NodeProperties.ConfigKey, "a:b"));   // opcional: participa de reads-config
        // em erro: result.ParseError = "...";
        return Task.FromResult(result);
    }
}

RoslynGraphHost.CreateBuilder().AddDocumentProvider(new YamlDocumentNodeProvider());
```

Sugestões para próximos provedores:

| Formato | Estrutura sugerida | Ligações possíveis |
|---|---|---|
| `.csproj`/`.props` (XML) | `PropertyGroup`/`ItemGroup` → itens | `PackageReference` → nós `package:` (dependências NuGet, item do README) |
| YAML (CI, k8s) | chaves como JSON | variáveis de ambiente ↔ `config["X"]` |
| Markdown | títulos `#`/`##` como hierarquia | links para arquivos/tipos citados |
| `.resx` | chave → valor | `Resources.Chave` no código |

## Consequências

- (+) Agentes navegam configuração com as mesmas ferramentas (`list_children`, `search_nodes`, `get_source`).
- (+) `find_config_usages` responde "quem lê esta chave" e "quais leituras apontam para chaves inexistentes".
- (−) A varredura de diretório pode incluir arquivos que o MSBuild excluiria via `<None Remove>`. Isso é aceitável para contexto de leitura.
- (−) Chaves dinâmicas (interpoladas, vindas de variáveis não-locais) não são ligadas.
