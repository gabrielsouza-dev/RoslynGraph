using RoslynGraph.Building;
using RoslynGraph.Documents;
using RoslynGraph.Model;
using RoslynGraph.Persistence;
using RoslynGraph.Querying;

namespace RoslynGraph.Hosting;

public enum GraphLoadMode
{
    /// <summary>Sempre reconstrói a partir do código.</summary>
    Rebuild,
    /// <summary>Usa o cache em disco (<c>.roslyngraph/</c>) se existir; senão reconstrói.</summary>
    PreferCache,
    /// <summary>Se o mesmo caminho já está carregado nesta sessão, reaproveita; senão reconstrói.</summary>
    ReuseLoaded,
}

/// <summary>Resultado de <see cref="GraphSession.RefreshAsync"/>.</summary>
public sealed record RefreshResult(GraphBuildResult Build, bool FullRebuild, int ChangedDocuments, int ReanalyzedDocuments);

/// <summary>Trecho de código-fonte de um nó.</summary>
public sealed record SourceSnippet(string FilePath, int StartLine, int EndLine, string Text, bool Truncated);

/// <summary>
/// Fachada usada pelos front-ends: carrega/reconstrói o grafo, expõe consultas e lê código sob demanda.
/// Carregamentos são serializados (um por vez); consultas leem um snapshot imutável e podem ser concorrentes.
/// </summary>
public sealed class GraphSession : IAsyncDisposable
{
    private readonly ISolutionLoader _loader;
    private readonly GraphBuilder _builder;
    private readonly SemaphoreSlim _loadLock = new(1, 1);
    private volatile Snapshot? _snapshot;
    private IDisposable? _workspaceOwner;

    internal GraphSession(ISolutionLoader loader, GraphBuilder builder)
    {
        _loader = loader;
        _builder = builder;
    }

    private sealed record Snapshot(string SourcePath, GraphQuery Query, DateTimeOffset LoadedAt, IReadOnlyList<string> Diagnostics, bool FromCache, BuildState? State = null);

    public bool IsLoaded => _snapshot != null;

    /// <summary>Há um carregamento em andamento (o snapshot anterior, se houver, continua consultável).</summary>
    public bool IsLoading => _loadLock.CurrentCount == 0;
    public string? SourcePath => _snapshot?.SourcePath;
    public DateTimeOffset? LoadedAt => _snapshot?.LoadedAt;
    public IReadOnlyList<string> Diagnostics => _snapshot?.Diagnostics ?? [];

    public CodeGraph Graph => Query.Graph;

    /// <summary>Consultas sobre o grafo carregado. Lança se nada foi carregado ainda.</summary>
    public GraphQuery Query => _snapshot?.Query
        ?? throw new InvalidOperationException("No graph loaded. Call LoadAsync (MCP: load_solution) first.");

    public async Task<GraphBuildResult> LoadAsync(string path, GraphLoadMode mode = GraphLoadMode.Rebuild, CancellationToken ct = default)
    {
        var fullPath = Path.GetFullPath(path);
        await _loadLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (mode == GraphLoadMode.ReuseLoaded && _snapshot is { } current
                && string.Equals(current.SourcePath, fullPath, StringComparison.OrdinalIgnoreCase))
                return new GraphBuildResult(current.Query.Graph, current.Diagnostics, TimeSpan.Zero, current.FromCache);

            if (mode == GraphLoadMode.PreferCache)
            {
                var started = DateTimeOffset.UtcNow;
                var cached = await GraphJsonStore.LoadAsync(GraphJsonStore.GetDefaultPath(fullPath), ct).ConfigureAwait(false);
                if (cached != null)
                {
                    Publish(new Snapshot(fullPath, new GraphQuery(cached), DateTimeOffset.UtcNow, [], FromCache: true), owner: null);
                    return new GraphBuildResult(cached, [], DateTimeOffset.UtcNow - started, FromCache: true);
                }
            }

            var loaded = await _loader.LoadAsync(fullPath, ct).ConfigureAwait(false);
            try
            {
                var result = await _builder.BuildAsync(loaded.Solution, fullPath, ct).ConfigureAwait(false);
                var diagnostics = loaded.Diagnostics.Concat(result.Diagnostics).ToList();
                Publish(new Snapshot(fullPath, new GraphQuery(result.Graph), DateTimeOffset.UtcNow, diagnostics, FromCache: false, result.State), loaded.Owner);
                return result with { Diagnostics = diagnostics };
            }
            catch
            {
                loaded.Owner?.Dispose();
                throw;
            }
        }
        finally
        {
            _loadLock.Release();
        }
    }

    /// <summary>
    /// Atualiza o grafo a partir do disco reanalisando só os documentos C# alterados (e os dependentes deles);
    /// JSON/MSBuild são sempre relidos. Faz rebuild completo quando a mudança é estrutural (arquivo .cs novo/removido,
    /// .csproj/.sln alterado) ou quando o grafo veio do cache.
    /// </summary>
    public async Task<RefreshResult> RefreshAsync(CancellationToken ct = default)
    {
        var path = SourcePath ?? throw new InvalidOperationException("No graph loaded. Call LoadAsync (MCP: load_solution) first.");

        await _loadLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_snapshot is { State: { } state } current)
            {
                var outcome = await _builder.RefreshAsync(state, current.Query.Graph, ct).ConfigureAwait(false);
                if (outcome is { } o)
                {
                    Publish(current with { Query = new GraphQuery(o.Result.Graph), LoadedAt = DateTimeOffset.UtcNow, Diagnostics = o.Result.Diagnostics }, _workspaceOwner);
                    return new RefreshResult(o.Result, FullRebuild: false, o.Changed, o.Reanalyzed);
                }
            }
        }
        finally
        {
            _loadLock.Release();
        }

        var full = await LoadAsync(path, GraphLoadMode.Rebuild, ct).ConfigureAwait(false);
        return new RefreshResult(full, FullRebuild: true, ChangedDocuments: 0, ReanalyzedDocuments: full.State?.DocumentCount ?? 0);
    }

    /// <summary>Reconstrói o grafo do caminho atualmente carregado.</summary>
    public Task<GraphBuildResult> RebuildAsync(CancellationToken ct = default)
        => LoadAsync(SourcePath ?? throw new InvalidOperationException("No graph loaded."), GraphLoadMode.Rebuild, ct);

    /// <summary>Salva o grafo atual. Sem caminho, usa <see cref="GraphJsonStore.GetDefaultPath"/>. Retorna o caminho final.</summary>
    public async Task<string> SaveAsync(string? path = null, CancellationToken ct = default)
    {
        var snapshot = _snapshot ?? throw new InvalidOperationException("No graph loaded.");
        var target = Path.GetFullPath(path ?? GraphJsonStore.GetDefaultPath(snapshot.SourcePath));
        if (string.Equals(target, snapshot.SourcePath, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Refusing to overwrite the source solution/project file.", nameof(path));
        await GraphJsonStore.SaveAsync(snapshot.Query.Graph, target, snapshot.SourcePath, ct).ConfigureAwait(false);
        return target;
    }

    /// <summary>
    /// Código do nó lido do disco: linhas da declaração (C#), o JSON bruto da chave (json-*) ou o arquivo inteiro.
    /// </summary>
    public async Task<SourceSnippet?> GetSourceAsync(string id, int maxLines = 200, CancellationToken ct = default)
    {
        var graph = Graph;
        if (graph.GetNode(id) is not { } node) return null;
        maxLines = Math.Clamp(maxLines, 1, 5000);

        if (node.Kind.StartsWith("json-", StringComparison.Ordinal))
        {
            var file = graph.GetNode(ConfigurationLinker.FileOf(graph, node));
            if (file?.Get(NodeProperties.FilePath) is not { } jsonPath || !File.Exists(jsonPath)) return null;
            var raw = JsonDocumentNodeProvider.GetRawText(await File.ReadAllTextAsync(jsonPath, ct).ConfigureAwait(false), node.Get(NodeProperties.ConfigKey));
            return raw is null ? null : Truncate(jsonPath, 1, raw.Split('\n'), maxLines);
        }

        if (node.Location is not { } location || !File.Exists(location.FilePath)) return null;
        var lines = await File.ReadAllLinesAsync(location.FilePath, ct).ConfigureAwait(false);
        var start = Math.Clamp(location.StartLine, 1, Math.Max(1, lines.Length));
        var end = Math.Clamp(location.EndLine, start, Math.Max(start, lines.Length));
        return Truncate(location.FilePath, start, lines[(start - 1)..end], maxLines);
    }

    private static SourceSnippet Truncate(string path, int start, string[] lines, int maxLines)
    {
        var truncated = lines.Length > maxLines;
        var taken = truncated ? lines[..maxLines] : lines;
        return new SourceSnippet(path, start, start + taken.Length - 1, string.Join('\n', taken.Select(l => l.TrimEnd('\r'))), truncated);
    }

    private void Publish(Snapshot snapshot, IDisposable? owner)
    {
        var previousOwner = _workspaceOwner;
        _snapshot = snapshot;
        _workspaceOwner = owner;
        if (!ReferenceEquals(previousOwner, owner)) previousOwner?.Dispose();
    }

    public ValueTask DisposeAsync()
    {
        _workspaceOwner?.Dispose();
        _workspaceOwner = null;
        _loadLock.Dispose();
        return ValueTask.CompletedTask;
    }
}
