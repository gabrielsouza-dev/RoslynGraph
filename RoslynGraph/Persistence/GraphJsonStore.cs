using System.Text.Json;
using System.Text.Json.Serialization;
using RoslynGraph.Model;

namespace RoslynGraph.Persistence;

/// <summary>
/// Salva/carrega o grafo em JSON. O caminho padrão fica em <c>&lt;dir da solução&gt;/.roslyngraph/</c> e
/// nunca coincide com o arquivo de entrada (D-01). Escrita atômica: grava em arquivo temporário e move.
/// </summary>
public static class GraphJsonStore
{
    public const int SchemaVersion = 1;
    public const string DirectoryName = ".roslyngraph";

    public static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = false,
    };

    public static string GetDefaultPath(string sourcePath)
    {
        var full = Path.GetFullPath(sourcePath);
        var dir = Path.GetDirectoryName(full) ?? Directory.GetCurrentDirectory();
        var name = Path.GetFileNameWithoutExtension(full);
        var ext = Path.GetExtension(full).TrimStart('.').ToLowerInvariant();
        // Inclui a extensão para que App.sln e App.csproj no mesmo diretório não compartilhem cache.
        return Path.Combine(dir, DirectoryName, $"{name}.{ext}.graph.json");
    }

    public static async Task SaveAsync(CodeGraph graph, string path, string? sourcePath = null, CancellationToken ct = default)
    {
        var full = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);

        var document = new GraphDocument
        {
            SchemaVersion = SchemaVersion,
            Source = sourcePath is null ? null : Path.GetFullPath(sourcePath),
            CreatedAt = DateTimeOffset.UtcNow,
            Nodes = graph.Nodes.ToList(),
            Edges = graph.Edges.ToList(),
        };

        var temp = full + ".tmp";
        await using (var stream = File.Create(temp))
            await JsonSerializer.SerializeAsync(stream, document, SerializerOptions, ct).ConfigureAwait(false);
        File.Move(temp, full, overwrite: true);
    }

    /// <summary>Carrega o grafo; <c>null</c> se o arquivo não existe. Versão de schema desconhecida → <see cref="InvalidDataException"/>.</summary>
    public static async Task<CodeGraph?> LoadAsync(string path, CancellationToken ct = default)
    {
        if (!File.Exists(path)) return null;

        GraphDocument? document;
        await using (var stream = File.OpenRead(path))
            document = await JsonSerializer.DeserializeAsync<GraphDocument>(stream, SerializerOptions, ct).ConfigureAwait(false);

        if (document is null) throw new InvalidDataException($"Empty graph file: {path}");
        if (document.SchemaVersion != SchemaVersion)
            throw new InvalidDataException($"Unsupported graph schema version {document.SchemaVersion} (expected {SchemaVersion}). Rebuild the graph.");

        var graph = new CodeGraph();
        foreach (var node in document.Nodes) graph.AddNode(node);
        foreach (var edge in document.Edges) graph.AddEdge(edge);
        return graph;
    }

    private sealed class GraphDocument
    {
        public int SchemaVersion { get; init; }
        public string? Source { get; init; }
        public DateTimeOffset CreatedAt { get; init; }
        public List<GraphNode> Nodes { get; init; } = new();
        public List<GraphEdge> Edges { get; init; } = new();
    }
}
