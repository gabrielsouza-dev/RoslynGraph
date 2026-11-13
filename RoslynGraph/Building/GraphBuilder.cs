using System.Diagnostics;
using Microsoft.CodeAnalysis;
using RoslynGraph.Documents;
using RoslynGraph.Model;

namespace RoslynGraph.Building;

/// <summary>
/// Pipeline de construção: solução → nós de projeto → C# (paralelo, por documento) → documentos → links → enrichers.
/// Os fragmentos C# ficam em <see cref="BuildState"/>, o que permite atualização incremental.
/// </summary>
public sealed class GraphBuilder(
    GraphBuildOptions options,
    IReadOnlyList<IDocumentNodeProvider> documentProviders,
    IReadOnlyList<IGraphEnricher> enrichers)
{
    /// <summary>Construção completa: extrai todos os documentos C# e monta o grafo.</summary>
    public async Task<GraphBuildResult> BuildAsync(Solution solution, string sourcePath, CancellationToken ct = default)
    {
        var stopwatch = Stopwatch.StartNew();
        var state = new BuildState(solution, Path.GetFullPath(sourcePath));
        state.CaptureProjectFiles();

        var documents = CSharpDocuments(solution).ToList();
        var fragments = await ExtractAsync(documents.Select(d => d.Document).ToList(), ct).ConfigureAwait(false);
        for (var i = 0; i < documents.Count; i++)
            state.SetDocument(documents[i].Document, documents[i].ProjectName, fragments[i]);

        var result = await AssembleAsync(state, ct).ConfigureAwait(false);
        return result with { Duration = stopwatch.Elapsed };
    }

    /// <summary>
    /// Atualização incremental: reanalisa só documentos C# alterados no disco e os que dependiam dos nós deles,
    /// depois remonta o grafo. Retorna <c>null</c> quando a mudança é estrutural (arquivo .cs novo/removido,
    /// .csproj/.sln alterado) e é preciso recarregar a solução.
    /// </summary>
    public async Task<(GraphBuildResult Result, int Changed, int Reanalyzed)?> RefreshAsync(BuildState state, CodeGraph current, CancellationToken ct = default)
    {
        var stopwatch = Stopwatch.StartNew();
        if (state.HasStructuralChanges(options)) return null;

        var changed = state.ChangedDocuments().ToList();

        // Dependentes: documentos com arestas apontando para nós produzidos pelos alterados (pega renomeações).
        var toAnalyze = new HashSet<DocumentId>(changed.Select(c => c.Id));
        foreach (var entry in changed)
            foreach (var node in entry.Fragment.Nodes)
                foreach (var edge in current.GetIncoming(node.Id))
                    foreach (var dependent in state.DocumentsProducing(edge.Source))
                        toAnalyze.Add(dependent);

        var solution = state.Solution;
        foreach (var entry in changed)
        {
            var text = await File.ReadAllTextAsync(entry.FilePath, ct).ConfigureAwait(false);
            solution = solution.WithDocumentText(entry.Id, Microsoft.CodeAnalysis.Text.SourceText.From(text));
        }
        state.Solution = solution;

        var documents = toAnalyze.Select(solution.GetDocument).OfType<Document>()
            .OrderBy(d => d.FilePath, StringComparer.Ordinal).ToList();
        var fragments = await ExtractAsync(documents, ct).ConfigureAwait(false);
        for (var i = 0; i < documents.Count; i++)
            state.SetDocument(documents[i], ProjectNames.Of(documents[i].Project), fragments[i]);

        var result = await AssembleAsync(state, ct).ConfigureAwait(false);
        return (result with { Duration = stopwatch.Elapsed }, changed.Count, documents.Count);
    }

    /// <summary>Monta o grafo: fragmentos C# guardados + documentos não-C# (sempre relidos) + links + enrichers.</summary>
    private async Task<GraphBuildResult> AssembleAsync(BuildState state, CancellationToken ct)
    {
        var solution = state.Solution;
        var graph = new CodeGraph();
        var diagnostics = new List<string>();

        graph.AddNode(new GraphNode
        {
            Id = NodeIds.Solution,
            Kind = NodeKinds.Solution,
            Name = Path.GetFileNameWithoutExtension(state.SourcePath),
        }.Set(NodeProperties.FilePath, state.SourcePath));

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

        // Nós são clonados: linker/enrichers mutam propriedades e não podem vazar estado entre montagens.
        var config = new ConfigUsages();
        foreach (var fragment in state.OrderedFragments())
            Merge(graph, fragment, diagnostics, config, clone: true);

        if (options.IncludeDocuments)
        {
            foreach (var fragment in await ExtractDocumentsAsync(solution, graph, diagnostics, ct).ConfigureAwait(false))
                Merge(graph, fragment, diagnostics, config, clone: false);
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

        return new GraphBuildResult(graph, diagnostics, TimeSpan.Zero) { State = state };
    }

    internal static IEnumerable<(Document Document, string ProjectName)> CSharpDocuments(Solution solution)
        => solution.Projects
            .Where(p => p.Language == LanguageNames.CSharp)
            .SelectMany(p => p.Documents.Select(d => (Document: d, ProjectName: ProjectNames.Of(p))))
            .Where(x => !IsGenerated(x.Document));

    private async Task<GraphFragment[]> ExtractAsync(IReadOnlyList<Document> documents, CancellationToken ct)
    {
        var results = new GraphFragment[documents.Count];
        await Parallel.ForEachAsync(
            Enumerable.Range(0, documents.Count),
            new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, options.MaxDegreeOfParallelism), CancellationToken = ct },
            async (i, token) =>
            {
                var document = documents[i];
                try
                {
                    results[i] = await CSharpDocumentExtractor.ExtractAsync(document, ProjectNames.Of(document.Project), options, token).ConfigureAwait(false);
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

    private static void Merge(CodeGraph graph, GraphFragment fragment, List<string> diagnostics, ConfigUsages config, bool clone)
    {
        foreach (var node in fragment.Nodes) graph.AddNode(clone ? node.Clone() : node);
        foreach (var edge in fragment.Edges) graph.AddEdge(edge);
        config.References.AddRange(fragment.ConfigReferences);
        config.Bindings.AddRange(fragment.ConfigBindings);
        diagnostics.AddRange(fragment.Diagnostics);
    }

    internal static bool IsGenerated(Document document)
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
