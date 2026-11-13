using RoslynGraph.Model;
using RoslynGraph.Tests.Support;

namespace RoslynGraph.Tests.Documents;

public class ConfigurationLinkTests
{
    // Shim mínimo das interfaces de Microsoft.Extensions.Configuration: o linker reconhece pelo nome completo,
    // então os testes não precisam do pacote NuGet.
    private const string ConfigShim = """
        namespace Microsoft.Extensions.Configuration
        {
            public interface IConfiguration
            {
                string? this[string key] { get; }
                IConfigurationSection GetSection(string key);
            }
            public interface IConfigurationSection : IConfiguration { }
            public static class ConfigurationExtensions
            {
                public static string? GetConnectionString(this IConfiguration c, string name) => null;
                public static T? GetValue<T>(this IConfiguration c, string key) => default;
            }
        }
        """;

    private const string Consumer = """
        using Microsoft.Extensions.Configuration;
        namespace App;
        public class Startup
        {
            private const string MaxKey = "Orders:MaxItems";
            private readonly IConfiguration _cfg;
            public Startup(IConfiguration cfg) { _cfg = cfg; }
            public string? Level() => _cfg["Logging:LogLevel:Default"];
            public string? Section() => _cfg.GetSection("Orders")["Enabled"];
            public string? Conn() => _cfg.GetConnectionString("Main");
            public int Max() => _cfg.GetValue<int>(MaxKey);
            public string? CaseInsensitive() => _cfg["logging:loglevel:default"];
            public string? Missing() => _cfg["Does:Not:Exist"];
            public string? ViaLocal() { var orders = _cfg.GetSection("Orders"); return orders["Enabled"]; }
        }
        """;

    private const string Settings = """
        {
          "Logging": { "LogLevel": { "Default": "Information" } },
          "Orders": { "MaxItems": 50, "Enabled": true },
          "ConnectionStrings": { "Main": "x" }
        }
        """;

    private static async Task<CodeGraph> Build()
    {
        using var ts = new TestSolution()
            .Project("App", ("Shim.cs", ConfigShim), ("Startup.cs", Consumer))
            .File("App", "appsettings.json", Settings);
        return await ts.BuildGraphAsync();
    }

    private static IEnumerable<string> ConfigTargets(CodeGraph g, string sourceId)
        => g.GetOutgoing(sourceId).Where(e => e.Kind == EdgeKinds.ReadsConfig).Select(e => e.Target);

    private const string Prefix = "json:App/appsettings.json#";

    [Fact]
    public async Task Indexer_access_links_to_json_key()
        => Assert.Contains(Prefix + "Logging:LogLevel:Default", ConfigTargets(await Build(), "App.Startup.Level()"));

    [Fact]
    public async Task GetSection_chain_is_combined_into_full_path()
        => Assert.Contains(Prefix + "Orders:Enabled", ConfigTargets(await Build(), "App.Startup.Section()"));

    [Fact]
    public async Task GetConnectionString_maps_to_ConnectionStrings_section()
        => Assert.Contains(Prefix + "ConnectionStrings:Main", ConfigTargets(await Build(), "App.Startup.Conn()"));

    [Fact]
    public async Task Constant_keys_are_resolved()
        => Assert.Contains(Prefix + "Orders:MaxItems", ConfigTargets(await Build(), "App.Startup.Max()"));

    // Regressão D-22: seção guardada em variável local perdia o prefixo ("Enabled" em vez de "Orders:Enabled").
    [Fact]
    public async Task Section_stored_in_local_variable_keeps_prefix()
        => Assert.Contains(Prefix + "Orders:Enabled", ConfigTargets(await Build(), "App.Startup.ViaLocal()"));

    [Fact]
    public async Task Keys_are_case_insensitive_like_dotnet_configuration()
        => Assert.Contains(Prefix + "Logging:LogLevel:Default", ConfigTargets(await Build(), "App.Startup.CaseInsensitive()"));

    [Fact]
    public async Task Unknown_keys_are_kept_as_unresolved_property_instead_of_dangling_edge()
    {
        var g = await Build();
        Assert.Empty(ConfigTargets(g, "App.Startup.Missing()"));
        Assert.Contains("Does:Not:Exist", g.GetNode("App.Startup.Missing()")!.Get(NodeProperties.UnresolvedConfigKeys));
    }
}
