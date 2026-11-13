using System.Diagnostics;
using Microsoft.CodeAnalysis;
using RoslynGraph.Documents;
using RoslynGraph.Model;

namespace RoslynGraph.Building;

/// <summary>
/// Pipeline de construção: solução → nós de projeto → C# (paralelo) → documentos → links de configuração → enrichers.
/// </summary>
public sealed class GraphBuilder(
    GraphBuildOptions options,
    IReadOnlyList<IDocumentNodeProvider> documentProviders,
    IReadOnlyList<IGraphEnricher> enrichers)
{
    public async Task<GraphBuildResult> BuildAsync(Solution solution, string sourcePath, CancellationToken ct = default)
    {
        var stopwatch = Stopwatch.StartNew();
        var graph = new CodeGraph();
        var diagnostics = new List<string>();

        graph.AddNode(new GraphNode
        {
            Id = NodeIds.Solution,
            Kind = NodeKinds.Solution,
            Name = Path.GetFileNameWithoutExtension(sourcePath),
        }.Set(NodeProperties.FilePath, Path.GetFullPath(sourcePath)));

        var csharpProjects = solution.Projects.Where(p => p.Language == LanguageNames.CSharp).ToList();
        foreach (var project in csharpProjects.OrderBy(ProjectNames.Of, StringComparer.Ordinal))
        {
            graph.AddNode(new GraphNode
            {
                Id = NodeIds.Project(ProjectNames.Of(project)),
                Kind = NodeKinds.Project,
                Name = ProjectNames.Of(project),
                ParentId = NodeIds.Solution,
                Project = ProjectNames.Of(project),
            }.Set(NodeProperties.FilePath, project.FilePath));
        }

        // ProjectReference: dependências entre projetos vêm do próprio Roslyn (mais confiável que ler o XML).
        foreach (var project in csharpProjects)
            foreach (var reference in project.ProjectReferences)
                if (solution.GetProject(reference.ProjectId) is { Language: LanguageNames.CSharp } target && ProjectNames.Of(target) != ProjectNames.Of(project))
                    graph.AddEdge(new GraphEdge(NodeIds.Project(ProjectNames.Of(project)), NodeIds.Project(ProjectNames.Of(target)), EdgeKinds.DependsOn));

        var config = new ConfigUsages();
        foreach (var fragment in await ExtractCSharpAsync(csharpProjects, ct).ConfigureAwait(false))
            Merge(graph, fragment, diagnostics, config);

        if (options.IncludeDocuments)
        {
            foreach (var fragment in await ExtractDocumentsAsync(solution, graph, diagnostics, ct).ConfigureAwait(false))
                Merge(graph, fragment, diagnostics, config);
        }

        ConfigurationLinker.Link(graph, config.References, config.Bindings, options);

        var context = new GraphEnrichmentContext(graph, solution, options);
        foreach (var enricher in enrichers)
        {
            try
            {
                await enricher.EnrichAsync(context, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                diagnostics.Add($"Enricher '{enricher.Name}' failed: {ex.Message}");
            }
        }
        diagnostics.AddRange(context.Diagnostics);

        return new GraphBuildResult(graph, diagnostics, stopwatch.Elapsed);
    }

    private async Task<GraphFragment[]> ExtractCSharpAsync(List<Project> projects, CancellationToken ct)
    {
        // Ordem estável (projeto, caminho) para que o resultado seja determinístico apesar do paralelismo.
        var documents = projects
            .SelectMany(p => p.Documents.Select(d => (Project: p, Document: d)))
            .Where(x => !IsGenerated(x.Document))
            .OrderBy(x => ProjectNames.Of(x.Project), StringComparer.Ordinal)
            .ThenBy(x => x.Document.FilePath ?? x.Document.Name, StringComparer.Ordinal)
            .ToArray();

        var results = new GraphFragment[documents.Length];
        await Parallel.ForEachAsync(
            Enumerable.Range(0, documents.Length),
            new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, options.MaxDegreeOfParallelism), CancellationToken = ct },
            async (i, token) =>
            {
                var (project, document) = documents[i];
                try
                {
                    results[i] = await CSharpDocumentExtractor.ExtractAsync(document, ProjectNames.Of(project), options, token).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    var failed = new GraphFragment();
                    failed.Diagnostics.Add($"Failed to analyze '{document.FilePath ?? document.Name}': {ex.Message}");
                    results[i] = failed;
                }
            }).ConfigureAwait(false);
        return results;
    }

    private async Task<List<GraphFragment>> ExtractDocumentsAsync(Solution solution, CodeGraph graph, List<string> diagnostics, CancellationToken ct)
    {
        var fragments = new List<GraphFragment>();
        foreach (var file in ProjectFileScanner.Scan(solution, options, documentProviders))
        {
            ct.ThrowIfCancellationRequested();
            var fragment = new GraphFragment();
            var fileNodeId = AddFileHierarchy(fragment, file);
            var fileNode = fragment.Nodes[^1];

            string text;
            try
            {
                text = await File.ReadAllTextAsync(file.FullPath, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                fileNode.Set(NodeProperties.ParseError, ex.Message);
                fragments.Add(fragment);
                continue;
            }
            fileNode.Location = new SourceLocation(file.FullPath, 1, Math.Max(1, CountLines(text)));

            var provider = documentProviders.First(p => p.CanHandle(file.FullPath));
            var context = new DocumentContext(file.FullPath, file.RelativePath, file.ProjectName, fileNodeId, text, options);
            try
            {
                var extraction = await provider.ExtractAsync(context, ct).ConfigureAwait(false);
                fragment.Nodes.AddRange(extraction.Nodes);
                fragment.Edges.AddRange(extraction.Edges);
                foreach (var (k, v) in extraction.FileProperties) fileNode.Set(k, v);
                if (extraction.ParseError != null)
                {
                    fileNode.Set(NodeProperties.ParseError, extraction.ParseError);
                    diagnostics.Add($"{provider.Name}: could not parse '{file.RelativePath}': {extraction.ParseError}");
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                fileNode.Set(NodeProperties.ParseError, ex.Message);
                diagnostics.Add($"Document provider '{provider.Name}' failed on '{file.RelativePath}': {ex.Message}");
            }
            fragments.Add(fragment);
        }
        return fragments;
    }

    /// <summary>Cria nós de pasta (um por segmento) e o nó do arquivo; o nó do arquivo é sempre o último.</summary>
    private static string AddFileHierarchy(GraphFragment fragment, ProjectFile file)
    {
        var segments = NodeIds.Normalize(file.RelativePath).Split('/');
        var parentId = NodeIds.Project(file.ProjectName);
        for (var i = 0; i < segments.Length - 1; i++)
        {
            var folderPath = string.Join('/', segments[..(i + 1)]);
            var folderId = NodeIds.Folder(file.ProjectName, folderPath);
            fragment.Nodes.Add(new GraphNode { Id = folderId, Kind = NodeKinds.Folder, Name = segments[i], ParentId = parentId, Project = file.ProjectName });
            parentId = folderId;
        }

        var fileId = NodeIds.File(file.ProjectName, file.RelativePath);
        fragment.Nodes.Add(new GraphNode { Id = fileId, Kind = NodeKinds.File, Name = segments[^1], ParentId = parentId, Project = file.ProjectName }
            .Set(NodeProperties.FilePath, file.FullPath));
        return fileId;
    }

    private sealed class ConfigUsages
    {
        public List<(string SourceId, string Key)> References { get; } = new();
        public List<ConfigBinding> Bindings { get; } = new();
    }

    private static void Merge(CodeGraph graph, GraphFragment fragment, List<string> diagnostics, ConfigUsages config)
    {
        foreach (var node in fragment.Nodes) graph.AddNode(node);
        foreach (var edge in fragment.Edges) graph.AddEdge(edge);
        config.References.AddRange(fragment.ConfigReferences);
        config.Bindings.AddRange(fragment.ConfigBindings);
        diagnostics.AddRange(fragment.Diagnostics);
    }

    private static bool IsGenerated(Document document)
    {
        var path = document.FilePath;
        if (path is null) return false;
        var segments = path.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return segments.Contains("obj", StringComparer.OrdinalIgnoreCase)
               || path.EndsWith(".g.cs", StringComparison.OrdinalIgnoreCase)
               || path.EndsWith(".designer.cs", StringComparison.OrdinalIgnoreCase);
    }

    private static int CountLines(string text)
    {
        var count = 1;
        foreach (var c in text) if (c == '\n') count++;
        return text.EndsWith('\n') ? count - 1 : count;
    }
}
