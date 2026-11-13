namespace RoslynGraph.Model;

/// <summary>
/// Grafo em memória com índices por id, por pai e por origem/destino de aresta.
/// Escrita acontece só durante a construção (single-thread); depois disso é lido de forma concorrente.
/// </summary>
public sealed class CodeGraph
{
    private readonly Dictionary<string, GraphNode> _nodes = new(StringComparer.Ordinal);
    private readonly List<GraphNode> _nodeOrder = new();
    private readonly HashSet<GraphEdge> _edgeSet = new();
    private readonly List<GraphEdge> _edges = new();
    private readonly Dictionary<string, List<GraphEdge>> _outgoing = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<GraphEdge>> _incoming = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<GraphNode>> _children = new(StringComparer.Ordinal);

    public IReadOnlyList<GraphNode> Nodes => _nodeOrder;
    public IReadOnlyList<GraphEdge> Edges => _edges;

    /// <summary>Adiciona o nó; se o id já existe, mantém o existente e retorna false (ex.: classes partial).</summary>
    public bool AddNode(GraphNode node)
    {
        if (!_nodes.TryAdd(node.Id, node)) return false;
        _nodeOrder.Add(node);
        if (node.ParentId != null) Bucket(_children, node.ParentId).Add(node);
        return true;
    }

    /// <summary>Adiciona a aresta ignorando duplicatas exatas.</summary>
    public bool AddEdge(GraphEdge edge)
    {
        if (edge.Source == edge.Target && edge.Kind != EdgeKinds.Invokes) return false;
        if (!_edgeSet.Add(edge)) return false;
        _edges.Add(edge);
        Bucket(_outgoing, edge.Source).Add(edge);
        Bucket(_incoming, edge.Target).Add(edge);
        return true;
    }

    public GraphNode? GetNode(string id) => _nodes.GetValueOrDefault(id);
    public bool Contains(string id) => _nodes.ContainsKey(id);

    public IReadOnlyList<GraphEdge> GetOutgoing(string id) => _outgoing.TryGetValue(id, out var l) ? l : [];
    public IReadOnlyList<GraphEdge> GetIncoming(string id) => _incoming.TryGetValue(id, out var l) ? l : [];

    /// <summary>Filhos na hierarquia de navegação. <c>null</c> = filhos da raiz (<see cref="NodeIds.Solution"/>).</summary>
    public IReadOnlyList<GraphNode> GetChildren(string? id) =>
        _children.TryGetValue(id ?? NodeIds.Solution, out var l) ? l : [];

    /// <summary>Remove arestas que satisfazem o predicado (usado por linkers/enrichers que reescrevem relações).</summary>
    public int RemoveEdges(Func<GraphEdge, bool> predicate)
    {
        var toRemove = _edges.Where(predicate).ToList();
        foreach (var e in toRemove)
        {
            _edgeSet.Remove(e);
            _edges.Remove(e);
            _outgoing[e.Source].Remove(e);
            _incoming[e.Target].Remove(e);
        }
        return toRemove.Count;
    }

    private static List<T> Bucket<T>(Dictionary<string, List<T>> map, string key)
    {
        if (!map.TryGetValue(key, out var list)) map[key] = list = new List<T>();
        return list;
    }
}
