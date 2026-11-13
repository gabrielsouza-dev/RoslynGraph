using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.MSBuild;

namespace RoslynGraph.Building;

/// <summary>Abstrai a origem da <see cref="Solution"/> (MSBuild, em memória, outro workspace...).</summary>
public interface ISolutionLoader
{
    Task<LoadedSolution> LoadAsync(string path, CancellationToken cancellationToken = default);
}

/// <summary>Solução carregada + diagnósticos. <see cref="Owner"/> (o workspace) é descartado junto com a sessão.</summary>
public sealed record LoadedSolution(Solution Solution, IReadOnlyList<string> Diagnostics, IDisposable? Owner = null);

/// <summary>
/// Carrega <c>.sln</c>, <c>.slnx</c> ou <c>.csproj</c> com <see cref="MSBuildWorkspace"/>.
/// O workspace fica vivo enquanto a solução é usada (antes era descartado logo após abrir).
/// </summary>
public sealed class MsBuildSolutionLoader : ISolutionLoader
{
    public async Task<LoadedSolution> LoadAsync(string path, CancellationToken cancellationToken = default)
    {
        var fullPath = Path.GetFullPath(path);
        if (!File.Exists(fullPath))
            throw new FileNotFoundException($"Solution or project not found: {fullPath}", fullPath);

        var diagnostics = new List<string>();
        var workspace = MSBuildWorkspace.Create();
        using var _ = workspace.RegisterWorkspaceFailedHandler(e =>
        {
            lock (diagnostics) diagnostics.Add($"{e.Diagnostic.Kind}: {e.Diagnostic.Message}");
        });

        try
        {
            var extension = Path.GetExtension(fullPath).ToLowerInvariant();
            var solution = extension switch
            {
                ".sln" or ".slnx" or ".slnf" => await workspace.OpenSolutionAsync(fullPath, cancellationToken: cancellationToken),
                ".csproj" => (await workspace.OpenProjectAsync(fullPath, cancellationToken: cancellationToken)).Solution,
                _ => throw new ArgumentException($"Unsupported file type '{extension}'. Use .sln, .slnx, .slnf or .csproj.", nameof(path)),
            };
            return new LoadedSolution(solution, diagnostics, workspace);
        }
        catch
        {
            workspace.Dispose();
            throw;
        }
    }
}

/// <summary>Usa uma <see cref="Solution"/> já pronta (testes, extensões de IDE, workspaces customizados).</summary>
public sealed class InMemorySolutionLoader(Solution solution) : ISolutionLoader
{
    public Task<LoadedSolution> LoadAsync(string path, CancellationToken cancellationToken = default)
        => Task.FromResult(new LoadedSolution(solution, []));
}
