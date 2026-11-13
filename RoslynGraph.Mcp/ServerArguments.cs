using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using RoslynGraph.Hosting;

namespace RoslynGraph.Mcp;

/// <summary>Argumentos de linha de comando do servidor (<c>--path=</c>, <c>--cache</c>, <c>--no-documents</c>) e variável <c>ROSLYNGRAPH_PATH</c>.</summary>
public sealed record ServerArguments(string? Path, bool UseCache, bool NoDocuments)
{
    public const string Instructions = """
        RoslynGraph exposes a C# solution as a navigable graph (Roslyn semantic analysis) plus JSON config files.
        Workflow: load_solution(path) once (skip if the server was started with --path) → get_overview →
        search_nodes / list_children to find nodes → get_node / get_neighbors to understand relations →
        get_source only for the few nodes whose code you really need.
        Ids: C# symbols use fully-qualified names with parameter types, e.g. 'Shop.OrderService.Place(decimal)';
        other nodes are prefixed: 'project:App', 'namespace:Shop', 'folder:App/Config', 'file:App/appsettings.json',
        'json:App/appsettings.json#Logging:LogLevel', 'package:Newtonsoft.Json', 'msbuild:App/App.csproj#Property:TargetFramework'.
        Simple names are accepted when unique. list_children() with no id shows projects, namespaces and 'packages' (NuGet).
        Edges: invokes, creates, inherits, implements, uses (signature types), accesses (property/field reads and writes),
        reads-config (code → JSON key; options classes → section), depends-on (project → project / NuGet package).
        get_neighbors(direction='in') answers "who calls/uses X"; find_config_usages answers "who reads this setting".
        After editing files, call refresh_graph (incremental) instead of load_solution.
        Responses are paged (limit/offset, hasMore); prefer small limits.
        """;

    public static ServerArguments Parse(string[] args)
    {
        string? path = null;
        foreach (var arg in args)
        {
            if (arg.StartsWith("--path=", StringComparison.Ordinal)) path = arg["--path=".Length..];
            else if (arg.StartsWith("-p=", StringComparison.Ordinal)) path = arg["-p=".Length..];
        }
        path ??= Environment.GetEnvironmentVariable("ROSLYNGRAPH_PATH");
        return new ServerArguments(
            string.IsNullOrWhiteSpace(path) ? null : path.Trim('"'),
            args.Contains("--cache"),
            args.Contains("--no-documents"));
    }
}

/// <summary>Carrega a solução informada em <c>--path</c> em segundo plano, sem atrasar o handshake MCP.</summary>
internal sealed class PreloadService(GraphSession session, ServerArguments arguments, ILogger<PreloadService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (arguments.Path is null) return;
        try
        {
            logger.LogInformation("Preloading {Path}", arguments.Path);
            var result = await session.LoadAsync(arguments.Path, arguments.UseCache ? GraphLoadMode.PreferCache : GraphLoadMode.Rebuild, stoppingToken);
            logger.LogInformation("Graph ready: {Nodes} nodes, {Edges} edges in {Seconds:0.0}s", result.Graph.Nodes.Count, result.Graph.Edges.Count, result.Duration.TotalSeconds);
            foreach (var d in result.Diagnostics.Take(20)) logger.LogWarning("{Diagnostic}", d);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Failed to preload {Path}", arguments.Path);
        }
    }
}
