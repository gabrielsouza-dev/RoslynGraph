using RoslynGraph.Model;
using RoslynGraph.Querying;
using RoslynGraph.Tests.Support;

namespace RoslynGraph.Tests.Querying;

public class GraphQueryTests
{
    private const string Code = """
        namespace Shop;
        public class OrderRepository { public void Save() { } }
        public class OrderService
        {
            private readonly OrderRepository _repo = new();
            public void Place() { _repo.Save(); Audit(); }
            private void Audit() { Log(); }
            private void Log() { }
        }
        public class OrderController { public void Post(OrderService s) { s.Place(); } }
        public class Orders { }
        """;

    private static async Task<GraphQuery> Query()
    {
        using var ts = TestSolution.Single(Code);
        return new GraphQuery(await ts.BuildGraphAsync());
    }

    [Fact]
    public async Task Search_ranks_exact_name_before_partial_matches()
    {
        var q = await Query();
        var page = q.Search(new SearchRequest { Query = "orders" });

        Assert.Equal("Shop.Orders", page.Items[0].Id);
        Assert.Contains(page.Items, n => n.Id == "Shop.OrderService");
    }

    [Fact]
    public async Task Search_filters_by_kind_and_pages()
    {
        var q = await Query();
        var first = q.Search(new SearchRequest { Query = "Order", Kinds = [NodeKinds.Class], Limit = 2 });

        Assert.Equal(2, first.Items.Count);
        Assert.True(first.HasMore);
        Assert.All(first.Items, n => Assert.Equal(NodeKinds.Class, n.Kind));

        var second = q.Search(new SearchRequest { Query = "Order", Kinds = [NodeKinds.Class], Limit = 2, Offset = 2 });
        Assert.Empty(first.Items.Select(i => i.Id).Intersect(second.Items.Select(i => i.Id)));
        Assert.Equal(first.Total, second.Total);
    }

    [Fact]
    public async Task Search_with_multiple_terms_requires_all()
    {
        var q = await Query();
        var page = q.Search(new SearchRequest { Query = "order save" });
        Assert.Equal("Shop.OrderRepository.Save()", Assert.Single(page.Items).Id);
    }

    // Regressão D-04: só arestas de saída eram indexadas; "quem chama X" era impossível.
    [Fact]
    public async Task Neighbors_incoming_finds_callers()
    {
        var q = await Query();
        var n = q.GetNeighbors(new NeighborRequest { Id = "Shop.OrderService.Place()", Direction = EdgeDirection.Incoming });

        Assert.Contains(n.Edges, e => e.Source == "Shop.OrderController.Post(Shop.OrderService)");
        Assert.DoesNotContain(n.Edges, e => e.Target == "Shop.OrderRepository.Save()");
    }

    [Fact]
    public async Task Neighbors_respect_depth_kind_filter_and_limit()
    {
        var q = await Query();

        var d1 = q.GetNeighbors(new NeighborRequest { Id = "Shop.OrderService.Place()", Direction = EdgeDirection.Outgoing, EdgeKinds = [EdgeKinds.Invokes] });
        Assert.DoesNotContain(d1.Nodes, x => x.Id == "Shop.OrderService.Log()");

        var d2 = q.GetNeighbors(new NeighborRequest { Id = "Shop.OrderService.Place()", Direction = EdgeDirection.Outgoing, EdgeKinds = [EdgeKinds.Invokes], Depth = 2 });
        Assert.Contains(d2.Nodes, x => x.Id == "Shop.OrderService.Log()");

        var limited = q.GetNeighbors(new NeighborRequest { Id = "Shop.OrderService.Place()", Direction = EdgeDirection.Both, Depth = 3, Limit = 1 });
        Assert.Single(limited.Edges);
        Assert.True(limited.Truncated);
    }

    [Fact]
    public async Task Children_of_root_lists_projects_and_top_namespaces()
    {
        var q = await Query();
        var root = q.GetChildren(null);

        Assert.Contains(root.Items, n => n.Id == "project:App");
        Assert.Contains(root.Items, n => n.Id == "namespace:Shop");
    }

    // Regressão D-03: o fallback por prefixo retornava o ancestral errado (condição de parada invertida).
    [Fact]
    public async Task Resolve_falls_back_to_nearest_existing_ancestor()
    {
        var q = await Query();

        var exact = q.Resolve("Shop.OrderService.Place()");
        Assert.Equal("Shop.OrderService.Place()", exact.Node!.Id);
        Assert.False(exact.IsFallback);

        var fallback = q.Resolve("Shop.OrderService.Place(int)");
        Assert.Equal("Shop.OrderService", fallback.Node!.Id);
        Assert.True(fallback.IsFallback);
    }

    [Fact]
    public async Task Resolve_by_simple_name_returns_candidates_when_ambiguous()
    {
        var q = await Query();

        Assert.Equal("Shop.OrderController", q.Resolve("OrderController").Node!.Id);
        Assert.Equal("namespace:Shop", q.Resolve("Shop").Node!.Id);

        using var ts = TestSolution.Single("namespace A { public class X { } } namespace B { public class X { } }");
        var amb = new GraphQuery(await ts.BuildGraphAsync()).Resolve("X");
        Assert.Null(amb.Node);
        Assert.Equal(["A.X", "B.X"], amb.Candidates.Select(c => c.Id).Order());
    }

    [Fact]
    public async Task Overview_counts_kinds()
    {
        var q = await Query();
        var o = q.GetOverview();

        Assert.Equal(4, o.NodesByKind[NodeKinds.Class]);
        Assert.True(o.EdgesByKind[EdgeKinds.Invokes] >= 4);
        Assert.Equal(["App"], o.Projects);
    }
}
