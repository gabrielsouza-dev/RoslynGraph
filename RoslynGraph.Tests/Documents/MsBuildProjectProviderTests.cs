using RoslynGraph.Documents;
using RoslynGraph.Model;
using RoslynGraph.Tests.Support;

namespace RoslynGraph.Tests.Documents;

/// <summary>L-04: dependências NuGet e propriedades MSBuild no grafo.</summary>
public class MsBuildProjectProviderTests
{
    private const string AppProject = """
        <Project Sdk="Microsoft.NET.Sdk">
          <PropertyGroup>
            <TargetFramework>net10.0</TargetFramework>
            <Nullable>enable</Nullable>
          </PropertyGroup>
          <ItemGroup>
            <PackageReference Include="Newtonsoft.Json" Version="13.0.3" />
            <PackageReference Include="Serilog">
              <Version>4.0.0</Version>
            </PackageReference>
            <PackageReference Include="Central.Managed" />
          </ItemGroup>
        </Project>
        """;

    private static async Task<CodeGraph> Build()
    {
        using var ts = new TestSolution()
            .Project("Lib", ("Lib.cs", "namespace L; public class X { }"))
            .ProjectWithRefs("App", ["Lib"], ("App.cs", "namespace A; public class Y { }"))
            .File("App", "App.csproj", AppProject)
            .File("Lib", "Lib.csproj", """<Project Sdk="Microsoft.NET.Sdk"><ItemGroup><PackageReference Include="Newtonsoft.Json" Version="13.0.1" /></ItemGroup></Project>""");
        return await ts.BuildGraphAsync();
    }

    [Fact]
    public async Task Package_references_become_nodes_under_the_project_file()
    {
        var g = await Build();
        var reference = g.GetNode("msbuild:App/App.csproj#PackageReference:Newtonsoft.Json")!;
        Assert.Equal(NodeKinds.PackageReference, reference.Kind);
        Assert.Equal("file:App/App.csproj", reference.ParentId);
        Assert.Equal("13.0.3", reference.Get(NodeProperties.Version));
        Assert.Equal("4.0.0", g.GetNode("msbuild:App/App.csproj#PackageReference:Serilog")!.Get(NodeProperties.Version));
        Assert.Equal("(central)", g.GetNode("msbuild:App/App.csproj#PackageReference:Central.Managed")!.Get(NodeProperties.Version));
    }

    [Fact]
    public async Task Packages_are_shared_nodes_with_depends_on_edges_from_projects()
    {
        var g = await Build();
        var package = g.GetNode("package:Newtonsoft.Json")!;
        Assert.Equal(NodeKinds.Package, package.Kind);
        Assert.Equal(NodeIds.Packages, package.ParentId);
        Assert.Equal(NodeIds.Solution, g.GetNode(NodeIds.Packages)!.ParentId);

        var dependents = g.GetIncoming(package.Id).Where(e => e.Kind == EdgeKinds.DependsOn).Select(e => e.Source).Order().ToList();
        Assert.Equal(["project:App", "project:Lib"], dependents);
        Assert.Equal("13.0.1, 13.0.3", package.Get(NodeProperties.Version)); // versões distintas em uso
    }

    [Fact]
    public async Task Properties_are_navigable()
    {
        var g = await Build();
        var tfm = g.GetNode("msbuild:App/App.csproj#Property:TargetFramework")!;
        Assert.Equal(NodeKinds.MsBuildProperty, tfm.Kind);
        Assert.Equal("net10.0", tfm.Get(NodeProperties.Value));
    }

    [Fact]
    public async Task Project_references_become_depends_on_edges()
    {
        var g = await Build();
        Assert.Contains(g.GetOutgoing("project:App"), e => e.Kind == EdgeKinds.DependsOn && e.Target == "project:Lib");
    }

    [Fact]
    public async Task Invalid_xml_is_reported_on_the_file()
    {
        using var ts = TestSolution.Single("namespace N; public class C { }").File("App", "App.csproj", "<Project><broken");
        var g = await ts.BuildGraphAsync();
        Assert.NotNull(g.GetNode("file:App/App.csproj")!.Get(NodeProperties.ParseError));
    }

    [Fact]
    public void Handles_project_and_msbuild_import_files()
    {
        var p = new MsBuildProjectNodeProvider();
        Assert.True(p.CanHandle("a/App.csproj"));
        Assert.True(p.CanHandle("a/Directory.Build.props"));
        Assert.True(p.CanHandle("a/custom.targets"));
        Assert.False(p.CanHandle("a/app.config"));
    }
}
