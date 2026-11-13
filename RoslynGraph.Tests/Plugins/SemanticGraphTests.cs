using RoslynGraph.Model;
using RoslynGraph.Plugins.SemanticGraph;
using RoslynGraph.Tests.Support;

namespace RoslynGraph.Tests.Plugins;

public class LayerClassifierTests
{
    [Theory]
    [InlineData("OrderRepository", "Shop", null, ArchitectureLayer.Infrastructure)]
    [InlineData("OrderService", "Shop", null, ArchitectureLayer.Application)]
    [InlineData("OrderController", "Shop", null, ArchitectureLayer.Presentation)]
    [InlineData("CustomerEntity", "Shop", null, ArchitectureLayer.Domain)]
    [InlineData("AppDbContext", "Shop", "DbContext", ArchitectureLayer.Infrastructure)]
    [InlineData("Whatever", "Shop", null, ArchitectureLayer.Unknown)]
    public void Name_and_base_type_heuristics(string name, string ns, string? baseType, ArchitectureLayer expected)
        => Assert.Equal(expected, LayerClassifier.Classify(name, ns, baseType));

    // Regressão D-19: regras por nome vinham antes das de namespace;
    // "Shop.Infrastructure.EmailService" virava Application.
    [Fact]
    public void Namespace_segment_wins_over_name_suffix()
        => Assert.Equal(ArchitectureLayer.Infrastructure, LayerClassifier.Classify("EmailService", "Shop.Infrastructure.Mail", null));

    // Regressão D-19: Contains("Page") classificava PagedList como Presentation.
    [Fact]
    public void Substring_matches_do_not_misclassify()
    {
        Assert.Equal(ArchitectureLayer.Shared, LayerClassifier.Classify("PagedList", "Shop.Common", null));
        Assert.Equal(ArchitectureLayer.Unknown, LayerClassifier.Classify("Homepage", "Shop", null));
        Assert.Equal(ArchitectureLayer.Unknown, LayerClassifier.Classify("Feedback", "Shop.Subdomain", null));
    }
}

public class SemanticGraphEnricherTests
{
    private const string Code = """
        namespace Shop.Domain { public class Order { } public interface IOrderStore { void Add(Order o); } }
        namespace Shop.Infrastructure
        {
            public class SqlOrderStore : Shop.Domain.IOrderStore { public void Add(Shop.Domain.Order o) { } }
        }
        namespace Shop.Application
        {
            public class OrderService
            {
                public void Place()
                {
                    var store = new Shop.Infrastructure.SqlOrderStore(); // violação: Application → Infrastructure
                    store.Add(new Shop.Domain.Order());
                }
            }
        }
        """;

    private static async Task<CodeGraph> Build()
    {
        using var ts = TestSolution.Single(Code);
        return await ts.BuildGraphAsync(b => b.AddSemanticGraph());
    }

    [Fact]
    public async Task Types_and_members_receive_layer_property()
    {
        var g = await Build();
        Assert.Equal("Domain", g.GetNode("Shop.Domain.Order")!.Get(SemanticProperties.Layer));
        Assert.Equal("Application", g.GetNode("Shop.Application.OrderService.Place()")!.Get(SemanticProperties.Layer));
        Assert.Null(g.GetNode("namespace:Shop")!.Get(SemanticProperties.Layer));
    }

    [Fact]
    public async Task Detects_dependency_rule_violations()
    {
        var analysis = new LayerAnalysis(await Build());
        var violations = analysis.FindViolations();

        var v = Assert.Single(violations, v => v.SourceType == "Shop.Application.OrderService");
        Assert.Equal("Shop.Infrastructure.SqlOrderStore", v.TargetType);
        Assert.Equal(ArchitectureLayer.Application, v.SourceLayer);
        Assert.Equal(ArchitectureLayer.Infrastructure, v.TargetLayer);
        Assert.NotEmpty(v.Edges);

        // Infrastructure → Domain é permitido (inversão de dependência).
        Assert.DoesNotContain(violations, v => v.SourceType == "Shop.Infrastructure.SqlOrderStore");
    }

    [Fact]
    public async Task Overview_groups_types_by_layer()
    {
        var overview = new LayerAnalysis(await Build()).GetOverview();
        Assert.Equal(2, overview[ArchitectureLayer.Domain].Count);
        Assert.Contains("Shop.Application.OrderService", overview[ArchitectureLayer.Application]);
    }
}
