using System.ComponentModel;
using ModelContextProtocol.Server;
using RoslynGraph.Hosting;
using RoslynGraph.Model;
using RoslynGraph.Querying;

namespace RoslynGraph.Mcp.Tools;

/// <summary>
/// Ferramentas MCP de navegação no grafo. Todas devolvem JSON compacto; erros voltam como
/// <c>{"error": "...", "suggestions": [...]}</c> (em vez de exceção) para a LLM poder se corrigir.
/// </summary>
[McpServerToolType]
public sealed class GraphTools(GraphSession session)
{
    [McpServerTool(Name = "load_solution", Destructive = false, OpenWorld = false)]
    [Description("Loads a .sln/.slnx/.csproj and builds the code graph (types, members, calls, config files). " +
                 "Must be called before other tools unless the server was started with --path. Returns a summary.")]
    public async Task<string> LoadSolution(
        [Description("Absolute path to the .sln, .slnx or .csproj file.")] string path,
        [Description("Reuse the cached graph in .roslyngraph/ if present (much faster, may be stale).")] bool useCache = false,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var result = await session.LoadAsync(path, useCache ? GraphLoadMode.PreferCache : GraphLoadMode.Rebuild, cancellationToken);
            var overview = session.Query.GetOverview();
            return ToolJson.Serialize(new
            {
                loaded = session.SourcePath,
                fromCache = result.FromCache,
                seconds = Math.Round(result.Duration.TotalSeconds, 2),
                nodes = overview.NodeCount,
                edges = overview.EdgeCount,
                nodesByKind = overview.NodesByKind,
                projects = overview.Projects,
                diagnostics = result.Diagnostics.Take(20),
                diagnosticCount = result.Diagnostics.Count,
            });
        }
        catch (Exception ex) when (ex is FileNotFoundException or ArgumentException or InvalidDataException)
        {
            return ToolJson.Error(ex.Message);
        }
    }

    [McpServerTool(Name = "refresh_graph", Destructive = false, OpenWorld = false)]
    [Description("Updates the graph after files changed on disk. Only modified C# documents (and documents that referenced them) " +
                 "are re-analyzed; JSON/MSBuild files are always re-read. Falls back to a full rebuild when files were added/removed " +
                 "or a .csproj/.sln changed. Much faster than load_solution for edit-test loops.")]
    public async Task<string> RefreshGraph(CancellationToken cancellationToken = default)
    {
        try
        {
            var r = await session.RefreshAsync(cancellationToken);
            return ToolJson.Serialize(new
            {
                mode = r.FullRebuild ? "full" : "incremental",
                changedDocuments = r.ChangedDocuments,
                reanalyzedDocuments = r.ReanalyzedDocuments,
                seconds = Math.Round(r.Build.Duration.TotalSeconds, 2),
                nodes = r.Build.Graph.Nodes.Count,
                edges = r.Build.Graph.Edges.Count,
                diagnostics = r.Build.Diagnostics.Take(20),
            });
        }
        catch (InvalidOperationException ex)
        {
            return NotLoaded(ex);
        }
    }

    [McpServerTool(Name = "get_overview", ReadOnly = true)]
    [Description("Summary of the loaded graph: node/edge counts by kind, projects and top-level namespaces. Good first call to orient yourself.")]
    public string GetOverview() => Guard(() =>
    {
        var o = session.Query.GetOverview();
        return ToolJson.Serialize(new
        {
            source = session.SourcePath,
            loadedAt = session.LoadedAt,
            nodes = o.NodeCount,
            edges = o.EdgeCount,
            nodesByKind = o.NodesByKind,
            edgesByKind = o.EdgesByKind,
            projects = o.Projects,
            topNamespaces = o.TopNamespaces,
        });
    });

    [McpServerTool(Name = "search_nodes", ReadOnly = true)]
    [Description("Searches nodes by name or id (case-insensitive; multiple space-separated terms must all match). " +
                 "Exact name matches rank first. Paged.")]
    public string SearchNodes(
        [Description("Text to search, e.g. 'OrderService', 'order save', 'Logging:LogLevel'.")] string query,
        [Description("Optional comma-separated kinds: class, interface, struct, record, enum, method, constructor, property, field, namespace, project, folder, file, json-object, json-array, json-value, package, package-reference, msbuild-property.")] string? kinds = null,
        [Description("Optional project name filter.")] string? project = null,
        [Description("Max items (1-500).")] int limit = 20,
        [Description("Items to skip (paging).")] int offset = 0)
        => Guard(() => ToolJson.Serialize(ToolJson.PageOf(session.Query.Search(new SearchRequest
        {
            Query = query,
            Kinds = SplitList(kinds),
            Project = project,
            Limit = limit,
            Offset = offset,
        }), session)));

    [McpServerTool(Name = "get_node", ReadOnly = true)]
    [Description("Full details of one node (signature, parameters, location, properties, edge counts). " +
                 "Accepts an exact id or a unique simple name. Unknown overloads fall back to the nearest ancestor.")]
    public async Task<string> GetNode(
        [Description("Node id (e.g. 'Shop.OrderService.Place(decimal)', 'namespace:Shop', 'json:App/appsettings.json#Logging') or simple name.")] string id,
        [Description("Also include the source code / raw JSON of the node.")] bool includeSource = false,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var resolved = session.Query.Resolve(id);
            if (resolved.Node is not { } node)
                return ToolJson.Error($"Node '{id}' not found.", resolved.Candidates.Select(c => ToolJson.Summary(c, session)));

            var graph = session.Graph;
            var source = includeSource ? await session.GetSourceAsync(node.Id, 300, cancellationToken) : null;
            return ToolJson.Serialize(new
            {
                node = ToolJson.Detail(node, session),
                resolvedFrom = resolved.IsFallback ? id : null,
                childCount = graph.GetChildren(node.Id).Count,
                outgoing = CountByKind(graph.GetOutgoing(node.Id)),
                incoming = CountByKind(graph.GetIncoming(node.Id)),
                source = source?.Text,
                sourceTruncated = source?.Truncated == true ? true : (bool?)null,
            });
        }
        catch (InvalidOperationException ex)
        {
            return NotLoaded(ex);
        }
    }

    [McpServerTool(Name = "list_children", ReadOnly = true)]
    [Description("Hierarchical navigation, like a file explorer. Without id: projects and top-level namespaces. " +
                 "Namespace → types → members; project → folders → files → JSON keys. Paged.")]
    public string ListChildren(
        [Description("Parent node id; omit for the root.")] string? id = null,
        [Description("Max items (1-500).")] int limit = 50,
        [Description("Items to skip (paging).")] int offset = 0)
        => Guard(() =>
        {
            string? parentId = null;
            if (!string.IsNullOrWhiteSpace(id))
            {
                var resolved = session.Query.Resolve(id);
                if (resolved.Node is null)
                    return ToolJson.Error($"Node '{id}' not found.", resolved.Candidates.Select(c => ToolJson.Summary(c, session)));
                parentId = resolved.Node.Id;
            }
            var page = session.Query.GetChildren(parentId, offset, limit);
            return ToolJson.Serialize(new
            {
                parent = parentId ?? NodeIds.Solution,
                total = page.Total,
                offset = page.Offset,
                hasMore = page.HasMore,
                items = page.Items.Select(n => ToolJson.Summary(n, session)),
            });
        });

    [McpServerTool(Name = "get_neighbors", ReadOnly = true)]
    [Description("Dependencies and dependents of a node. direction='out' = what it calls/uses; 'in' = who calls/uses it; 'both'. " +
                 "Edge kinds: invokes, creates, inherits, implements, uses, accesses (property/field), reads-config, depends-on (project → project/package). depth up to 4.")]
    public string GetNeighbors(
        [Description("Node id or unique simple name.")] string id,
        [Description("out | in | both")] string direction = "both",
        [Description("Optional comma-separated edge kinds to follow.")] string? edgeKinds = null,
        [Description("Traversal depth (1-4).")] int depth = 1,
        [Description("Max edges returned (1-500).")] int limit = 50,
        [Description("Include edges to symbols outside the solution (BCL/NuGet).")] bool includeExternal = true)
        => Guard(() =>
        {
            EdgeDirection? dir = direction.Trim().ToLowerInvariant() switch
            {
                "out" or "outgoing" => EdgeDirection.Outgoing,
                "in" or "incoming" => EdgeDirection.Incoming,
                "both" or "" => EdgeDirection.Both,
                _ => null,
            };
            if (dir is null) return ToolJson.Error($"Invalid direction '{direction}'. Use out, in or both.");

            var resolved = session.Query.Resolve(id);
            if (resolved.Node is not { } node)
                return ToolJson.Error($"Node '{id}' not found.", resolved.Candidates.Select(c => ToolJson.Summary(c, session)));

            var n = session.Query.GetNeighbors(new NeighborRequest
            {
                Id = node.Id,
                Direction = dir.Value,
                EdgeKinds = SplitList(edgeKinds),
                Depth = depth,
                Limit = limit,
                IncludeExternal = includeExternal,
            });
            return ToolJson.Serialize(new
            {
                center = n.Center.Id,
                truncated = n.Truncated ? true : (bool?)null,
                edges = n.Edges.Select(ToolJson.Edge),
                nodes = n.Nodes.Select(x => ToolJson.Summary(x, session)),
            });
        });

    [McpServerTool(Name = "get_source", ReadOnly = true)]
    [Description("Source code of a node read from disk (C# declaration lines, raw JSON of a key, or the whole file).")]
    public async Task<string> GetSource(
        [Description("Node id or unique simple name.")] string id,
        [Description("Max lines returned.")] int maxLines = 200,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var resolved = session.Query.Resolve(id);
            if (resolved.Node is not { } node)
                return ToolJson.Error($"Node '{id}' not found.", resolved.Candidates.Select(c => ToolJson.Summary(c, session)));
            var snippet = await session.GetSourceAsync(node.Id, maxLines, cancellationToken);
            if (snippet is null) return ToolJson.Error($"No source available for '{node.Id}' (kind {node.Kind}).");
            return ToolJson.Serialize(new
            {
                id = node.Id,
                file = snippet.FilePath,
                startLine = snippet.StartLine,
                endLine = snippet.EndLine,
                truncated = snippet.Truncated ? true : (bool?)null,
                text = snippet.Text,
            });
        }
        catch (InvalidOperationException ex)
        {
            return NotLoaded(ex);
        }
    }

    [McpServerTool(Name = "find_config_usages", ReadOnly = true)]
    [Description("Finds configuration keys (appsettings*.json etc.) matching a path like 'Logging:LogLevel' and the code that reads them " +
                 "(edges reads-config). Also lists code reading keys that do not exist in any config file.")]
    public string FindConfigUsages(
        [Description("Configuration key path, case-insensitive, ':' separated. Prefix matches are returned when there is no exact match.")] string key,
        [Description("Max keys returned.")] int limit = 50)
        => Guard(() =>
        {
            var graph = session.Graph;
            var normalized = key.Trim().Trim(':');
            var withKey = graph.Nodes.Where(n => n.Get(NodeProperties.ConfigKey) != null).ToList();
            var matches = withKey.Where(n => string.Equals(n.Get(NodeProperties.ConfigKey), normalized, StringComparison.OrdinalIgnoreCase)).ToList();
            if (matches.Count == 0)
                matches = withKey.Where(n => n.Get(NodeProperties.ConfigKey)!.StartsWith(normalized, StringComparison.OrdinalIgnoreCase)).ToList();

            var unresolved = graph.Nodes
                .Where(n => n.Get(NodeProperties.UnresolvedConfigKeys) is { } u
                            && u.Split(", ").Any(k => k.StartsWith(normalized, StringComparison.OrdinalIgnoreCase)))
                .Select(n => new { id = n.Id, keys = n.Get(NodeProperties.UnresolvedConfigKeys) });

            return ToolJson.Serialize(new
            {
                keys = matches.Take(Math.Clamp(limit, 1, 500)).Select(n => new
                {
                    id = n.Id,
                    key = n.Get(NodeProperties.ConfigKey),
                    valueType = n.Get(NodeProperties.ValueType),
                    value = n.Get(NodeProperties.Value),
                    readBy = graph.GetIncoming(n.Id).Where(e => e.Kind == EdgeKinds.ReadsConfig).Select(e => e.Source),
                }),
                total = matches.Count,
                unresolvedReads = unresolved,
            });
        });

    [McpServerTool(Name = "save_graph", Destructive = false)]
    [Description("Saves the current graph as JSON (default: <solution dir>/.roslyngraph/<name>.graph.json) so the next load_solution(useCache=true) is instant.")]
    public async Task<string> SaveGraph(
        [Description("Optional output path.")] string? path = null,
        CancellationToken cancellationToken = default)
    {
        try
        {
            return ToolJson.Serialize(new { saved = await session.SaveAsync(path, cancellationToken) });
        }
        catch (InvalidOperationException ex)
        {
            return NotLoaded(ex);
        }
        catch (ArgumentException ex)
        {
            return ToolJson.Error(ex.Message);
        }
    }

    private string Guard(Func<string> action)
    {
        try
        {
            return action();
        }
        catch (InvalidOperationException ex)
        {
            return NotLoaded(ex);
        }
        catch (KeyNotFoundException ex)
        {
            return ToolJson.Error(ex.Message);
        }
    }

    private string NotLoaded(InvalidOperationException ex)
        => ToolJson.Error(session.IsLoading
            ? "The graph is still being built (server started with --path). Retry in a few seconds."
            : ex.Message);

    private static Dictionary<string, int> CountByKind(IReadOnlyList<GraphEdge> edges)
        => edges.GroupBy(e => e.Kind).ToDictionary(g => g.Key, g => g.Count());

    internal static string[]? SplitList(string? csv)
        => string.IsNullOrWhiteSpace(csv) ? null : csv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}
