using RoslynGraph.Model;
using RoslynGraph.Persistence;

namespace RoslynGraph.Tests.Persistence;

public class GraphJsonStoreTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("rg-store").FullName;

    // Regressão D-01 (crítico): JsonHandler fazia Replace(".slnx", ...) e, para .sln/.csproj,
    // o caminho do JSON ficava igual ao da solução — a solução era sobrescrita.
    [Theory]
    [InlineData("My.sln")]
    [InlineData("My.slnx")]
    [InlineData("My.csproj")]
    [InlineData("weird.slnx.folder/My.sln")]
    public void Default_path_never_points_to_the_input(string input)
    {
        var source = Path.Combine(_dir, input);
        var path = GraphJsonStore.GetDefaultPath(source);

        Assert.NotEqual(Path.GetFullPath(source), Path.GetFullPath(path));
        Assert.EndsWith(".graph.json", path);
        Assert.Contains(".roslyngraph", path);
    }

    [Fact]
    public async Task Round_trip_preserves_nodes_edges_and_properties()
    {
        var g = new CodeGraph();
        g.AddNode(new GraphNode { Id = NodeIds.Solution, Kind = NodeKinds.Solution, Name = "s" });
        var n = new GraphNode
        {
            Id = "N.C.M(int)", Kind = NodeKinds.Method, Name = "M", ParentId = NodeIds.Solution,
            Parameters = [new ParameterInfo("x", "int")], Location = new SourceLocation("C.cs", 1, 3),
        };
        n.Set("layer", "Domain");
        g.AddNode(n);
        g.AddEdge(new GraphEdge("N.C.M(int)", "System.Console.WriteLine()", EdgeKinds.Invokes, IsExternal: true));

        var path = Path.Combine(_dir, "g.graph.json");
        await GraphJsonStore.SaveAsync(g, path);
        var loaded = (await GraphJsonStore.LoadAsync(path))!;

        var m = loaded.GetNode("N.C.M(int)")!;
        Assert.Equal("Domain", m.Get("layer"));
        Assert.Equal("int", m.Parameters![0].Type);
        Assert.Equal(3, m.Location!.EndLine);
        Assert.Single(loaded.GetIncoming("System.Console.WriteLine()"));
        Assert.Contains(loaded.GetChildren(NodeIds.Solution), c => c.Id == m.Id); // índice de filhos é reconstruído
    }

    [Fact]
    public async Task Load_missing_file_returns_null()
        => Assert.Null(await GraphJsonStore.LoadAsync(Path.Combine(_dir, "nope.json")));

    [Fact]
    public async Task Load_rejects_unknown_schema_version()
    {
        var path = Path.Combine(_dir, "old.json");
        await File.WriteAllTextAsync(path, """{ "schemaVersion": 999, "nodes": [], "edges": [] }""");
        await Assert.ThrowsAsync<InvalidDataException>(() => GraphJsonStore.LoadAsync(path));
    }

    [Fact]
    public async Task Save_creates_directory_and_leaves_no_temp_file()
    {
        var path = Path.Combine(_dir, "nested", "x.graph.json");
        await GraphJsonStore.SaveAsync(new CodeGraph(), path);

        Assert.True(File.Exists(path));
        Assert.Single(Directory.GetFiles(Path.GetDirectoryName(path)!));
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }
}
