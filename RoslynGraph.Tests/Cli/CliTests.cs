using Microsoft.CodeAnalysis;
using RoslynGraph.Building;
using RoslynGraph.Cli;
using RoslynGraph.Hosting;
using RoslynGraph.Tests.Support;

namespace RoslynGraph.Tests.Cli;

public class CliTests
{
    // Regressão D-20: Split('=')[1] truncava caminhos que contêm '='.
    [Fact]
    public void Path_argument_keeps_everything_after_first_equals()
    {
        var a = CliArguments.Parse([@"--path=C:\dev\a=b\App.sln", "--cache", "-c=search Order"]);
        Assert.Equal(@"C:\dev\a=b\App.sln", a.Path);
        Assert.True(a.UseCache);
        Assert.Equal("search Order", a.Command);
    }

    [Fact]
    public void Positional_path_is_accepted()
        => Assert.Equal("App.slnx", CliArguments.Parse(["App.slnx"]).Path);

    [Fact]
    public async Task Shell_reports_errors_instead_of_throwing()
    {
        using var ts = TestSolution.Single("namespace N; public class C { public void M() { } }");
        await using var session = RoslynGraphHost.CreateBuilder().UseSolutionLoader(new InMemorySolutionLoader(ts.Build())).Build();
        var output = new StringWriter();
        var shell = new CommandShell(session, output);

        Assert.False(await shell.ExecuteAsync("search Order")); // ainda não carregado
        Assert.True(await shell.ExecuteAsync("load", Path.Combine(ts.RootDirectory, "x.slnx")));
        Assert.True(await shell.ExecuteAsync("out N.C.M()"));
        Assert.True(await shell.ExecuteAsync("node DoesNotExist"));
        Assert.Contains("notFound", output.ToString());
        Assert.False(await shell.ExecuteAsync("bogus"));
        Assert.Contains("Unknown command", output.ToString());
    }

    // Regressão D-06: EnsureInitialized acessava Projects[0] e quebrava com solução vazia.
    [Fact]
    public async Task Empty_solution_builds_an_empty_graph()
    {
        using var workspace = new AdhocWorkspace();
        await using var session = RoslynGraphHost.CreateBuilder().UseSolutionLoader(new InMemorySolutionLoader(workspace.CurrentSolution)).Build();
        var result = await session.LoadAsync("empty.slnx");

        Assert.Single(result.Graph.Nodes); // só o nó da solução
        Assert.Empty(result.Graph.Edges);
    }
}
