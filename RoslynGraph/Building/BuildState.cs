using Microsoft.CodeAnalysis;
using RoslynGraph.Documents;

namespace RoslynGraph.Building;

/// <summary>
/// Estado de uma construção, guardado pela sessão para atualização incremental: a <see cref="Solution"/> atual,
/// o fragmento extraído de cada documento C# e o "carimbo" (data de modificação + tamanho) dos arquivos.
/// </summary>
public sealed class BuildState
{
    private readonly Dictionary<DocumentId, DocumentEntry> _documents = new();
    private readonly Dictionary<string, FileStamp> _projectFiles = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, List<DocumentId>>? _producers;

    internal BuildState(Solution solution, string sourcePath)
    {
        Solution = solution;
        SourcePath = sourcePath;
    }

    public Solution Solution { get; internal set; }
    public string SourcePath { get; }
    public int DocumentCount => _documents.Count;

    internal sealed record DocumentEntry(DocumentId Id, string ProjectName, string FilePath, FileStamp Stamp, GraphFragment Fragment);

    internal readonly record struct FileStamp(long Ticks, long Length)
    {
        public static FileStamp Of(string? path)
        {
            if (path is null) return default;
            var info = new FileInfo(path);
            return info.Exists ? new FileStamp(info.LastWriteTimeUtc.Ticks, info.Length) : new FileStamp(-1, -1);
        }
    }

    internal void SetDocument(Document document, string projectName, GraphFragment fragment)
    {
        var path = document.FilePath ?? $"{projectName}/{document.Name}";
        _documents[document.Id] = new DocumentEntry(document.Id, projectName, path, FileStamp.Of(document.FilePath), fragment);
        _producers = null;
    }

    /// <summary>Fragmentos na ordem (projeto, caminho) usada na construção completa — mantém o determinismo.</summary>
    internal IEnumerable<GraphFragment> OrderedFragments()
        => _documents.Values
            .OrderBy(d => d.ProjectName, StringComparer.Ordinal)
            .ThenBy(d => d.FilePath, StringComparer.Ordinal)
            .Select(d => d.Fragment);

    internal IEnumerable<DocumentEntry> ChangedDocuments()
        => _documents.Values.Where(d => FileStamp.Of(d.FilePath) != d.Stamp);

    /// <summary>Documentos cujo fragmento contém o nó (um tipo partial pode vir de vários).</summary>
    internal IReadOnlyList<DocumentId> DocumentsProducing(string nodeId)
    {
        _producers ??= _documents.Values
            .SelectMany(d => d.Fragment.Nodes.Select(n => (n.Id, d.Id)))
            .GroupBy(x => x.Item1, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Select(x => x.Item2).Distinct().ToList(), StringComparer.Ordinal);
        return _producers.TryGetValue(nodeId, out var list) ? list : [];
    }

    internal void CaptureProjectFiles()
    {
        _projectFiles.Clear();
        _projectFiles[SourcePath] = FileStamp.Of(SourcePath);
        foreach (var project in Solution.Projects)
            if (project.FilePath is { } path) _projectFiles[path] = FileStamp.Of(path);
    }

    /// <summary>
    /// Mudança estrutural exige recarregar a solução: .sln/.csproj alterado, documento removido ou
    /// arquivo .cs novo no diretório de algum projeto.
    /// </summary>
    internal bool HasStructuralChanges(GraphBuildOptions options)
    {
        if (_projectFiles.Any(p => FileStamp.Of(p.Key) != p.Value)) return true;
        if (_documents.Values.Any(d => !File.Exists(d.FilePath))) return true;

        var known = new HashSet<string>(_documents.Values.Select(d => Path.GetFullPath(d.FilePath)), StringComparer.OrdinalIgnoreCase);
        foreach (var dir in Solution.Projects.Select(p => p.FilePath).OfType<string>().Select(Path.GetDirectoryName).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!Directory.Exists(dir)) continue;
            foreach (var file in EnumerateSources(dir, options))
                if (!known.Contains(file)) return true;
        }
        return false;
    }

    private static IEnumerable<string> EnumerateSources(string dir, GraphBuildOptions options)
    {
        var pending = new Stack<string>([dir]);
        while (pending.Count > 0)
        {
            var current = pending.Pop();
            string[] files, subdirs;
            try
            {
                files = Directory.GetFiles(current, "*.cs");
                subdirs = Directory.GetDirectories(current);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }
            foreach (var f in files)
                if (!f.EndsWith(".g.cs", StringComparison.OrdinalIgnoreCase) && !f.EndsWith(".designer.cs", StringComparison.OrdinalIgnoreCase))
                    yield return Path.GetFullPath(f);
            foreach (var sub in subdirs)
            {
                var name = Path.GetFileName(sub);
                if (!options.ExcludedDirectories.Contains(name) && !name.StartsWith('.')) pending.Push(sub);
            }
        }
    }
}
