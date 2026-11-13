using System.Diagnostics;
using RoslynGraph.Hosting;
using RoslynGraph.Model;
using RoslynGraph.Plugins.SemanticGraph;

namespace RoslynGraph.Tests.Integration;

/// <summary>
/// Carrega <c>samples/SampleApp</c> com MSBuildWorkspace de verdade (restore incluso). Mais lento: Category=Integration.
/// </summary>
[Trait("Category", "Integration")]
public sealed class SampleSolutionTests : IClassFixture<SampleSolutionFixture>
{
    private readonly SampleSolutionFixture _fixture;
    public SampleSolutionTests(SampleSolutionFixture fixture) => _fixture = fixture;

    private CodeGraph Graph => _fixture.Session.Graph;

    [Fact]
    public void Loads_both_projects_without_diagnostics()
    {
        Assert.NotNull(Graph.GetNode("project:Sample.App"));
        Assert.NotNull(Graph.GetNode("project:Sample.Domain"));
        Assert.Empty(_fixture.Session.Diagnostics);
    }

    [Fact]
    public void Cross_project_calls_are_internal_edges()
    {
        var place = "Sample.App.Application.OrderService.PlaceAsync(System.Collections.Generic.IEnumerable<(string Product, int Quantity, decimal Price)>)";
        Assert.NotNull(Graph.GetNode(place));
        Assert.Contains(Graph.GetOutgoing(place), e => e.Target == "Sample.Domain.Order.AddLine(string, int, decimal)" && !e.IsExternal);
        Assert.Contains(Graph.GetOutgoing(place), e => e.Target == "Sample.Domain.IOrderRepository.SaveAsync(Sample.Domain.Order)");
    }

    [Fact]
    public void Top_level_program_reads_configuration()
    {
        var main = Assert.Single(Graph.Nodes, n => n.ParentId == "Program" && n.Kind == NodeKinds.Method);
        var targets = Graph.GetOutgoing(main.Id).Where(e => e.Kind == EdgeKinds.ReadsConfig).Select(e => e.Target).ToList();
        Assert.Contains("json:Sample.App/appsettings.json#Logging:LogLevel:Default", targets);
        Assert.Contains("json:Sample.App/appsettings.json#Features:Discounts", targets);
    }

    [Fact]
    public void Configuration_reads_in_classes_are_linked()
    {
        Assert.Contains(Graph.GetIncoming("json:Sample.App/appsettings.json#Orders:MaxItems"),
            e => e.Kind == EdgeKinds.ReadsConfig && e.Source.StartsWith("Sample.App.Application.OrderService.OrderService("));
        Assert.Contains(Graph.GetIncoming("json:Sample.App/appsettings.json#ConnectionStrings:Main"),
            e => e.Source.StartsWith("Sample.App.Infrastructure.SqlOrderRepository.SqlOrderRepository("));
    }

    [Fact]
    public void Non_config_json_is_navigable_but_not_linked()
    {
        var flag = Graph.GetNode("json:Sample.App/Config/features.json#flags:1:name")!;
        Assert.Equal("dark-mode", flag.Get(NodeProperties.Value));
        Assert.Equal("folder:Sample.App/Config", Graph.GetNode("file:Sample.App/Config/features.json")!.ParentId);
        Assert.Empty(Graph.GetIncoming(flag.Id));
    }

    [Fact]
    public void Connection_string_is_redacted()
        => Assert.Equal(NodeProperties.Redacted, Graph.GetNode("json:Sample.App/appsettings.json#ConnectionStrings:Main")!.Get(NodeProperties.Value));

    [Fact]
    public void Layer_violation_is_detected()
    {
        var violations = new LayerAnalysis(Graph).FindViolations();
        Assert.Contains(violations, v => v.SourceType == "Sample.App.Application.OrderService" && v.TargetType == "Sample.App.Infrastructure.SqlOrderRepository");
    }

    [Fact]
    public void NuGet_and_project_dependencies_are_in_the_graph()
    {
        Assert.Contains(Graph.GetOutgoing("project:Sample.App"), e => e.Kind == EdgeKinds.DependsOn && e.Target == "package:Microsoft.Extensions.Configuration.Json");
        Assert.Contains(Graph.GetOutgoing("project:Sample.App"), e => e.Kind == EdgeKinds.DependsOn && e.Target == "project:Sample.Domain");
        Assert.Equal("10.0.0", Graph.GetNode("package:Microsoft.Extensions.Configuration.Json")!.Get(NodeProperties.Version));
    }

    [Fact]
    public void Generated_files_under_obj_are_ignored()
        => Assert.DoesNotContain(Graph.Nodes, n => n.Location?.FilePath.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") == true);
}

public sealed class SampleSolutionFixture : IAsyncLifetime
{
    public static string SamplePath => Path.Combine(RepoRoot(), "samples", "SampleApp", "SampleApp.slnx");

    public GraphSession Session { get; } = RoslynGraphHost.CreateBuilder().AddSemanticGraph().Build();

    public async Task InitializeAsync()
    {
        await RestoreAsync(SamplePath);
        await Session.LoadAsync(SamplePath);
    }

    public async Task DisposeAsync() => await Session.DisposeAsync();

    /// <summary>MSBuildWorkspace precisa do project.assets.json: garante o restore antes de carregar.</summary>
    public static async Task RestoreAsync(string path)
    {
        using var process = Process.Start(new ProcessStartInfo("dotnet", $"restore \"{path}\"")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        })!;
        await process.StandardOutput.ReadToEndAsync();
        await process.WaitForExitAsync();
        if (process.ExitCode != 0) throw new InvalidOperationException($"dotnet restore failed for {path}");
    }

    public static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "RoslynGraphCLI.slnx"))) dir = dir.Parent;
        return dir?.FullName ?? throw new DirectoryNotFoundException("Repository root not found.");
    }
}
