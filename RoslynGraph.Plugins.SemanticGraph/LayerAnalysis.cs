using RoslynGraph.Model;
using RoslynGraph.Querying;

namespace RoslynGraph.Plugins.SemanticGraph;

/// <summary>Dependência entre tipos que quebra a regra de camadas, com as arestas que a evidenciam.</summary>
public sealed record LayerViolation(
    string SourceType,
    ArchitectureLayer SourceLayer,
    string TargetType,
    ArchitectureLayer TargetLayer,
    IReadOnlyList<GraphEdge> Edges);

/// <summary>
/// Consultas do plugin semântico sobre um grafo já enriquecido (<see cref="SemanticGraphEnricher"/>).
/// </summary>
public sealed class LayerAnalysis(CodeGraph graph)
{
    /// <summary>
    /// Regra padrão (Clean Architecture): dependências apontam para dentro.
    /// Presentation → Infrastructure é permitido (composition root costuma ficar na apresentação).
    /// </summary>
    public static IReadOnlyDictionary<ArchitectureLayer, ArchitectureLayer[]> DefaultForbidden { get; } =
        new Dictionary<ArchitectureLayer, ArchitectureLayer[]>
        {
            [ArchitectureLayer.Domain] = [ArchitectureLayer.Application, ArchitectureLayer.Infrastructure, ArchitectureLayer.Presentation],
            [ArchitectureLayer.Application] = [ArchitectureLayer.Infrastructure, ArchitectureLayer.Presentation],
            [ArchitectureLayer.Infrastructure] = [ArchitectureLayer.Presentation],
        };

    private static readonly HashSet<string> DependencyEdges =
        [EdgeKinds.Invokes, EdgeKinds.Creates, EdgeKinds.Uses, EdgeKinds.Inherits, EdgeKinds.Implements, EdgeKinds.Accesses];

    private readonly GraphQuery _query = new(graph);

    public IReadOnlyList<LayerViolation> FindViolations(IReadOnlyDictionary<ArchitectureLayer, ArchitectureLayer[]>? forbidden = null)
    {
        forbidden ??= DefaultForbidden;
        var groups = new Dictionary<(string, string), List<GraphEdge>>();

        foreach (var edge in graph.Edges)
        {
            if (edge.IsExternal || !DependencyEdges.Contains(edge.Kind)) continue;
            var sourceType = _query.GetOwningType(edge.Source);
            var targetType = _query.GetOwningType(edge.Target);
            if (sourceType is null || targetType is null || sourceType.Id == targetType.Id) continue;

            var sourceLayer = LayerOf(sourceType);
            var targetLayer = LayerOf(targetType);
            if (!forbidden.TryGetValue(sourceLayer, out var targets) || !targets.Contains(targetLayer)) continue;

            var key = (sourceType.Id, targetType.Id);
            if (!groups.TryGetValue(key, out var list)) groups[key] = list = new List<GraphEdge>();
            list.Add(edge);
        }

        return groups
            .Select(g => new LayerViolation(g.Key.Item1, LayerOf(graph.GetNode(g.Key.Item1)!), g.Key.Item2, LayerOf(graph.GetNode(g.Key.Item2)!), g.Value))
            .OrderBy(v => v.SourceType, StringComparer.Ordinal)
            .ThenBy(v => v.TargetType, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>Ids dos tipos agrupados por camada.</summary>
    public IReadOnlyDictionary<ArchitectureLayer, List<string>> GetOverview()
        => graph.Nodes.Where(n => NodeKinds.IsType(n.Kind))
            .GroupBy(LayerOf)
            .OrderBy(g => g.Key)
            .ToDictionary(g => g.Key, g => g.Select(n => n.Id).Order(StringComparer.Ordinal).ToList());

    private static ArchitectureLayer LayerOf(GraphNode node)
        => Enum.TryParse<ArchitectureLayer>(node.Get(SemanticProperties.Layer), out var layer) ? layer : ArchitectureLayer.Unknown;
}
