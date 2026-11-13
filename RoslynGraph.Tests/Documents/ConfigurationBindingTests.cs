using RoslynGraph.Model;
using RoslynGraph.Tests.Support;

namespace RoslynGraph.Tests.Documents;

/// <summary>L-01: chaves dinâmicas — options pattern e seções guardadas em campos.</summary>
public class ConfigurationBindingTests
{
    private const string Consumer = """
        using Microsoft.Extensions.Configuration;
        using Microsoft.Extensions.DependencyInjection;
        namespace App;
        public class OrdersOptions
        {
            public int MaxItems { get; set; }
            public RetryOptions Retry { get; set; } = new();
        }
        public class RetryOptions { public int Count { get; set; } }
        public class FeatureOptions { public bool Discounts { get; set; } }
        public class LimitsOptions { public int Rate { get; set; } }
        public class BoundLater { public int Rate { get; set; } }

        public class Registration
        {
            public void Register(IServiceCollection services, IConfiguration cfg)
            {
                services.Configure<OrdersOptions>(cfg.GetSection("Orders"));
                services.AddOptions<FeatureOptions>().BindConfiguration("Features");
            }
            public LimitsOptions Limits(IConfiguration cfg) => cfg.GetSection("Limits").Get<LimitsOptions>()!;
            public void Manual(IConfiguration cfg) { var b = new BoundLater(); cfg.GetSection("Limits").Bind(b); }
        }

        public class Holder
        {
            private readonly IConfigurationSection _orders;
            private readonly IConfiguration _cfg;
            public Holder(IConfiguration cfg) { _cfg = cfg; _orders = cfg.GetSection("Orders"); }
            public string? Max() => _orders["MaxItems"];
            public string? Direct() => _cfg["Features:Discounts"];
        }
        """;

    private const string Settings = """
        {
          "Orders": { "MaxItems": 50, "Retry": { "Count": 3 } },
          "Features": { "Discounts": true },
          "Limits": { "Rate": 10 }
        }
        """;

    private const string Prefix = "json:App/appsettings.json#";

    private static async Task<CodeGraph> Build()
    {
        using var ts = new TestSolution()
            .Project("App", ("Shim.cs", ConfigShim.Code), ("App.cs", Consumer))
            .File("App", "appsettings.json", Settings);
        return await ts.BuildGraphAsync();
    }

    private static IEnumerable<string> ConfigTargets(CodeGraph g, string sourceId)
        => g.GetOutgoing(sourceId).Where(e => e.Kind == EdgeKinds.ReadsConfig).Select(e => e.Target);

    [Fact]
    public async Task Configure_T_binds_properties_to_section_keys()
    {
        var g = await Build();
        Assert.Contains(Prefix + "Orders:MaxItems", ConfigTargets(g, "App.OrdersOptions.MaxItems"));
        Assert.Contains(Prefix + "Orders", ConfigTargets(g, "App.OrdersOptions"));
    }

    [Fact]
    public async Task Nested_options_objects_are_followed()
        => Assert.Contains(Prefix + "Orders:Retry:Count", ConfigTargets(await Build(), "App.RetryOptions.Count"));

    [Fact]
    public async Task AddOptions_BindConfiguration_binds_properties()
        => Assert.Contains(Prefix + "Features:Discounts", ConfigTargets(await Build(), "App.FeatureOptions.Discounts"));

    [Fact]
    public async Task Section_Get_T_binds_properties()
        => Assert.Contains(Prefix + "Limits:Rate", ConfigTargets(await Build(), "App.LimitsOptions.Rate"));

    [Fact]
    public async Task Section_Bind_instance_binds_properties()
        => Assert.Contains(Prefix + "Limits:Rate", ConfigTargets(await Build(), "App.BoundLater.Rate"));

    [Fact]
    public async Task Section_stored_in_field_assigned_in_constructor_keeps_prefix()
        => Assert.Contains(Prefix + "Orders:MaxItems", ConfigTargets(await Build(), "App.Holder.Max()"));

    [Fact]
    public async Task Configuration_field_without_section_still_works()
        => Assert.Contains(Prefix + "Features:Discounts", ConfigTargets(await Build(), "App.Holder.Direct()"));

    [Fact]
    public async Task Readers_of_a_key_include_bound_properties()
    {
        var g = await Build();
        var readers = g.GetIncoming(Prefix + "Orders:MaxItems").Where(e => e.Kind == EdgeKinds.ReadsConfig).Select(e => e.Source).ToList();
        Assert.Contains("App.OrdersOptions.MaxItems", readers);
        Assert.Contains("App.Holder.Max()", readers);
    }
}
