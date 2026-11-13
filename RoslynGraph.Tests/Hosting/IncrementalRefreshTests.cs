using RoslynGraph.Building;
using RoslynGraph.Hosting;
using RoslynGraph.Model;
using RoslynGraph.Tests.Support;

namespace RoslynGraph.Tests.Hosting;

/// <summary>L-03: análise incremental — só documentos alterados (e seus dependentes) são reanalisados.</summary>
public class IncrementalRefreshTests
{
    private const string A = "namespace N; public class A { public void Run() { } }";
    private const string B = "namespace N; public class B { public void Call(A a) { a.Run(); } }";
    private const string C = "namespace N; public class C { public void Alone() { } }";

    private static async Task<(TestSolution Ts, GraphSession Session)> Load(Action<TestSolution>? extra = null)
    {
        var ts = new TestSolution().Project("App", ("A.cs", A), ("B.cs", B), ("C.cs", C));
        extra?.Invoke(ts);
        var session = RoslynGraphHost.CreateBuilder().UseSolutionLoader(new InMemorySolutionLoader(ts.Build())).Build();
        await session.LoadAsync(Path.Combine(ts.RootDirectory, "x.slnx"));
        return (ts, session);
    }

    private static void Touch(TestSolution ts, string relativePath, string content)
    {
        var path = Path.Combine(ts.RootDirectory, "App", relativePath);
        File.WriteAllText(path, content);
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(5)); // garante carimbo diferente
    }

    [Fact]
    public async Task Refresh_before_load_fails()
    {
        await using var session = RoslynGraphHost.CreateBuilder().Build();
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.RefreshAsync());
    }

    [Fact]
    public async Task Refresh_without_changes_reanalyzes_nothing()
    {
        var (ts, session) = await Load();
        using var _ = ts;
        await using var __ = session;

        var before = session.Graph.Nodes.Select(n => n.Id).ToList();
        var r = await session.RefreshAsync();

        Assert.False(r.FullRebuild);
        Assert.Equal(0, r.ReanalyzedDocuments);
        Assert.Equal(before, session.Graph.Nodes.Select(n => n.Id));
    }

    [Fact]
    public async Task Changed_document_is_reanalyzed_alone()
    {
        var (ts, session) = await Load();
        using var _ = ts;
        await using var __ = session;

        Touch(ts, "C.cs", "namespace N; public class C { public void Alone() { new A().Run(); } }");
        var r = await session.RefreshAsync();

        Assert.False(r.FullRebuild);
        Assert.Equal(1, r.ChangedDocuments);
        Assert.Equal(1, r.ReanalyzedDocuments);
        Assert.Contains(session.Graph.GetOutgoing("N.C.Alone()"), e => e.Kind == EdgeKinds.Invokes && e.Target == "N.A.Run()");
    }

    [Fact]
    public async Task Renaming_a_called_method_reanalyzes_dependents()
    {
        var (ts, session) = await Load();
        using var _ = ts;
        await using var __ = session;

        Touch(ts, "A.cs", "namespace N; public class A { public void Execute() { } }");
        var r = await session.RefreshAsync();

        Assert.Equal(1, r.ChangedDocuments);
        Assert.Equal(2, r.ReanalyzedDocuments); // A.cs + B.cs (chamava A.Run)
        Assert.Null(session.Graph.GetNode("N.A.Run()"));
        Assert.NotNull(session.Graph.GetNode("N.A.Execute()"));
        // B ainda chama "Run", que não existe mais: a aresta antiga para N.A.Run() não pode sobreviver como interna.
        Assert.DoesNotContain(session.Graph.GetOutgoing("N.B.Call(N.A)"), e => e.Target == "N.A.Run()" && e.Kind == EdgeKinds.Invokes && !e.IsExternal);
    }

    [Fact]
    public async Task New_csharp_file_triggers_full_rebuild()
    {
        var (ts, session) = await Load();
        using var _ = ts;
        await using var __ = session;

        Touch(ts, "D.cs", "namespace N; public class D { }");
        var r = await session.RefreshAsync();

        Assert.True(r.FullRebuild);
    }

    [Fact]
    public async Task Json_changes_are_picked_up_without_reanalyzing_csharp()
    {
        var (ts, session) = await Load(t => t.File("App", "appsettings.json", """{ "Other": 1 }"""));
        using var _ = ts;
        await using var __ = session;
        Assert.NotNull(session.Graph.GetNode("json:App/appsettings.json#Other"));

        Touch(ts, "appsettings.json", """{ "Feature": { "On": true } }""");
        var r = await session.RefreshAsync();

        Assert.Equal(0, r.ReanalyzedDocuments);
        Assert.NotNull(session.Graph.GetNode("json:App/appsettings.json#Feature:On"));
        Assert.Null(session.Graph.GetNode("json:App/appsettings.json#Other"));
    }

    [Fact]
    public async Task Unresolved_config_keys_are_recomputed_on_refresh()
    {
        var ts = new TestSolution().Project("App",
            ("Shim.cs", ConfigShim.Code),
            ("R.cs", "namespace N { public class R { public string? M(Microsoft.Extensions.Configuration.IConfiguration c) => c[\"Feature:On\"]; } }"))
            .File("App", "appsettings.json", """{ "Other": 1 }""");
        using var _ = ts;
        await using var session = RoslynGraphHost.CreateBuilder().UseSolutionLoader(new InMemorySolutionLoader(ts.Build())).Build();
        await session.LoadAsync(Path.Combine(ts.RootDirectory, "x.slnx"));
        Assert.Equal("Feature:On", session.Graph.GetNode("N.R.M(Microsoft.Extensions.Configuration.IConfiguration)")!.Get(NodeProperties.UnresolvedConfigKeys));

        Touch(ts, "appsettings.json", """{ "Feature": { "On": true } }""");
        await session.RefreshAsync();

        var m = session.Graph.GetNode("N.R.M(Microsoft.Extensions.Configuration.IConfiguration)")!;
        Assert.Null(m.Get(NodeProperties.UnresolvedConfigKeys));
        Assert.Contains(session.Graph.GetOutgoing(m.Id), e => e.Kind == EdgeKinds.ReadsConfig);
    }
}
