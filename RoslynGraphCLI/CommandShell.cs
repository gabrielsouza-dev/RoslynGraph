using System.Text.Json;
using System.Text.Json.Serialization;
using RoslynGraph.Hosting;
using RoslynGraph.Model;
using RoslynGraph.Plugins.SemanticGraph;
using RoslynGraph.Querying;

namespace RoslynGraph.Cli;

public sealed record CliArguments(string? Path, bool UseCache, string? Command)
{
    public static CliArguments Parse(string[] args)
    {
        string? path = null, command = null;
        foreach (var arg in args)
        {
            // Split só no primeiro '=' (D-20: caminhos com '=' quebravam).
            var (key, value) = arg.IndexOf('=') is var i and > 0 ? (arg[..i], arg[(i + 1)..]) : (arg, null);
            switch (key)
            {
                case "-p" or "--path": path = value; break;
                case "-c" or "--command": command = value; break;
            }
        }
        path ??= args.FirstOrDefault(a => !a.StartsWith('-'));
        return new CliArguments(path?.Trim('"'), args.Contains("--cache"), command);
    }
}

/// <summary>Interpreta comandos de texto e imprime JSON indentado. Mesma semântica das ferramentas MCP.</summary>
public sealed class CommandShell(GraphSession session, TextWriter output)
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() },
    };

    public void PrintBanner() => output.WriteLine("""
        ╔════════════════════════════════════════════════════════════╗
        ║                     ROSLYN GRAPH CLI                       ║
        ╠════════════════════════════════════════════════════════════╣
        ║ overview                    resumo do grafo                ║
        ║ search <texto>              busca por nome/id              ║
        ║ node <id>                   detalhes de um nó              ║
        ║ children [id]               navegação hierárquica          ║
        ║ in <id> / out <id> [depth]  quem chama / o que chama       ║
        ║ source <id>                 código do nó                   ║
        ║ config <chave>              uso de chaves de configuração  ║
        ║ layers / violations         plugin semântico               ║
        ║ refresh                     atualizar (incremental)        ║
        ║ reload / save [path]        reconstruir / salvar cache     ║
        ║ exit                                                       ║
        ╚════════════════════════════════════════════════════════════╝
        """);

    /// <summary>Executa um comando. Retorna false em erro (útil para código de saída no modo --command).</summary>
    public async Task<bool> ExecuteAsync(string line, string? loadPath = null)
    {
        var parts = line.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var command = parts[0].ToLowerInvariant();
        var arg = parts.Length > 1 ? parts[1] : null;

        try
        {
            switch (command)
            {
                case "load":
                    var result = await session.LoadAsync(loadPath ?? arg ?? throw new ArgumentException("load <path>"),
                        arg == "--cache" ? GraphLoadMode.PreferCache : GraphLoadMode.Rebuild);
                    Write(new { loaded = session.SourcePath, nodes = result.Graph.Nodes.Count, edges = result.Graph.Edges.Count, result.FromCache, diagnostics = result.Diagnostics.Count });
                    break;
                case "refresh":
                    var refreshed = await session.RefreshAsync();
                    Write(new { mode = refreshed.FullRebuild ? "full" : "incremental", refreshed.ChangedDocuments, refreshed.ReanalyzedDocuments, nodes = refreshed.Build.Graph.Nodes.Count });
                    break;
                case "reload":
                    var reloaded = await session.RebuildAsync();
                    Write(new { nodes = reloaded.Graph.Nodes.Count, edges = reloaded.Graph.Edges.Count });
                    break;
                case "overview" or "scan":
                    Write(session.Query.GetOverview());
                    break;
                case "search":
                    Write(session.Query.Search(new SearchRequest { Query = Require(arg, "search <text>"), Limit = 30 }).Items.Select(Summary));
                    break;
                case "node":
                    var resolved = session.Query.Resolve(Require(arg, "node <id>"));
                    Write(resolved.Node is { } n ? n : new { notFound = arg, candidates = resolved.Candidates.Select(Summary) });
                    break;
                case "children":
                    Write(session.Query.GetChildren(arg is null ? null : ResolveId(arg), 0, 200).Items.Select(Summary));
                    break;
                case "in" or "out":
                    var (id, depth) = ParseIdAndDepth(Require(arg, $"{command} <id> [depth]"));
                    var neighbors = session.Query.GetNeighbors(new NeighborRequest
                    {
                        Id = ResolveId(id),
                        Direction = command == "in" ? EdgeDirection.Incoming : EdgeDirection.Outgoing,
                        Depth = depth,
                    });
                    Write(new { center = neighbors.Center.Id, neighbors.Truncated, edges = neighbors.Edges });
                    break;
                case "source":
                    var snippet = await session.GetSourceAsync(ResolveId(Require(arg, "source <id>")));
                    output.WriteLine(snippet is null ? "(no source)" : $"// {snippet.FilePath}:{snippet.StartLine}-{snippet.EndLine}\n{snippet.Text}");
                    break;
                case "config":
                    var key = Require(arg, "config <key>");
                    Write(session.Graph.Nodes
                        .Where(x => x.Get(NodeProperties.ConfigKey)?.StartsWith(key, StringComparison.OrdinalIgnoreCase) == true)
                        .Select(x => new { x.Id, value = x.Get(NodeProperties.Value), readBy = session.Graph.GetIncoming(x.Id).Where(e => e.Kind == EdgeKinds.ReadsConfig).Select(e => e.Source) }));
                    break;
                case "layers":
                    Write(new LayerAnalysis(session.Graph).GetOverview().ToDictionary(kv => kv.Key.ToString(), kv => kv.Value.Count));
                    break;
                case "violations":
                    Write(new LayerAnalysis(session.Graph).FindViolations().Select(v => new { v.SourceType, v.SourceLayer, v.TargetType, v.TargetLayer, edges = v.Edges.Count }));
                    break;
                case "save":
                    Write(new { saved = await session.SaveAsync(arg) });
                    break;
                case "help" or "?":
                    PrintBanner();
                    break;
                default:
                    output.WriteLine($"Unknown command '{command}'. Type 'help'.");
                    return false;
            }
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or KeyNotFoundException or FileNotFoundException)
        {
            output.WriteLine($"Error: {ex.Message}");
            return false;
        }
    }

    private string ResolveId(string idOrName)
        => session.Query.Resolve(idOrName).Node?.Id ?? throw new KeyNotFoundException($"Node '{idOrName}' not found. Try 'search {idOrName}'.");

    private static (string Id, int Depth) ParseIdAndDepth(string arg)
    {
        var lastSpace = arg.LastIndexOf(' ');
        return lastSpace > 0 && int.TryParse(arg[(lastSpace + 1)..], out var d) ? (arg[..lastSpace], d) : (arg, 1);
    }

    private static string Require(string? value, string usage) => string.IsNullOrWhiteSpace(value) ? throw new ArgumentException($"Usage: {usage}") : value;

    private static object Summary(GraphNode n) => new { n.Id, n.Kind, n.Name, layer = n.Get(SemanticProperties.Layer) };

    private void Write(object value) => output.WriteLine(JsonSerializer.Serialize(value, Json));
}
