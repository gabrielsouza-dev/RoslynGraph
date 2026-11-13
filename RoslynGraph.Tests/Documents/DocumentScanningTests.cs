using RoslynGraph.Model;
using RoslynGraph.Tests.Support;

namespace RoslynGraph.Tests.Documents;

public class DocumentScanningTests
{
    [Fact]
    public async Task Folders_and_files_form_a_physical_hierarchy_under_the_project()
    {
        using var ts = TestSolution.Single("namespace N; public class C { }")
            .File("App", "Config/feature.json", "{ \"On\": true }");
        var g = await ts.BuildGraphAsync();

        var folder = g.GetNode("folder:App/Config")!;
        Assert.Equal(NodeKinds.Folder, folder.Kind);
        Assert.Equal("project:App", folder.ParentId);
        Assert.Equal(folder.Id, g.GetNode("file:App/Config/feature.json")!.ParentId);
    }

    [Fact]
    public async Task Build_output_and_tooling_directories_are_ignored()
    {
        using var ts = TestSolution.Single("namespace N; public class C { }")
            .File("App", "bin/Debug/app.deps.json", "{}")
            .File("App", "obj/project.assets.json", "{}")
            .File("App", "node_modules/x/package.json", "{}")
            .File("App", "package-lock.json", "{}");
        var g = await ts.BuildGraphAsync();

        Assert.DoesNotContain(g.Nodes, n => n.Kind is NodeKinds.File or NodeKinds.Folder);
    }

    [Fact]
    public async Task File_belongs_to_the_deepest_project_directory()
    {
        // Projeto "Outer" contém, no seu diretório, o diretório do projeto "Outer/Inner".
        using var ts = new TestSolution()
            .Project("Outer", ("O.cs", "namespace O; public class X { }"))
            .ProjectAt("Inner", Path.Combine("Outer", "Inner"), [], ("I.cs", "namespace I; public class Y { }"))
            .File("Inner", "settings.json", "{ \"A\": 1 }");
        var g = await ts.BuildGraphAsync();

        var files = g.Nodes.Where(n => n.Kind == NodeKinds.File).ToList();
        var file = Assert.Single(files);
        Assert.Equal("file:Inner/settings.json", file.Id);
    }

    [Fact]
    public async Task Documents_can_be_disabled()
    {
        using var ts = TestSolution.Single("namespace N; public class C { }")
            .File("App", "appsettings.json", "{ \"A\": 1 }");
        var g = await ts.BuildGraphAsync(b => b.Configure(o => o.IncludeDocuments = false));

        Assert.DoesNotContain(g.Nodes, n => n.Kind == NodeKinds.File);
    }
}
