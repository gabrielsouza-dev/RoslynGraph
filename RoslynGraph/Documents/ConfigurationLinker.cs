using RoslynGraph.Building;
using RoslynGraph.Model;

namespace RoslynGraph.Documents;

/// <summary>
/// Liga leituras de configuração no código (<c>config["A:B"]</c>) aos nós JSON com o mesmo
/// <see cref="NodeProperties.ConfigKey"/>, apenas em arquivos que casam com
/// <see cref="GraphBuildOptions.ConfigurationFilePatterns"/>. Comparação case-insensitive, como no .NET.
/// Chaves sem correspondência ficam registradas no nó de origem (<see cref="NodeProperties.UnresolvedConfigKeys"/>).
/// </summary>
internal static class ConfigurationLinker
{
    public static void Link(CodeGraph graph, IReadOnlyList<(string SourceId, string Key)> references, GraphBuildOptions options)
    {
        if (references.Count == 0) return;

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

        foreach (var group in references.Distinct().GroupBy(r => r.SourceId))
        {
            var unresolved = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (sourceId, key) in group)
            {
                if (index.TryGetValue(key, out var targets))
                    foreach (var target in targets) graph.AddEdge(new GraphEdge(sourceId, target.Id, EdgeKinds.ReadsConfig));
                else
                    unresolved.Add(key);
            }
            if (unresolved.Count > 0) graph.GetNode(group.Key)?.Set(NodeProperties.UnresolvedConfigKeys, string.Join(", ", unresolved));
        }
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
