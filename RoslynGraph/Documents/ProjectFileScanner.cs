using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using RoslynGraph.Building;

namespace RoslynGraph.Documents;

/// <summary>Arquivo não-C# atribuído a um projeto.</summary>
public sealed record ProjectFile(string ProjectName, string FullPath, string RelativePath);

/// <summary>
/// Encontra arquivos não-C# de cada projeto. O <c>Project</c> do Roslyn não expõe itens MSBuild como
/// <c>Content</c>/<c>None</c>, então a varredura é feita no diretório do projeto (ignorando bin/obj etc.),
/// complementada pelos <c>AdditionalDocuments</c>. Cada arquivo pertence ao projeto mais profundo que o contém.
/// </summary>
internal static class ProjectFileScanner
{
    public static List<ProjectFile> Scan(Solution solution, GraphBuildOptions options, IReadOnlyList<IDocumentNodeProvider> providers)
    {
        if (providers.Count == 0) return [];

        var projectDirs = solution.Projects
            .Where(p => !string.IsNullOrEmpty(p.FilePath))
            .GroupBy(p => Path.GetFullPath(Path.GetDirectoryName(p.FilePath!)!), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => ProjectNames.Of(g.First()), StringComparer.OrdinalIgnoreCase);

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var files = new List<ProjectFile>();

        foreach (var (dir, project) in projectDirs)
        {
            foreach (var file in Enumerate(dir, dir, projectDirs, options))
            {
                if (IsCandidate(file, options, providers) && seen.Add(file))
                    files.Add(new ProjectFile(project, file, Path.GetRelativePath(dir, file)));
            }
        }

        foreach (var project in solution.Projects)
        {
            foreach (var doc in project.AdditionalDocuments)
            {
                if (doc.FilePath is not { } path) continue;
                path = Path.GetFullPath(path);
                if (IsCandidate(path, options, providers) && seen.Add(path))
                    files.Add(new ProjectFile(ProjectNames.Of(project), path, Path.GetFileName(path)));
            }
        }

        return files.OrderBy(f => f.ProjectName, StringComparer.Ordinal).ThenBy(f => f.RelativePath, StringComparer.Ordinal).ToList();
    }

    private static IEnumerable<string> Enumerate(string root, string dir, Dictionary<string, string> projectDirs, GraphBuildOptions options)
    {
        IEnumerable<string> entries;
        try { entries = Directory.EnumerateFiles(dir); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { yield break; }
        foreach (var f in entries) yield return f;

        IEnumerable<string> subdirs;
        try { subdirs = Directory.EnumerateDirectories(dir); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { yield break; }

        foreach (var sub in subdirs)
        {
            var name = Path.GetFileName(sub);
            if (options.ExcludedDirectories.Contains(name) || name.StartsWith('.')) continue;
            // Diretório de outro projeto: os arquivos pertencem a ele, não ao projeto externo.
            if (!string.Equals(sub, root, StringComparison.OrdinalIgnoreCase) && projectDirs.ContainsKey(Path.GetFullPath(sub))) continue;
            foreach (var f in Enumerate(root, sub, projectDirs, options)) yield return f;
        }
    }

    private static bool IsCandidate(string path, GraphBuildOptions options, IReadOnlyList<IDocumentNodeProvider> providers)
    {
        var name = Path.GetFileName(path);
        if (options.ExcludedFileNames.Contains(name)) return false;
        if (options.ExcludedFileSuffixes.Any(s => name.EndsWith(s, StringComparison.OrdinalIgnoreCase))) return false;
        return providers.Any(p => p.CanHandle(path));
    }

    /// <summary>Converte um padrão simples (<c>*</c>, <c>?</c>) em regex case-insensitive.</summary>
    public static Regex Glob(string pattern) =>
        new("^" + Regex.Escape(pattern).Replace(@"\*", ".*").Replace(@"\?", ".") + "$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
}

internal static class ProjectNames
{
    /// <summary>Nome do projeto sem o sufixo de multi-target do MSBuild (ex.: "App(net8.0)" → "App").</summary>
    public static string Of(Project project)
    {
        var name = project.Name;
        var paren = name.LastIndexOf('(');
        return paren > 0 && name.EndsWith(')') ? name[..paren] : name;
    }
}
