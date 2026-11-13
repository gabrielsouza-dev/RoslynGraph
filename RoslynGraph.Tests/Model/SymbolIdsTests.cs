using RoslynGraph.Model;
using RoslynGraph.Tests.Support;

namespace RoslynGraph.Tests.Model;

public class SymbolIdsTests
{
    // Regressão D-07: o formato antigo não incluía parâmetros, então overloads colidiam no mesmo Id.
    [Fact]
    public async Task Overloads_get_distinct_ids()
    {
        using var ts = TestSolution.Single("""
            namespace Shop;
            public class Calc
            {
                public int Add(int a, int b) => a + b;
                public double Add(double a, double b) => a + b;
            }
            """);
        var graph = await ts.BuildGraphAsync();

        var adds = graph.Nodes.Where(n => n.Kind == NodeKinds.Method && n.Name == "Add").Select(n => n.Id).ToList();
        Assert.Equal(2, adds.Count);
        Assert.Contains("Shop.Calc.Add(int, int)", adds);
        Assert.Contains("Shop.Calc.Add(double, double)", adds);
    }

    [Theory]
    [InlineData("Shop.Calc.Add(int, int)", "Shop.Calc")]
    [InlineData("Shop.Repo<T>.Find(System.Func<T, bool>)", "Shop.Repo<T>")]
    [InlineData("Shop.Outer.Inner", "Shop.Outer")]
    [InlineData("Shop.Calc.Add(System.Collections.Generic.List<int>)", "Shop.Calc")]
    [InlineData("Shop", null)]
    public void GetParentCandidate_is_bracket_aware(string id, string? expected)
    {
        // Regressão D-05: Split('.') quebrava ids com pontos dentro de parâmetros/genéricos.
        Assert.Equal(expected, SymbolIds.GetParentCandidate(id));
    }

    // Regressão D-12: IdStable era Guid.NewGuid(), mudava a cada varredura.
    [Fact]
    public void StableId_is_deterministic()
    {
        Assert.Equal(NodeIds.StableId("Shop.Calc"), NodeIds.StableId("Shop.Calc"));
        Assert.NotEqual(NodeIds.StableId("Shop.Calc"), NodeIds.StableId("Shop.Calc2"));
        Assert.Equal(16, NodeIds.StableId("x").Length);
    }
}
