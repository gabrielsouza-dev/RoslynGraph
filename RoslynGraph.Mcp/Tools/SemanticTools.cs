using System.ComponentModel;
using ModelContextProtocol.Server;
using RoslynGraph.Hosting;
using RoslynGraph.Plugins.SemanticGraph;

namespace RoslynGraph.Mcp.Tools;

/// <summary>Ferramentas do plugin semântico (camadas arquiteturais).</summary>
[McpServerToolType]
public sealed class SemanticTools(GraphSession session)
{
    [McpServerTool(Name = "get_layer_overview", ReadOnly = true)]
    [Description("Architecture layers (Domain, Application, Infrastructure, Presentation, Shared, Unknown) inferred from namespaces and names, " +
                 "with type counts and sample type ids per layer.")]
    public string GetLayerOverview(
        [Description("Max sample type ids per layer.")] int samplesPerLayer = 10)
    {
        try
        {
            var overview = new LayerAnalysis(session.Graph).GetOverview();
            return ToolJson.Serialize(overview.ToDictionary(
                kv => kv.Key.ToString(),
                kv => new { count = kv.Value.Count, samples = kv.Value.Take(Math.Clamp(samplesPerLayer, 0, 200)) }));
        }
        catch (InvalidOperationException ex)
        {
            return ToolJson.Error(ex.Message);
        }
    }

    [McpServerTool(Name = "find_layer_violations", ReadOnly = true)]
    [Description("Dependencies that break the layer rule (e.g. Domain → Infrastructure, Application → Infrastructure), " +
                 "grouped by source/target type with example edges. Paged.")]
    public string FindLayerViolations(
        [Description("Max items.")] int limit = 50,
        [Description("Items to skip.")] int offset = 0)
    {
        try
        {
            var all = new LayerAnalysis(session.Graph).FindViolations();
            var page = all.Skip(Math.Max(0, offset)).Take(Math.Clamp(limit, 1, 500)).ToList();
            return ToolJson.Serialize(new
            {
                total = all.Count,
                offset,
                hasMore = offset + page.Count < all.Count,
                items = page.Select(v => new
                {
                    sourceType = v.SourceType,
                    sourceLayer = v.SourceLayer.ToString(),
                    targetType = v.TargetType,
                    targetLayer = v.TargetLayer.ToString(),
                    edgeCount = v.Edges.Count,
                    examples = v.Edges.Take(3).Select(ToolJson.Edge),
                }),
            });
        }
        catch (InvalidOperationException ex)
        {
            return ToolJson.Error(ex.Message);
        }
    }
}
