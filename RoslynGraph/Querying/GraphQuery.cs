using RoslynGraph.Model;

namespace RoslynGraph.Querying;

/// <summary>Consultas somente-leitura sobre um <see cref="CodeGraph"/>. Thread-safe para leitura.</summary>
public sealed class GraphQuery(CodeGraph graph)
{
    public const int MaxDepth = 4;
    public const int MaxLimit = 500;

    private static readonly string[] IdPrefixes = ["namespace:", "project:", "file:", "folder:"];

    public CodeGraph Graph { get; } = graph;

    /// <summary>
    /// Resolve um id exato, um id com prefixo omitido (<c>Shop</c> → <c>namespace:Shop</c>), um nome simples
    /// único ou, por fim, o ancestral existente mais próximo (ex.: overload inexistente → tipo).
    /// </summary>
    public ResolveResult Resolve(string idOrName)
    {
        var text = idOrName.Trim();
        if (Graph.GetNode(text) is { } exact) return new(exact, false, []);

        foreach (var prefix in IdPrefixes)
            if (Graph.GetNode(prefix + text) is { } prefixed) return new(prefixed, false, []);

        var byName = Graph.Nodes.Where(n => string.Equals(n.Name, text, StringComparison.OrdinalIgnoreCase)
                                            || n.Id.EndsWith("." + text, StringComparison.Ordinal))
                                .Take(20).ToList();
        if (byName.Count == 1) return new(byName[0], false, []);
        if (byName.Count > 1)
        {
            // Um construtor tem o mesmo nome do tipo: com um único tipo entre os candidatos, ele vence.
            var types = byName.Where(n => NodeKinds.IsType(n.Kind)).ToList();
            return types.Count == 1 ? new(types[0], false, []) : new(null, false, byName);
        }

        // Fallback hierárquico (corrige D-03): sobe pelo id até achar um nó existente.
        for (var parent = SymbolIds.GetParentCandidate(text); parent != null; parent = SymbolIds.GetParentCandidate(parent))
        {
            if (Graph.GetNode(parent) is { } ancestor)
                return new(ancestor, true, []);
        }

        return new(null, false, Search(new SearchRequest { Query = text, Limit = 10 }).Items);
    }

    public Page<GraphNode> Search(SearchRequest request)
    {
        var terms = request.Query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var kinds = request.Kinds is { Count: > 0 } ? new HashSet<string>(request.Kinds, StringComparer.OrdinalIgnoreCase) : null;

        var matches = Graph.Nodes
            .Where(n => n.Kind != NodeKinds.Solution)
            .Where(n => kinds is null || kinds.Contains(n.Kind))
            .Where(n => request.Project is null || string.Equals(n.Project, request.Project, StringComparison.OrdinalIgnoreCase))
            .Select(n => (Node: n, Score: Score(n, request.Query.Trim(), terms)))
            .Where(x => x.Score > 0)
            .OrderByDescending(x => x.Score)
            .ThenBy(x => x.Node.Id.Length)
            .ThenBy(x => x.Node.Id, StringComparer.Ordinal)
            .Select(x => x.Node)
            .ToList();

        return Paginate(matches, request.Offset, request.Limit);
    }

    public Page<GraphNode> GetChildren(string? id, int offset = 0, int limit = 50)
    {
        var children = Graph.GetChildren(id)
            .OrderBy(n => KindOrder(n.Kind))
            // Chaves JSON mantêm a ordem do documento (OrderBy é estável); o resto vai por nome.
            .ThenBy(n => n.Kind.StartsWith("json-", StringComparison.Ordinal) ? string.Empty : n.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        return Paginate(children, offset, limit);
    }

    /// <summary>Busca em largura a partir de um nó, filtrando direção e tipo de aresta.</summary>
    public Neighborhood GetNeighbors(NeighborRequest request)
    {
        var center = Graph.GetNode(request.Id) ?? throw new KeyNotFoundException($"Node '{request.Id}' not found.");
        var depth = Math.Clamp(request.Depth, 1, MaxDepth);
        var limit = Math.Clamp(request.Limit, 1, MaxLimit);
        var kinds = request.EdgeKinds is { Count: > 0 } ? new HashSet<string>(request.EdgeKinds, StringComparer.OrdinalIgnoreCase) : null;

        var visited = new HashSet<string>(StringComparer.Ordinal) { center.Id };
        var edges = new List<GraphEdge>();
        var seenEdges = new HashSet<GraphEdge>();
        var nodes = new List<GraphNode>();
        var frontier = new List<string> { center.Id };
        var truncated = false;

        for (var level = 0; level < depth && frontier.Count > 0 && !truncated; level++)
        {
            var next = new List<string>();
            foreach (var id in frontier)
            {
                foreach (var (edge, other) in Adjacent(id, request.Direction))
                {
                    if (kinds != null && !kinds.Contains(edge.Kind)) continue;
                    if (!request.IncludeExternal && edge.IsExternal) continue;
                    if (!seenEdges.Add(edge)) continue;
                    if (edges.Count >= limit) { truncated = true; break; }

                    edges.Add(edge);
                    if (visited.Add(other))
                    {
                        if (Graph.GetNode(other) is { } node) nodes.Add(node);
                        next.Add(other);
                    }
                }
                if (truncated) break;
            }
            frontier = next;
        }

        return new Neighborhood(center, nodes, edges, truncated);
    }

    public GraphOverview GetOverview()
    {
        var byKind = Graph.Nodes.GroupBy(n => n.Kind).OrderBy(g => g.Key).ToDictionary(g => g.Key, g => g.Count());
        var edgesByKind = Graph.Edges.GroupBy(e => e.Kind).OrderBy(g => g.Key).ToDictionary(g => g.Key, g => g.Count());
        var projects = Graph.Nodes.Where(n => n.Kind == NodeKinds.Project).Select(n => n.Name).Order(StringComparer.Ordinal).ToList();
        var topNamespaces = Graph.GetChildren(NodeIds.Solution).Where(n => n.Kind == NodeKinds.Namespace)
            .Select(n => n.Name).Order(StringComparer.Ordinal).ToList();
        return new GraphOverview(Graph.Nodes.Count, Graph.Edges.Count, byKind, edgesByKind, projects, topNamespaces);
    }

    /// <summary>Tipo C# que contém o nó (o próprio, se já for tipo). Útil para análises por tipo/camada.</summary>
    public GraphNode? GetOwningType(string id)
    {
        var node = Graph.GetNode(id);
        while (node != null && !NodeKinds.IsType(node.Kind))
            node = node.ParentId is null ? null : Graph.GetNode(node.ParentId);
        return node;
    }

    private IEnumerable<(GraphEdge Edge, string Other)> Adjacent(string id, EdgeDirection direction)
    {
        if (direction != EdgeDirection.Incoming)
            foreach (var e in Graph.GetOutgoing(id)) yield return (e, e.Target);
        if (direction != EdgeDirection.Outgoing)
            foreach (var e in Graph.GetIncoming(id)) yield return (e, e.Source);
    }

    private static int Score(GraphNode node, string query, string[] terms)
    {
        if (terms.Length == 0) return 1;
        if (terms.Length > 1)
            return terms.All(t => node.Id.Contains(t, StringComparison.OrdinalIgnoreCase) || node.Name.Contains(t, StringComparison.OrdinalIgnoreCase)) ? 20 : 0;

        if (string.Equals(node.Id, query, StringComparison.OrdinalIgnoreCase)) return 100;
        if (string.Equals(node.Name, query, StringComparison.OrdinalIgnoreCase)) return 80;
        if (node.Name.StartsWith(query, StringComparison.OrdinalIgnoreCase)) return 60;
        if (node.Name.Contains(query, StringComparison.OrdinalIgnoreCase)) return 40;
        if (node.Id.Contains(query, StringComparison.OrdinalIgnoreCase)) return 20;
        return 0;
    }

    private static int KindOrder(string kind) => kind switch
    {
        NodeKinds.Project => 0,
        NodeKinds.Namespace => 1,
        NodeKinds.Folder => 2,
        NodeKinds.File => 3,
        _ when NodeKinds.IsType(kind) => 4,
        NodeKinds.Constructor => 5,
        NodeKinds.Field => 6,
        NodeKinds.Property => 7,
        NodeKinds.Event => 8,
        NodeKinds.Method => 9,
        _ => 10,
    };

    private static Page<GraphNode> Paginate(List<GraphNode> all, int offset, int limit)
    {
        offset = Math.Max(0, offset);
        limit = Math.Clamp(limit, 1, MaxLimit);
        return new Page<GraphNode>(all.Skip(offset).Take(limit).ToList(), all.Count, offset, limit);
    }
}
