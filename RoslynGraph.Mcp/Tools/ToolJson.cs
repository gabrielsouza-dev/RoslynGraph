using System.Text.Json;
using System.Text.Json.Serialization;
using RoslynGraph.Hosting;
using RoslynGraph.Model;
using RoslynGraph.Querying;

namespace RoslynGraph.Mcp.Tools;

/// <summary>
/// Serialização compacta para respostas de ferramentas: JSON sem indentação, sem nulos, com caminhos
/// relativos à solução — economiza tokens do contexto da LLM.
/// </summary>
internal static class ToolJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = false,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static string Serialize(object value) => JsonSerializer.Serialize(value, Options);

    public static string Error(string message, object? extra = null)
        => Serialize(extra is null ? new { error = message } : new { error = message, suggestions = extra });

    /// <summary>Resumo de nó para listagens (sem corpo nem parâmetros detalhados).</summary>
    public static object Summary(GraphNode n, GraphSession session) => new
    {
        id = n.Id,
        kind = n.Kind,
        name = n.Name,
        parent = n.ParentId,
        signature = Signature(n),
        location = Location(n, session),
        layer = n.Get("layer"),
    };

    /// <summary>Nó completo (para get_node).</summary>
    public static object Detail(GraphNode n, GraphSession session) => new
    {
        id = n.Id,
        stableId = n.StableId,
        kind = n.Kind,
        name = n.Name,
        parent = n.ParentId,
        project = n.Project,
        accessibility = n.Accessibility,
        signature = Signature(n),
        returnType = n.ReturnType,
        parameters = n.Parameters?.Select(p => new { name = p.Name, type = p.Type }),
        location = Location(n, session),
        properties = n.Properties,
        body = n.Body,
    };

    public static object Edge(GraphEdge e) => new { source = e.Source, target = e.Target, kind = e.Kind, external = e.IsExternal ? true : (bool?)null };

    public static object PageOf(Page<GraphNode> page, GraphSession session) => new
    {
        total = page.Total,
        offset = page.Offset,
        hasMore = page.HasMore,
        items = page.Items.Select(n => Summary(n, session)),
    };

    private static string? Signature(GraphNode n) => n.Kind switch
    {
        NodeKinds.Method or NodeKinds.Constructor =>
            $"{(n.ReturnType is null ? "" : n.ReturnType + " ")}{n.Name}({string.Join(", ", n.Parameters?.Select(p => $"{p.Type} {p.Name}") ?? [])})",
        NodeKinds.Property or NodeKinds.Field or NodeKinds.Event => $"{n.ReturnType} {n.Name}",
        NodeKinds.JsonValue => $"{n.Get(NodeProperties.ValueType)} = {n.Get(NodeProperties.Value)}",
        NodeKinds.JsonObject or NodeKinds.JsonArray => $"{n.Get(NodeProperties.ValueType)}[{n.Get(NodeProperties.ChildCount)}]",
        NodeKinds.Package or NodeKinds.PackageReference => $"{n.Name} {n.Get(NodeProperties.Version)}",
        NodeKinds.MsBuildProperty => $"{n.Name} = {n.Get(NodeProperties.Value)}",
        _ => null,
    };

    private static string? Location(GraphNode n, GraphSession session)
    {
        if (n.Location is not { } loc) return null;
        var baseDir = session.SourcePath is { } s ? Path.GetDirectoryName(s) : null;
        var path = baseDir is null ? loc.FilePath : Path.GetRelativePath(baseDir, loc.FilePath);
        return $"{path.Replace('\\', '/')}:{loc.StartLine}-{loc.EndLine}";
    }
}
