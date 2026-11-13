using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using RoslynGraph.Building;
using RoslynGraph.Hosting;
using RoslynGraph.Model;

namespace RoslynGraph.Tests.Support;

/// <summary>
/// Monta soluções Roslyn em memória (AdhocWorkspace) para testes rápidos, sem MSBuild.
/// Opcionalmente grava arquivos não-C# em um diretório temporário (para os provedores de documento).
/// </summary>
public sealed class TestSolution : IDisposable
{
    private static readonly MetadataReference[] References = LoadFrameworkReferences();

    private readonly AdhocWorkspace _workspace = new();
    private readonly List<(string Name, string? Directory, List<(string Path, string Code)> Docs, List<string> Refs)> _projects = new();

    public string RootDirectory { get; } = Path.Combine(Path.GetTempPath(), "rg-tests", Guid.NewGuid().ToString("N"));

    private OutputKind _outputKind = OutputKind.DynamicallyLinkedLibrary;

    /// <summary>Compila os projetos como executável (necessário para top-level statements).</summary>
    public TestSolution Executable()
    {
        _outputKind = OutputKind.ConsoleApplication;
        return this;
    }

    public TestSolution()
    {
        Directory.CreateDirectory(RootDirectory);
    }

    public static TestSolution Single(string code, string projectName = "App")
        => new TestSolution().Project(projectName, ("Code.cs", code));

    /// <summary>Adiciona um projeto com documentos C# (path relativo, código).</summary>
    public TestSolution Project(string name, params (string Path, string Code)[] documents)
        => ProjectWithRefs(name, Array.Empty<string>(), documents);

    public TestSolution ProjectWithRefs(string name, string[] projectReferences, params (string Path, string Code)[] documents)
        => ProjectAt(name, name, projectReferences, documents);

    /// <summary>Projeto com diretório explícito (relativo à raiz), útil para projetos aninhados.</summary>
    public TestSolution ProjectAt(string name, string relativeDirectory, string[] projectReferences, params (string Path, string Code)[] documents)
    {
        _projects.Add((name, Path.Combine(RootDirectory, relativeDirectory), documents.ToList(), projectReferences.ToList()));
        return this;
    }

    /// <summary>Grava um arquivo qualquer no disco, relativo ao diretório do projeto.</summary>
    public TestSolution File(string projectName, string relativePath, string content)
    {
        var dir = _projects.FirstOrDefault(p => p.Name == projectName).Directory ?? Path.Combine(RootDirectory, projectName);
        var full = Path.Combine(dir, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        System.IO.File.WriteAllText(full, content);
        return this;
    }

    public Solution Build()
    {
        var solution = _workspace.CurrentSolution;
        var ids = new Dictionary<string, ProjectId>();

        foreach (var p in _projects)
        {
            var id = ProjectId.CreateNewId(p.Name);
            ids[p.Name] = id;
            Directory.CreateDirectory(p.Directory!);
            var info = ProjectInfo.Create(id, VersionStamp.Default, p.Name, p.Name, LanguageNames.CSharp,
                    filePath: Path.Combine(p.Directory!, p.Name + ".csproj"))
                .WithCompilationOptions(new CSharpCompilationOptions(_outputKind))
                .WithParseOptions(new CSharpParseOptions(LanguageVersion.Latest))
                .WithMetadataReferences(References);
            solution = solution.AddProject(info);

            foreach (var (path, code) in p.Docs)
            {
                var full = Path.Combine(p.Directory!, path);
                Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                System.IO.File.WriteAllText(full, code);
                solution = solution.AddDocument(DocumentId.CreateNewId(id), Path.GetFileName(path),
                    SourceText.From(code), folders: null, filePath: full);
            }
        }

        foreach (var p in _projects)
            foreach (var r in p.Refs)
                solution = solution.AddProjectReference(ids[p.Name], new ProjectReference(ids[r]));

        return solution;
    }

    /// <summary>Atalho: monta a solução e constrói o grafo com as opções padrão.</summary>
    public async Task<CodeGraph> BuildGraphAsync(Action<RoslynGraphBuilder>? configure = null)
    {
        var builder = RoslynGraphHost.CreateBuilder()
            .UseSolutionLoader(new InMemorySolutionLoader(Build()));
        configure?.Invoke(builder);
        await using var session = builder.Build();
        var result = await session.LoadAsync(Path.Combine(RootDirectory, "Test.slnx"));
        return result.Graph;
    }

    public void Dispose()
    {
        _workspace.Dispose();
        try { Directory.Delete(RootDirectory, recursive: true); } catch { /* best effort */ }
    }

    private static MetadataReference[] LoadFrameworkReferences()
    {
        var tpa = (string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!;
        return tpa.Split(Path.PathSeparator)
            .Where(p => Path.GetFileName(p) is var f && (f.StartsWith("System.") || f is "mscorlib.dll" or "netstandard.dll"))
            .Select(p => (MetadataReference)MetadataReference.CreateFromFile(p))
            .ToArray();
    }
}
