using RoslynGraph.Model;

namespace RoslynGraph.Querying;

public enum EdgeDirection { Outgoing, Incoming, Both }

public sealed class SearchRequest
{
    /// <summary>Texto livre; vários termos separados por espaço precisam aparecer todos (no id ou no nome).</summary>
    public string Query { get; init; } = string.Empty;
    public IReadOnlyCollection<string>? Kinds { get; init; }
    public string? Project { get; init; }
    public int Offset { get; init; }
    public int Limit { get; init; } = 20;
}

public sealed class NeighborRequest
{
    public required string Id { get; init; }
    public EdgeDirection Direction { get; init; } = EdgeDirection.Both;
    public IReadOnlyCollection<string>? EdgeKinds { get; init; }
    /// <summary>Profundidade da busca em largura (1 = vizinhos diretos). Limitada a <see cref="GraphQuery.MaxDepth"/>.</summary>
    public int Depth { get; init; } = 1;
    /// <summary>Máximo de arestas devolvidas.</summary>
    public int Limit { get; init; } = 100;
    public bool IncludeExternal { get; init; } = true;
}

public sealed record Page<T>(IReadOnlyList<T> Items, int Total, int Offset, int Limit)
{
    public bool HasMore => Offset + Items.Count < Total;
}

public sealed record Neighborhood(GraphNode Center, IReadOnlyList<GraphNode> Nodes, IReadOnlyList<GraphEdge> Edges, bool Truncated);

/// <summary>
/// Resultado de resolução de id/nome. <see cref="IsFallback"/> indica que o id pedido não existe e
/// <see cref="Node"/> é o ancestral existente mais próximo. Sem match único, <see cref="Candidates"/> traz opções.
/// </summary>
public sealed record ResolveResult(GraphNode? Node, bool IsFallback, IReadOnlyList<GraphNode> Candidates);

public sealed record GraphOverview(
    int NodeCount,
    int EdgeCount,
    IReadOnlyDictionary<string, int> NodesByKind,
    IReadOnlyDictionary<string, int> EdgesByKind,
    IReadOnlyList<string> Projects,
    IReadOnlyList<string> TopNamespaces);
