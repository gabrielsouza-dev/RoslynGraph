using RoslynGraph.Building;
using RoslynGraph.Hosting;
using RoslynGraph.Model;
using RoslynGraph.Querying;

namespace RoslynGraph.Plugins.SemanticGraph;

public static class SemanticProperties
{
    /// <summary>Camada arquitetural do tipo (ou do tipo que contém o membro).</summary>
    public const string Layer = "layer";
}

/// <summary>
/// Plugin "grafo semântico": classifica cada tipo em uma camada arquitetural e propaga a camada para os membros.
/// Substitui o antigo SemanticGraphEngine baseado em Channels (que nunca funcionou — D-11).
/// </summary>
public sealed class SemanticGraphEnricher : IGraphEnricher
{
    public string Name => "semantic-graph";

    public Task EnrichAsync(GraphEnrichmentContext context, CancellationToken cancellationToken)
    {
        var graph = context.Graph;
        foreach (var node in graph.Nodes.Where(n => NodeKinds.IsType(n.Kind)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var layer = LayerClassifier.Classify(node.Name, NamespaceOf(graph, node), BaseTypeName(graph, node));
            node.Set(SemanticProperties.Layer, layer.ToString());
        }

        var query = new GraphQuery(graph);
        foreach (var member in graph.Nodes.Where(n => NodeKinds.IsMember(n.Kind)))
        {
            if (query.GetOwningType(member.Id)?.Get(SemanticProperties.Layer) is { } layer)
                member.Set(SemanticProperties.Layer, layer);
        }
        return Task.CompletedTask;
    }

    private static string? NamespaceOf(CodeGraph graph, GraphNode node)
    {
        var current = node;
        while (current?.ParentId is { } parentId)
        {
            current = graph.GetNode(parentId);
            if (current?.Kind == NodeKinds.Namespace)
                return current.Id == NodeIds.GlobalNamespace ? null : current.Id["namespace:".Length..];
        }
        return null;
    }

    private static string? BaseTypeName(CodeGraph graph, GraphNode node)
    {
        var target = graph.GetOutgoing(node.Id).FirstOrDefault(e => e.Kind == EdgeKinds.Inherits)?.Target;
        if (target is null) return null;
        var generic = target.IndexOf('<');
        var plain = generic > 0 ? target[..generic] : target;
        return plain[(plain.LastIndexOf('.') + 1)..];
    }
}

public static class SemanticGraphBuilderExtensions
{
    /// <summary>Registra o plugin de grafo semântico (classificação de camadas).</summary>
    public static RoslynGraphBuilder AddSemanticGraph(this RoslynGraphBuilder builder)
        => builder.AddEnricher(new SemanticGraphEnricher());
}
