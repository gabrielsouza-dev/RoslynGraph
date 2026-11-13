using RoslynGraph.Building;
using RoslynGraph.Model;

namespace RoslynGraph.Documents;

/// <summary>
/// Liga o código às chaves de configuração dos JSON que casam com <see cref="GraphBuildOptions.ConfigurationFilePatterns"/>,
/// com comparação case-insensitive (como no .NET).
/// <list type="bullet">
/// <item>Leituras diretas (<c>config["A:B"]</c>) geram <c>membro → chave</c>. Chaves sem correspondência ficam em
/// <see cref="NodeProperties.UnresolvedConfigKeys"/> no nó de origem.</item>
/// <item>Bindings (options pattern) geram <c>tipo → seção</c> e <c>propriedade → seção:Propriedade</c>, recursivamente
/// para propriedades cujo tipo também é uma classe da solução (e incluindo propriedades herdadas).</item>
/// </list>
/// </summary>
internal static class ConfigurationLinker
{
    private const int MaxBindingDepth = 4;

    public static void Link(
        CodeGraph graph,
        IReadOnlyList<(string SourceId, string Key)> references,
        IReadOnlyList<ConfigBinding> bindings,
        GraphBuildOptions options)
    {
        if (references.Count == 0 && bindings.Count == 0) return;
        var index = BuildIndex(graph, options);

        foreach (var group in references.Distinct().GroupBy(r => r.SourceId))
        {
            var unresolved = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (sourceId, key) in group)
            {
                if (!AddEdges(graph, index, sourceId, key)) unresolved.Add(key);
            }
            if (unresolved.Count > 0) graph.GetNode(group.Key)?.Set(NodeProperties.UnresolvedConfigKeys, string.Join(", ", unresolved));
        }

        foreach (var binding in bindings.Distinct())
            BindType(graph, index, binding.OptionsTypeId, binding.Section, depth: 0, visited: new HashSet<string>(StringComparer.Ordinal));
    }

    private static void BindType(CodeGraph graph, Dictionary<string, List<GraphNode>> index, string typeId, string section, int depth, HashSet<string> visited)
    {
        if (depth > MaxBindingDepth || !visited.Add(typeId + "|" + section)) return;
        AddEdges(graph, index, typeId, section);

        foreach (var property in PropertiesOf(graph, typeId))
        {
            var key = section + ":" + property.Name;
            AddEdges(graph, index, property.Id, key);

            // Objeto aninhado (ex.: OrdersOptions.Retry : RetryOptions) → segue para "Orders:Retry:*".
            if (property.ReturnType is { } propertyType && graph.GetNode(propertyType) is { } nested && NodeKinds.IsType(nested.Kind))
                BindType(graph, index, nested.Id, key, depth + 1, visited);
        }
    }

    /// <summary>Propriedades públicas do tipo e das classes base da solução.</summary>
    private static IEnumerable<GraphNode> PropertiesOf(CodeGraph graph, string typeId)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var current = typeId; current != null && seen.Add(current);)
        {
            foreach (var child in graph.GetChildren(current))
                if (child is { Kind: NodeKinds.Property, Accessibility: "public" } && child.Get(NodeProperties.Modifiers)?.Contains("static") != true)
                    yield return child;
            current = graph.GetOutgoing(current).FirstOrDefault(e => e.Kind == EdgeKinds.Inherits && !e.IsExternal)?.Target;
        }
    }

    private static bool AddEdges(CodeGraph graph, Dictionary<string, List<GraphNode>> index, string sourceId, string key)
    {
        if (!index.TryGetValue(key, out var targets)) return false;
        foreach (var target in targets) graph.AddEdge(new GraphEdge(sourceId, target.Id, EdgeKinds.ReadsConfig));
        return true;
    }

    private static Dictionary<string, List<GraphNode>> BuildIndex(CodeGraph graph, GraphBuildOptions options)
    {
        var patterns = options.ConfigurationFilePatterns.Select(ProjectFileScanner.Glob).ToList();
        var configFiles = graph.Nodes
            .Where(n => n.Kind == NodeKinds.File && patterns.Any(p => p.IsMatch(n.Name)))
            .Select(n => n.Id)
            .ToHashSet(StringComparer.Ordinal);

        var index = new Dictionary<string, List<GraphNode>>(StringComparer.OrdinalIgnoreCase);
        foreach (var node in graph.Nodes)
        {
            if (node.Get(NodeProperties.ConfigKey) is not { } key) continue;
            if (!configFiles.Contains(FileOf(graph, node))) continue;
            if (!index.TryGetValue(key, out var list)) index[key] = list = new List<GraphNode>();
            list.Add(node);
        }
        return index;
    }

    /// <summary>Sobe pela hierarquia até o nó de arquivo.</summary>
    internal static string FileOf(CodeGraph graph, GraphNode node)
    {
        var current = node;
        while (current is { Kind: not NodeKinds.File, ParentId: not null })
            current = graph.GetNode(current.ParentId);
        return current?.Id ?? string.Empty;
    }
}
