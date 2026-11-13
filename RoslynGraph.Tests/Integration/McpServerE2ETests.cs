using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace RoslynGraph.Tests.Integration;

/// <summary>
/// Sobe o servidor MCP real (processo filho, stdio) e conversa com ele pelo cliente oficial do SDK.
/// Garante que nada além do protocolo é escrito em stdout e que as ferramentas respondem.
/// </summary>
[Trait("Category", "Integration")]
public sealed class McpServerE2ETests
{
    private static string ServerDll => Path.Combine(AppContext.BaseDirectory, "roslyngraph-mcp.dll");

    private static async Task<McpClient> StartAsync(params string[] args)
    {
        await SampleSolutionFixture.RestoreAsync(SampleSolutionFixture.SamplePath);
        var transport = new StdioClientTransport(new StdioClientTransportOptions
        {
            Name = "roslyngraph-test",
            Command = "dotnet",
            Arguments = [ServerDll, .. args],
        });
        return await McpClient.CreateAsync(transport);
    }

    private static async Task<JsonElement> CallAsync(McpClient client, string tool, Dictionary<string, object?>? args = null)
    {
        var result = await client.CallToolAsync(tool, args ?? new());
        Assert.NotEqual(true, result.IsError);
        var text = Assert.IsType<TextContentBlock>(result.Content.Single()).Text;
        return JsonDocument.Parse(text).RootElement;
    }

    [Fact]
    public async Task Lists_tools_and_answers_navigation_queries()
    {
        await using var client = await StartAsync();

        var tools = (await client.ListToolsAsync()).Select(t => t.Name).ToList();
        Assert.Contains("load_solution", tools);
        Assert.Contains("find_layer_violations", tools);
        Assert.Contains("RoslynGraph", client.ServerInstructions ?? "");

        var load = await CallAsync(client, "load_solution", new() { ["path"] = SampleSolutionFixture.SamplePath });
        Assert.True(load.GetProperty("nodes").GetInt32() > 20);

        var search = await CallAsync(client, "search_nodes", new() { ["query"] = "OrderService", ["kinds"] = "class" });
        Assert.Equal("Sample.App.Application.OrderService", search.GetProperty("items")[0].GetProperty("id").GetString());

        var callers = await CallAsync(client, "get_neighbors", new() { ["id"] = "Sample.Domain.Order.AddLine(string, int, decimal)", ["direction"] = "in" });
        Assert.Contains(callers.GetProperty("edges").EnumerateArray(), e => e.GetProperty("source").GetString()!.Contains("OrderService.PlaceAsync"));

        var config = await CallAsync(client, "find_config_usages", new() { ["key"] = "Orders:MaxItems" });
        Assert.NotEmpty(config.GetProperty("keys")[0].GetProperty("readBy").EnumerateArray());

        var source = await CallAsync(client, "get_source", new() { ["id"] = "json:Sample.App/appsettings.json#Orders" });
        Assert.Contains("MaxItems", source.GetProperty("text").GetString());
    }

    [Fact]
    public async Task Preloads_solution_passed_on_command_line()
    {
        await using var client = await StartAsync($"--path={SampleSolutionFixture.SamplePath}");

        JsonElement overview = default;
        for (var i = 0; i < 120; i++)
        {
            overview = await CallAsync(client, "get_overview");
            if (!overview.TryGetProperty("error", out _)) break;
            await Task.Delay(500);
        }
        Assert.Equal(["Sample.App", "Sample.Domain"], overview.GetProperty("projects").EnumerateArray().Select(p => p.GetString()));
    }
}
