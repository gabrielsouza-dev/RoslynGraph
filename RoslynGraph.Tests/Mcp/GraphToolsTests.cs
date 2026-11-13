using System.Reflection;
using System.Text.Json;
using ModelContextProtocol.Server;
using RoslynGraph.Building;
using RoslynGraph.Hosting;
using RoslynGraph.Mcp.Tools;
using RoslynGraph.Plugins.SemanticGraph;
using RoslynGraph.Tests.Support;

namespace RoslynGraph.Tests.Mcp;

public class GraphToolsTests : IAsyncLifetime
{
    private const string Code = """
        namespace Shop.Application
        {
            public class OrderService
            {
                public void Place() { Validate(); }
                private void Validate() { }
            }
        }
        namespace Shop.Infrastructure { public class OrderRepository { } }
        namespace Shop.Application { public class Uses { public void M() { new Shop.Infrastructure.OrderRepository(); } } }
        """;

    private TestSolution _ts = null!;
    private GraphSession _session = null!;
    private GraphTools _tools = null!;
    private string _path = null!;

    public async Task InitializeAsync()
    {
        _ts = TestSolution.Single(Code).File("App", "appsettings.json", """{ "Orders": { "Max": 5 } }""");
        _session = RoslynGraphHost.CreateBuilder()
            .UseSolutionLoader(new InMemorySolutionLoader(_ts.Build()))
            .AddSemanticGraph()
            .Build();
        _tools = new GraphTools(_session);
        _path = Path.Combine(_ts.RootDirectory, "Shop.slnx");
        await Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        await _session.DisposeAsync();
        _ts.Dispose();
    }

    private static JsonElement Parse(string json) => JsonDocument.Parse(json).RootElement;

    [Fact]
    public void Tools_before_load_return_error_with_hint()
    {
        var r = Parse(_tools.SearchNodes("Order"));
        Assert.Contains("load_solution", r.GetProperty("error").GetString());
    }

    [Fact]
    public async Task Load_returns_summary()
    {
        var r = Parse(await _tools.LoadSolution(_path));
        Assert.True(r.GetProperty("nodes").GetInt32() > 0);
        Assert.True(r.GetProperty("nodesByKind").GetProperty("class").GetInt32() >= 3);
    }

    [Fact]
    public async Task Search_returns_compact_paged_items()
    {
        await _tools.LoadSolution(_path);
        var r = Parse(_tools.SearchNodes("Order", kinds: "class", limit: 1));

        Assert.Equal(1, r.GetProperty("items").GetArrayLength());
        Assert.True(r.GetProperty("hasMore").GetBoolean());
        var item = r.GetProperty("items")[0];
        Assert.Equal("class", item.GetProperty("kind").GetString());
        Assert.False(item.TryGetProperty("body", out _)); // nada de corpo em listagens
    }

    [Fact]
    public async Task Get_node_by_simple_name_and_with_source()
    {
        await _tools.LoadSolution(_path);
        var r = Parse(await _tools.GetNode("OrderService", includeSource: true));

        Assert.Equal("Shop.Application.OrderService", r.GetProperty("node").GetProperty("id").GetString());
        Assert.Contains("Validate()", r.GetProperty("source").GetString());
        Assert.True(r.GetProperty("childCount").GetInt32() >= 2);
    }

    [Fact]
    public async Task Get_node_unknown_returns_error_and_suggestions()
    {
        await _tools.LoadSolution(_path);
        var r = Parse(await _tools.GetNode("Valid"));
        Assert.True(r.TryGetProperty("error", out _));
        Assert.Contains(r.GetProperty("suggestions").EnumerateArray(), s => s.GetProperty("id").GetString()!.Contains("Validate"));
    }

    [Fact]
    public async Task Neighbors_and_children_navigation()
    {
        await _tools.LoadSolution(_path);

        var n = Parse(_tools.GetNeighbors("Shop.Application.OrderService.Place()", direction: "out"));
        Assert.Contains(n.GetProperty("edges").EnumerateArray(), e => e.GetProperty("target").GetString() == "Shop.Application.OrderService.Validate()");

        var root = Parse(_tools.ListChildren());
        Assert.Contains(root.GetProperty("items").EnumerateArray(), i => i.GetProperty("id").GetString() == "project:App");

        var json = Parse(_tools.ListChildren("file:App/appsettings.json"));
        Assert.Equal("Orders", json.GetProperty("items")[0].GetProperty("name").GetString());
    }

    [Fact]
    public async Task Invalid_direction_is_reported()
    {
        await _tools.LoadSolution(_path);
        var r = Parse(_tools.GetNeighbors("Shop.Application.OrderService", direction: "sideways"));
        Assert.Contains("direction", r.GetProperty("error").GetString());
    }

    [Fact]
    public async Task Find_config_usages_lists_json_nodes()
    {
        await _tools.LoadSolution(_path);
        var r = Parse(_tools.FindConfigUsages("orders:max"));
        Assert.Equal("json:App/appsettings.json#Orders:Max", r.GetProperty("keys")[0].GetProperty("id").GetString());
    }

    [Fact]
    public async Task Refresh_graph_is_incremental_after_editing_a_file()
    {
        await _tools.LoadSolution(_path);
        var file = Path.Combine(_ts.RootDirectory, "App", "Code.cs");
        File.WriteAllText(file, Code.Replace("private void Validate() { }", "private void Validate() { Check(); } private void Check() { }"));
        File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddSeconds(5));

        var r = Parse(await _tools.RefreshGraph());
        Assert.Equal("incremental", r.GetProperty("mode").GetString());
        Assert.Equal(1, r.GetProperty("changedDocuments").GetInt32());
        Assert.Contains("Check", _tools.SearchNodes("Check"));
    }

    [Fact]
    public async Task Semantic_tools_report_violations()
    {
        await _tools.LoadSolution(_path);
        var semantic = new SemanticTools(_session);
        var r = Parse(semantic.FindLayerViolations());

        Assert.Contains(r.GetProperty("items").EnumerateArray(),
            v => v.GetProperty("sourceType").GetString() == "Shop.Application.Uses");
    }

    [Fact]
    public void All_tools_have_snake_case_names_and_descriptions()
    {
        var methods = typeof(GraphTools).Assembly.GetTypes()
            .Where(t => t.GetCustomAttribute<McpServerToolTypeAttribute>() != null)
            .SelectMany(t => t.GetMethods())
            .Where(m => m.GetCustomAttribute<McpServerToolAttribute>() != null)
            .ToList();

        Assert.True(methods.Count >= 10);
        foreach (var m in methods)
        {
            var name = m.GetCustomAttribute<McpServerToolAttribute>()!.Name!;
            Assert.Matches("^[a-z]+(_[a-z]+)*$", name);
            Assert.NotNull(m.GetCustomAttribute<System.ComponentModel.DescriptionAttribute>());
        }
    }
}
