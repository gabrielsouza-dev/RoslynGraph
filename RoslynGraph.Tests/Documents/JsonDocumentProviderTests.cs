using RoslynGraph.Documents;
using RoslynGraph.Model;
using RoslynGraph.Tests.Support;

namespace RoslynGraph.Tests.Documents;

public class JsonDocumentProviderTests
{
    private const string AppSettings = """
        {
          // comentários são permitidos em appsettings
          "Logging": { "LogLevel": { "Default": "Information", "Microsoft": "Warning" } },
          "Orders": { "MaxItems": 50, "Enabled": true, "Tags": ["a", "b"] },
          "ConnectionStrings": { "Main": "Server=db;Password=hunter2" },
          "ApiKey": "abc123",
          "Nothing": null,
        }
        """;

    private static async Task<CodeGraph> GraphWith(string fileName, string json, Action<GraphBuildOptionsProxy>? opts = null)
    {
        using var ts = TestSolution.Single("namespace N; public class C { }")
            .File("App", fileName, json);
        return await ts.BuildGraphAsync(b => { if (opts != null) b.Configure(o => opts(new GraphBuildOptionsProxy(o))); });
    }

    [Fact]
    public async Task Creates_hierarchical_nodes_addressed_by_configuration_path()
    {
        var g = await GraphWith("appsettings.json", AppSettings);

        var file = g.GetNode("file:App/appsettings.json")!;
        Assert.Equal(NodeKinds.File, file.Kind);
        Assert.Equal("project:App", file.ParentId);

        var level = g.GetNode("json:App/appsettings.json#Logging:LogLevel")!;
        Assert.Equal(NodeKinds.JsonObject, level.Kind);
        Assert.Equal("json:App/appsettings.json#Logging", level.ParentId);
        Assert.Equal("Logging:LogLevel", level.Get(NodeProperties.ConfigKey));

        var def = g.GetNode("json:App/appsettings.json#Logging:LogLevel:Default")!;
        Assert.Equal(NodeKinds.JsonValue, def.Kind);
        Assert.Equal("string", def.Get(NodeProperties.ValueType));
        Assert.Equal("Information", def.Get(NodeProperties.Value));

        var root = g.GetNode("json:App/appsettings.json#Logging")!;
        Assert.Equal(file.Id, root.ParentId);
    }

    [Fact]
    public async Task Arrays_use_index_segments_and_scalars_keep_type()
    {
        var g = await GraphWith("appsettings.json", AppSettings);

        Assert.Equal(NodeKinds.JsonArray, g.GetNode("json:App/appsettings.json#Orders:Tags")!.Kind);
        Assert.Equal("b", g.GetNode("json:App/appsettings.json#Orders:Tags:1")!.Get(NodeProperties.Value));
        Assert.Equal("number", g.GetNode("json:App/appsettings.json#Orders:MaxItems")!.Get(NodeProperties.ValueType));
        Assert.Equal("true", g.GetNode("json:App/appsettings.json#Orders:Enabled")!.Get(NodeProperties.Value));
        Assert.Equal("null", g.GetNode("json:App/appsettings.json#Nothing")!.Get(NodeProperties.ValueType));
    }

    [Fact]
    public async Task Secrets_are_redacted_by_default()
    {
        var g = await GraphWith("appsettings.json", AppSettings);

        Assert.Equal(NodeProperties.Redacted, g.GetNode("json:App/appsettings.json#ConnectionStrings:Main")!.Get(NodeProperties.Value));
        Assert.Equal(NodeProperties.Redacted, g.GetNode("json:App/appsettings.json#ApiKey")!.Get(NodeProperties.Value));
    }

    [Fact]
    public async Task Redaction_can_be_disabled()
    {
        var g = await GraphWith("appsettings.json", AppSettings, o => o.Options.RedactSecrets = false);
        Assert.Equal("abc123", g.GetNode("json:App/appsettings.json#ApiKey")!.Get(NodeProperties.Value));
    }

    [Fact]
    public async Task Invalid_json_does_not_break_the_build()
    {
        var g = await GraphWith("broken.json", "{ \"a\": ");

        var file = g.GetNode("file:App/broken.json")!;
        Assert.NotNull(file.Get(NodeProperties.ParseError));
        Assert.Empty(g.GetChildren(file.Id));
    }

    [Fact]
    public async Task Max_depth_and_value_length_are_respected()
    {
        var longValue = new string('x', 500);
        var g = await GraphWith("deep.json", $$"""{ "a": { "b": { "c": { "d": 1 } } }, "long": "{{longValue}}" }""",
            o => { o.Options.MaxJsonDepth = 2; o.Options.MaxJsonValueLength = 10; });

        Assert.NotNull(g.GetNode("json:App/deep.json#a:b"));
        Assert.Null(g.GetNode("json:App/deep.json#a:b:c"));
        Assert.Equal(11, g.GetNode("json:App/deep.json#long")!.Get(NodeProperties.Value)!.Length); // 10 + '…'
    }

    [Fact]
    public void Provider_handles_only_json()
    {
        var p = new JsonDocumentNodeProvider();
        Assert.True(p.CanHandle("x/appsettings.Development.json"));
        Assert.False(p.CanHandle("x/readme.md"));
    }
}

/// <summary>Pequeno wrapper só para deixar os lambdas de configuração dos testes legíveis.</summary>
public sealed record GraphBuildOptionsProxy(RoslynGraph.Building.GraphBuildOptions Options);
