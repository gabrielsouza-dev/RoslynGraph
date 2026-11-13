using System.Text.Json;
using RoslynGraph.Model;

namespace RoslynGraph.Documents;

/// <summary>
/// Transforma JSON em hierarquia navegável, como namespaces: arquivo → objeto → chave.
/// Cada nó é endereçado pelo caminho no estilo da configuração do .NET (<c>Logging:LogLevel:Default</c>,
/// arrays com índice: <c>Tags:0</c>), guardado em <see cref="NodeProperties.ConfigKey"/> — é isso que permite
/// ligar <c>config["Logging:LogLevel:Default"]</c> no código ao nó do JSON.
/// </summary>
public sealed class JsonDocumentNodeProvider : IDocumentNodeProvider
{
    public const string IdPrefix = "json";

    private static readonly JsonDocumentOptions ParseOptions = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip,
        MaxDepth = 256,
    };

    public string Name => "json";

    public bool CanHandle(string filePath) => filePath.EndsWith(".json", StringComparison.OrdinalIgnoreCase);

    public Task<DocumentExtraction> ExtractAsync(DocumentContext context, CancellationToken cancellationToken)
    {
        var result = new DocumentExtraction();
        try
        {
            using var doc = JsonDocument.Parse(context.Text, ParseOptions);
            var state = new State(context, result);
            Visit(state, doc.RootElement, keyPath: null, parentId: context.FileNodeId, depth: 0);
            if (state.Truncated) result.FileProperties[NodeProperties.Truncated] = "true";
            result.FileProperties[NodeProperties.ChildCount] = ChildCount(doc.RootElement).ToString();
        }
        catch (JsonException ex)
        {
            result.Nodes.Clear();
            result.ParseError = ex.Message;
        }
        return Task.FromResult(result);
    }

    private sealed class State(DocumentContext context, DocumentExtraction result)
    {
        public DocumentContext Context { get; } = context;
        public DocumentExtraction Result { get; } = result;
        public bool Truncated { get; set; }
    }

    private static void Visit(State state, JsonElement element, string? keyPath, string parentId, int depth)
    {
        IEnumerable<(string Key, JsonElement Value)> children = element.ValueKind switch
        {
            JsonValueKind.Object => element.EnumerateObject().Select(p => (p.Name, p.Value)),
            JsonValueKind.Array => element.EnumerateArray().Select((v, i) => (i.ToString(), v)),
            _ => [],
        };

        foreach (var (key, value) in children)
        {
            if (depth >= state.Context.Options.MaxJsonDepth || state.Result.Nodes.Count >= state.Context.Options.MaxJsonNodesPerFile)
            {
                state.Truncated = true;
                return;
            }

            var path = keyPath is null ? key : keyPath + ":" + key;
            var node = new GraphNode
            {
                Id = state.Context.NodeId(IdPrefix, path),
                Kind = value.ValueKind switch
                {
                    JsonValueKind.Object => NodeKinds.JsonObject,
                    JsonValueKind.Array => NodeKinds.JsonArray,
                    _ => NodeKinds.JsonValue,
                },
                Name = key,
                ParentId = parentId,
                Project = state.Context.ProjectName,
            };
            node.Set(NodeProperties.ConfigKey, path);
            node.Set(NodeProperties.ValueType, ValueTypeName(value.ValueKind));

            if (node.Kind == NodeKinds.JsonValue)
                node.Set(NodeProperties.Value, ScalarValue(state.Context, path, value));
            else
                node.Set(NodeProperties.ChildCount, ChildCount(value).ToString());

            state.Result.Nodes.Add(node);
            Visit(state, value, path, node.Id, depth + 1);
        }
    }

    private static string ScalarValue(DocumentContext context, string keyPath, JsonElement value)
    {
        if (context.Options.RedactSecrets && value.ValueKind == JsonValueKind.String && LooksSecret(context, keyPath))
            return NodeProperties.Redacted;

        var text = value.ValueKind switch
        {
            JsonValueKind.String => value.GetString() ?? string.Empty,
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            JsonValueKind.Null => "null",
            _ => value.GetRawText(),
        };
        var max = context.Options.MaxJsonValueLength;
        return text.Length > max ? text[..max] + "…" : text;
    }

    // Verifica o caminho inteiro: "ConnectionStrings:Main" é segredo mesmo com a folha "Main".
    private static bool LooksSecret(DocumentContext context, string keyPath)
    {
        var normalized = keyPath.Replace("_", string.Empty).Replace("-", string.Empty);
        return context.Options.SecretKeyMarkers.Any(m =>
            normalized.Contains(m.Replace("_", string.Empty), StringComparison.OrdinalIgnoreCase));
    }

    private static int ChildCount(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.Object => e.EnumerateObject().Count(),
        JsonValueKind.Array => e.GetArrayLength(),
        _ => 0,
    };

    private static string ValueTypeName(JsonValueKind kind) => kind switch
    {
        JsonValueKind.Object => "object",
        JsonValueKind.Array => "array",
        JsonValueKind.String => "string",
        JsonValueKind.Number => "number",
        JsonValueKind.True or JsonValueKind.False => "boolean",
        JsonValueKind.Null => "null",
        _ => "unknown",
    };

    /// <summary>Navega até o elemento do caminho e devolve o JSON bruto (usado por <c>get_source</c>).</summary>
    public static string? GetRawText(string json, string? keyPath)
    {
        using var doc = JsonDocument.Parse(json, ParseOptions);
        var current = doc.RootElement;
        if (!string.IsNullOrEmpty(keyPath))
        {
            foreach (var segment in keyPath.Split(':'))
            {
                if (current.ValueKind == JsonValueKind.Object && current.TryGetProperty(segment, out var next)) current = next;
                else if (current.ValueKind == JsonValueKind.Array && int.TryParse(segment, out var i) && i < current.GetArrayLength()) current = current[i];
                else return null;
            }
        }
        return current.GetRawText();
    }
}
