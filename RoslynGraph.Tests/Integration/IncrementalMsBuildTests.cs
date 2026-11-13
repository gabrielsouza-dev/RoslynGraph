using RoslynGraph.Hosting;
using RoslynGraph.Model;

namespace RoslynGraph.Tests.Integration;

/// <summary>L-03 com MSBuildWorkspace real: edita uma cópia de samples/SampleApp e atualiza incrementalmente.</summary>
[Trait("Category", "Integration")]
public sealed class IncrementalMsBuildTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("rg-incr").FullName;

    [Fact]
    public async Task Editing_a_method_updates_the_graph_incrementally()
    {
        var source = Path.GetDirectoryName(SampleSolutionFixture.SamplePath)!;
        CopyDirectory(source, _dir);
        var slnx = Path.Combine(_dir, "SampleApp.slnx");
        await SampleSolutionFixture.RestoreAsync(slnx);

        await using var session = RoslynGraphHost.CreateBuilder().Build();
        await session.LoadAsync(slnx);
        Assert.Null(session.Graph.GetNode("Sample.Domain.Order.Clear()"));

        var orderFile = Path.Combine(_dir, "Sample.Domain", "Order.cs");
        var code = await File.ReadAllTextAsync(orderFile);
        await File.WriteAllTextAsync(orderFile, code.Replace("    public void AddLine(", "    public void Clear() => _lines.Clear();\n\n    public void AddLine("));
        File.SetLastWriteTimeUtc(orderFile, DateTime.UtcNow.AddSeconds(5));

        var r = await session.RefreshAsync();

        Assert.False(r.FullRebuild);
        Assert.Equal(1, r.ChangedDocuments);
        Assert.NotNull(session.Graph.GetNode("Sample.Domain.Order.Clear()"));
        // Dependentes de Order.cs (outro projeto) foram reanalisados e continuam ligados.
        Assert.True(r.ReanalyzedDocuments > 1);
        Assert.Contains(session.Graph.GetIncoming("Sample.Domain.Order.AddLine(string, int, decimal)"), e => e.Kind == EdgeKinds.Invokes);
    }

    private static void CopyDirectory(string from, string to)
    {
        foreach (var dir in Directory.GetDirectories(from, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(from, dir);
            if (rel.Split(Path.DirectorySeparatorChar).Any(s => s is "bin" or "obj" or ".roslyngraph")) continue;
            Directory.CreateDirectory(Path.Combine(to, rel));
        }
        foreach (var file in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(from, file);
            if (rel.Split(Path.DirectorySeparatorChar).Any(s => s is "bin" or "obj" or ".roslyngraph")) continue;
            File.Copy(file, Path.Combine(to, rel));
        }
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { /* best effort */ }
    }
}
