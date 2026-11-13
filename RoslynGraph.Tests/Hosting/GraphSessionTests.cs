using Microsoft.CodeAnalysis;
using RoslynGraph.Building;
using RoslynGraph.Hosting;
using RoslynGraph.Model;
using RoslynGraph.Persistence;
using RoslynGraph.Tests.Support;

namespace RoslynGraph.Tests.Hosting;

public class GraphSessionTests
{
    private const string Code = "namespace N;\npublic class C\n{\n    public int M()\n    {\n        return 1;\n    }\n}\n";

    // Regressão D-02: GraphWorkspace.Initialize nunca era chamado → NullReferenceException na busca.
    [Fact]
    public async Task Query_before_load_fails_with_clear_message()
    {
        await using var session = RoslynGraphHost.CreateBuilder().Build();
        var ex = Assert.Throws<InvalidOperationException>(() => session.Query);
        Assert.Contains("load", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    // Regressão D-08: inicialização não era thread-safe (duas chamadas concorrentes carregavam duas vezes).
    [Fact]
    public async Task Concurrent_loads_of_same_path_load_once()
    {
        using var ts = TestSolution.Single(Code);
        var loader = new CountingLoader(ts.Build());
        await using var session = RoslynGraphHost.CreateBuilder().UseSolutionLoader(loader).Build();

        var path = Path.Combine(ts.RootDirectory, "x.slnx");
        await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => session.LoadAsync(path, GraphLoadMode.ReuseLoaded)));

        Assert.Equal(1, loader.Calls);
        Assert.True(session.IsLoaded);
    }

    [Fact]
    public async Task GetSource_returns_declaration_lines()
    {
        using var ts = TestSolution.Single(Code);
        await using var session = RoslynGraphHost.CreateBuilder().UseSolutionLoader(new InMemorySolutionLoader(ts.Build())).Build();
        await session.LoadAsync(Path.Combine(ts.RootDirectory, "x.slnx"));

        var src = (await session.GetSourceAsync("N.C.M()"))!;
        Assert.StartsWith("    public int M()", src.Text);
        Assert.Contains("return 1;", src.Text);
        Assert.Equal(4, src.StartLine);
    }

    [Fact]
    public async Task Enrichers_run_after_build()
    {
        using var ts = TestSolution.Single(Code);
        await using var session = RoslynGraphHost.CreateBuilder()
            .UseSolutionLoader(new InMemorySolutionLoader(ts.Build()))
            .AddEnricher(new TagEnricher())
            .Build();
        var result = await session.LoadAsync(Path.Combine(ts.RootDirectory, "x.slnx"));

        Assert.Equal("yes", result.Graph.GetNode("N.C")!.Get("tagged"));
    }

    [Fact]
    public async Task Failing_enricher_is_reported_not_thrown()
    {
        using var ts = TestSolution.Single(Code);
        await using var session = RoslynGraphHost.CreateBuilder()
            .UseSolutionLoader(new InMemorySolutionLoader(ts.Build()))
            .AddEnricher(new BrokenEnricher())
            .Build();
        var result = await session.LoadAsync(Path.Combine(ts.RootDirectory, "x.slnx"));

        Assert.Contains(result.Diagnostics, d => d.Contains("broken"));
        Assert.NotNull(result.Graph.GetNode("N.C"));
    }

    [Fact]
    public async Task Save_then_load_from_cache_skips_the_loader()
    {
        using var ts = TestSolution.Single(Code);
        var loader = new CountingLoader(ts.Build());
        var path = Path.Combine(ts.RootDirectory, "x.slnx");

        await using (var s1 = RoslynGraphHost.CreateBuilder().UseSolutionLoader(loader).Build())
        {
            await s1.LoadAsync(path);
            var saved = await s1.SaveAsync();
            Assert.Equal(GraphJsonStore.GetDefaultPath(path), saved);
        }

        await using var s2 = RoslynGraphHost.CreateBuilder().UseSolutionLoader(loader).Build();
        var result = await s2.LoadAsync(path, GraphLoadMode.PreferCache);

        Assert.Equal(1, loader.Calls);
        Assert.True(result.FromCache);
        Assert.NotNull(s2.Query.Resolve("N.C").Node);
    }

    private sealed class CountingLoader(Solution solution) : ISolutionLoader
    {
        private int _calls;
        public int Calls => _calls;
        public async Task<LoadedSolution> LoadAsync(string path, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _calls);
            await Task.Delay(50, cancellationToken);
            return new LoadedSolution(solution, []);
        }
    }

    private sealed class TagEnricher : IGraphEnricher
    {
        public string Name => "tag";
        public Task EnrichAsync(GraphEnrichmentContext context, CancellationToken cancellationToken)
        {
            foreach (var n in context.Graph.Nodes.Where(n => n.Kind == NodeKinds.Class)) n.Set("tagged", "yes");
            return Task.CompletedTask;
        }
    }

    private sealed class BrokenEnricher : IGraphEnricher
    {
        public string Name => "broken";
        public Task EnrichAsync(GraphEnrichmentContext context, CancellationToken cancellationToken)
            => throw new InvalidOperationException("boom");
    }
}
