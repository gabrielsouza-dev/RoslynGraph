using RoslynGraph.Model;
using RoslynGraph.Tests.Support;

namespace RoslynGraph.Tests.Building;

public class CSharpExtractionTests
{
    private const string Shop = """
        using System;
        namespace Shop.Domain
        {
            public interface IEntity { int Id { get; } }
            public abstract class EntityBase : IEntity { public int Id { get; set; } }
            public class Order : EntityBase
            {
                private readonly decimal _total;
                public Order(decimal total) { _total = total; Validate(); }
                public decimal Total => _total;
                private void Validate() { if (_total < 0) throw new ArgumentException("neg"); }
                public enum Status { Open, Closed }
            }
        }
        namespace Shop.Application
        {
            using Shop.Domain;
            public class OrderService
            {
                public Order Place(decimal total)
                {
                    var order = new Order(total);
                    Console.WriteLine(order.Total);
                    return order;
                }
            }
        }
        """;

    [Fact]
    public async Task Builds_hierarchy_solution_project_namespace_type_member()
    {
        using var ts = TestSolution.Single(Shop);
        var g = await ts.BuildGraphAsync();

        var order = g.GetNode("Shop.Domain.Order")!;
        Assert.Equal(NodeKinds.Class, order.Kind);
        Assert.Equal("namespace:Shop.Domain", order.ParentId);
        Assert.Equal("namespace:Shop", g.GetNode("namespace:Shop.Domain")!.ParentId);
        Assert.Equal(NodeIds.Solution, g.GetNode("namespace:Shop")!.ParentId);
        Assert.Equal(NodeIds.Solution, g.GetNode("project:App")!.ParentId);
        Assert.Equal("App", order.Project);

        var place = g.GetNode("Shop.Application.OrderService.Place(decimal)")!;
        Assert.Equal(NodeKinds.Method, place.Kind);
        Assert.Equal("Shop.Application.OrderService", place.ParentId);
    }

    [Fact]
    public async Task Extracts_constructors_properties_fields_and_enums()
    {
        using var ts = TestSolution.Single(Shop);
        var g = await ts.BuildGraphAsync();

        Assert.Equal(NodeKinds.Constructor, g.GetNode("Shop.Domain.Order.Order(decimal)")!.Kind);
        Assert.Equal(NodeKinds.Property, g.GetNode("Shop.Domain.Order.Total")!.Kind);
        Assert.Equal(NodeKinds.Field, g.GetNode("Shop.Domain.Order._total")!.Kind);
        var status = g.GetNode("Shop.Domain.Order.Status")!;
        Assert.Equal(NodeKinds.Enum, status.Kind);
        Assert.Equal("Shop.Domain.Order", status.ParentId);
    }

    // Regressão D-13: invocações em construtores eram ignoradas (só MethodDeclarationSyntax era lido).
    [Fact]
    public async Task Invocations_inside_constructor_become_edges()
    {
        using var ts = TestSolution.Single(Shop);
        var g = await ts.BuildGraphAsync();

        Assert.Contains(g.GetOutgoing("Shop.Domain.Order.Order(decimal)"),
            e => e.Kind == EdgeKinds.Invokes && e.Target == "Shop.Domain.Order.Validate()");
    }

    [Fact]
    public async Task Object_creation_becomes_creates_edge()
    {
        using var ts = TestSolution.Single(Shop);
        var g = await ts.BuildGraphAsync();

        Assert.Contains(g.GetOutgoing("Shop.Application.OrderService.Place(decimal)"),
            e => e.Kind == EdgeKinds.Creates && e.Target == "Shop.Domain.Order" && !e.IsExternal);
    }

    [Fact]
    public async Task Inheritance_and_implementation_edges()
    {
        using var ts = TestSolution.Single(Shop);
        var g = await ts.BuildGraphAsync();

        Assert.Contains(g.GetOutgoing("Shop.Domain.Order"), e => e.Kind == EdgeKinds.Inherits && e.Target == "Shop.Domain.EntityBase");
        Assert.Contains(g.GetOutgoing("Shop.Domain.EntityBase"), e => e.Kind == EdgeKinds.Implements && e.Target == "Shop.Domain.IEntity");
        Assert.DoesNotContain(g.GetOutgoing("Shop.Domain.EntityBase"), e => e.Target == "object");
    }

    [Fact]
    public async Task Uses_edges_point_to_source_types_of_signature()
    {
        using var ts = TestSolution.Single(Shop);
        var g = await ts.BuildGraphAsync();

        Assert.Contains(g.GetOutgoing("Shop.Application.OrderService.Place(decimal)"),
            e => e.Kind == EdgeKinds.Uses && e.Target == "Shop.Domain.Order");
    }

    // Regressão D-23: dependências injetadas via primary constructor não apareciam no grafo.
    [Fact]
    public async Task Primary_constructor_parameters_become_uses_edges()
    {
        using var ts = TestSolution.Single("""
            namespace N;
            public class Svc { }
            public class Controller(Svc service) { public Svc Get() => service; }
            """);
        var g = await ts.BuildGraphAsync();

        Assert.Contains(g.GetOutgoing("N.Controller"), e => e.Kind == EdgeKinds.Uses && e.Target == "N.Svc");
    }

    // L-02: acesso a propriedade/campo da solução vira aresta "accesses" (só alvos da solução, sem ruído da BCL).
    [Fact]
    public async Task Property_and_field_access_become_accesses_edges()
    {
        using var ts = TestSolution.Single("""
            using System.Collections.Generic;
            namespace N;
            public class Cfg { public const int Max = 3; public int Size { get; set; } public int this[int i] => i; }
            public class C
            {
                private readonly List<int> _items = new();
                private int _count;
                public int M(Cfg cfg)
                {
                    _count = cfg.Size + Cfg.Max + cfg[0] + _items.Count;
                    return nameof(cfg.Size).Length;
                }
            }
            """);
        var g = await ts.BuildGraphAsync();

        var edges = g.GetOutgoing("N.C.M(N.Cfg)").Where(e => e.Kind == EdgeKinds.Accesses).ToList();
        Assert.Contains(edges, e => e.Target == "N.Cfg.Size");
        Assert.Contains(edges, e => e.Target == "N.Cfg.Max");
        Assert.Contains(edges, e => e.Target == "N.Cfg.this[int]");
        Assert.Contains(edges, e => e.Target == "N.C._count");
        Assert.Contains(edges, e => e.Target == "N.C._items");
        Assert.DoesNotContain(edges, e => e.IsExternal);           // List<int>.Count fica de fora
        Assert.Single(edges, e => e.Target == "N.Cfg.Size");        // nameof não conta e não há duplicata
    }

    // Regressão D-14: métodos de tipos aninhados eram extraídos duas vezes (DescendantNodes no tipo externo).
    [Fact]
    public async Task Nested_type_members_are_not_duplicated()
    {
        using var ts = TestSolution.Single("""
            namespace N;
            public class Outer
            {
                public void A() { }
                public class Inner { public void B() { } }
            }
            """);
        var g = await ts.BuildGraphAsync();

        var b = Assert.Single(g.Nodes, n => n.Name == "B");
        Assert.Equal("N.Outer.Inner", b.ParentId);
        Assert.Equal("N.Outer", g.GetNode("N.Outer.Inner")!.ParentId);
    }

    // Regressão D-15: classes partial geravam um nó por arquivo.
    [Fact]
    public async Task Partial_types_merge_into_single_node()
    {
        using var ts = new TestSolution().Project("App",
            ("A.cs", "namespace N; public partial class P { public void A() { } }"),
            ("B.cs", "namespace N; public partial class P { public void B() { } }"));
        var g = await ts.BuildGraphAsync();

        Assert.Single(g.Nodes, n => n.Id == "N.P");
        Assert.Equal(2, g.GetChildren("N.P").Count());
    }

    // Regressão D-16: chamadas para outro projeto da mesma solução eram marcadas como externas.
    [Fact]
    public async Task IsExternal_means_outside_solution_source()
    {
        using var ts = new TestSolution()
            .Project("Lib", ("Lib.cs", "namespace L; public static class Util { public static int One() => 1; }"))
            .ProjectWithRefs("App", ["Lib"], ("App.cs", """
                namespace A;
                public class C { public void M() { L.Util.One(); System.Console.WriteLine(); } }
                """));
        var g = await ts.BuildGraphAsync();

        var edges = g.GetOutgoing("A.C.M()").Where(e => e.Kind == EdgeKinds.Invokes).ToList();
        Assert.Contains(edges, e => e.Target == "L.Util.One()" && !e.IsExternal);
        Assert.Contains(edges, e => e.Target == "System.Console.WriteLine()" && e.IsExternal);
    }

    [Fact]
    public async Task Generic_and_extension_invocations_target_the_declaration_id()
    {
        using var ts = TestSolution.Single("""
            namespace N;
            public static class Ext { public static int Twice(this int x) => x * 2; }
            public class Box<T> { public T Get(T v) => v; }
            public class C
            {
                public void M()
                {
                    var b = new Box<string>();
                    b.Get("x");
                    5.Twice();
                }
            }
            """);
        var g = await ts.BuildGraphAsync();

        var targets = g.GetOutgoing("N.C.M()").Where(e => e.Kind == EdgeKinds.Invokes).Select(e => e.Target).ToList();
        Assert.Contains("N.Box<T>.Get(T)", targets);
        Assert.Contains("N.Ext.Twice(int)", targets);
        Assert.NotNull(g.GetNode("N.Box<T>.Get(T)"));
        Assert.NotNull(g.GetNode("N.Ext.Twice(int)"));
    }

    // Regressão D-17: tipo de retorno era texto da sintaxe; parâmetros eram semânticos (inconsistente).
    [Fact]
    public async Task Signature_types_are_semantic_and_fully_qualified()
    {
        using var ts = TestSolution.Single("""
            using System.Collections.Generic;
            namespace N;
            public class Item { }
            public class C { public List<Item> All(int max, string? filter = null) => new(); }
            """);
        var g = await ts.BuildGraphAsync();

        var all = g.GetNode("N.C.All(int, string)")!;
        Assert.Equal("System.Collections.Generic.List<N.Item>", all.ReturnType);
        Assert.Equal(["max:int", "filter:string"], all.Parameters!.Select(p => $"{p.Name}:{p.Type}"));
        Assert.Equal("public", all.Accessibility);
    }

    [Fact]
    public async Task Location_points_to_declaration_lines()
    {
        using var ts = TestSolution.Single("namespace N;\npublic class C\n{\n    public void M()\n    {\n    }\n}\n");
        var g = await ts.BuildGraphAsync();

        var loc = g.GetNode("N.C.M()")!.Location!;
        Assert.EndsWith("Code.cs", loc.FilePath);
        Assert.Equal(4, loc.StartLine);
        Assert.Equal(6, loc.EndLine);
    }

    [Fact]
    public async Task Bodies_are_opt_in()
    {
        const string code = "namespace N; public class C { public int M() { return 42; } }";
        using var ts = TestSolution.Single(code);

        var without = await ts.BuildGraphAsync();
        Assert.Null(without.GetNode("N.C.M()")!.Body);

        var with = await ts.BuildGraphAsync(b => b.Configure(o => o.IncludeMemberBodies = true));
        Assert.Contains("return 42;", with.GetNode("N.C.M()")!.Body);
    }

    // Regressão D-21: top-level statements (Program.cs moderno) eram ignorados — nenhum nó nem aresta.
    [Fact]
    public async Task Top_level_statements_become_entry_point_member()
    {
        using var ts = new TestSolution().Executable().Project("App",
            ("Program.cs", "var s = new N.Svc(); s.Run();"),
            ("Svc.cs", "namespace N; public class Svc { public void Run() { } }"));
        var g = await ts.BuildGraphAsync();

        var main = Assert.Single(g.Nodes, n => n.Kind == NodeKinds.Method && n.ParentId == "Program");
        Assert.Contains(g.GetOutgoing(main.Id), e => e.Kind == EdgeKinds.Invokes && e.Target == "N.Svc.Run()");
        Assert.Contains(g.GetOutgoing(main.Id), e => e.Kind == EdgeKinds.Creates && e.Target == "N.Svc");
        Assert.Equal(NodeKinds.Class, g.GetNode("Program")!.Kind);
    }

    [Fact]
    public async Task Build_is_deterministic()
    {
        using var ts = TestSolution.Single(Shop);
        var a = await ts.BuildGraphAsync();
        var b = await ts.BuildGraphAsync();

        Assert.Equal(a.Nodes.Select(n => n.Id), b.Nodes.Select(n => n.Id));
        Assert.Equal(a.Edges.Select(e => e.ToString()), b.Edges.Select(e => e.ToString()));
    }
}
