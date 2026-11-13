using System.Xml;
using System.Xml.Linq;
using RoslynGraph.Building;
using RoslynGraph.Model;

namespace RoslynGraph.Documents;

/// <summary>
/// Lê arquivos MSBuild (<c>.csproj</c>, <c>.props</c>, <c>.targets</c>) como XML (sem avaliar o MSBuild).
/// Cria um nó por propriedade de <c>PropertyGroup</c> e por <c>PackageReference</c>, mais um nó compartilhado
/// <c>package:&lt;Id&gt;</c> por pacote, com aresta <c>project → package</c> (<see cref="EdgeKinds.DependsOn"/>).
/// Valores com <c>$(...)</c> ficam como texto; com Central Package Management (sem <c>Version</c>), a versão fica <c>(central)</c>.
/// </summary>
public sealed class MsBuildProjectNodeProvider : IDocumentNodeProvider
{
    public const string IdPrefix = "msbuild";
    private static readonly string[] Extensions = [".csproj", ".props", ".targets"];

    public string Name => "msbuild";

    public bool CanHandle(string filePath) => Extensions.Any(e => filePath.EndsWith(e, StringComparison.OrdinalIgnoreCase));

    public Task<DocumentExtraction> ExtractAsync(DocumentContext context, CancellationToken cancellationToken)
    {
        var result = new DocumentExtraction();
        XDocument doc;
        try
        {
            doc = XDocument.Parse(context.Text);
        }
        catch (XmlException ex)
        {
            result.ParseError = ex.Message;
            return Task.FromResult(result);
        }

        // Projetos MSBuild antigos usam namespace XML; LocalName ignora isso.
        var elements = doc.Root?.Elements() ?? [];
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var packages = 0;

        foreach (var property in elements.Where(e => e.Name.LocalName == "PropertyGroup").SelectMany(g => g.Elements()))
        {
            var id = context.NodeId(IdPrefix, "Property:" + property.Name.LocalName);
            if (!seen.Add(id)) continue; // a primeira definição vence (redefinições condicionais são ignoradas)
            result.Nodes.Add(new GraphNode
            {
                Id = id,
                Kind = NodeKinds.MsBuildProperty,
                Name = property.Name.LocalName,
                ParentId = context.FileNodeId,
                Project = context.ProjectName,
            }.Set(NodeProperties.Value, Truncate(property.Value.Trim(), context.Options.MaxJsonValueLength))
             .Set("condition", (string?)property.Attribute("Condition") ?? (string?)property.Parent?.Attribute("Condition")));
        }

        foreach (var reference in elements.Where(e => e.Name.LocalName == "ItemGroup").SelectMany(g => g.Elements()).Where(e => e.Name.LocalName == "PackageReference"))
        {
            var packageId = ((string?)reference.Attribute("Include") ?? (string?)reference.Attribute("Update"))?.Trim();
            if (string.IsNullOrEmpty(packageId)) continue;
            var version = (string?)reference.Attribute("Version")
                          ?? reference.Elements().FirstOrDefault(e => e.Name.LocalName == "Version")?.Value
                          ?? "(central)";

            var id = context.NodeId(IdPrefix, "PackageReference:" + packageId);
            if (!seen.Add(id)) continue;
            packages++;

            result.Nodes.Add(new GraphNode
            {
                Id = id,
                Kind = NodeKinds.PackageReference,
                Name = packageId,
                ParentId = context.FileNodeId,
                Project = context.ProjectName,
            }.Set(NodeProperties.Version, version.Trim()).Set(NodeProperties.PackageId, packageId));

            result.Nodes.Add(new GraphNode { Id = NodeIds.Packages, Kind = NodeKinds.Folder, Name = "packages", ParentId = NodeIds.Solution });
            result.Nodes.Add(new GraphNode { Id = NodeIds.Package(packageId), Kind = NodeKinds.Package, Name = packageId, ParentId = NodeIds.Packages });
            result.Edges.Add(new GraphEdge(NodeIds.Project(context.ProjectName), NodeIds.Package(packageId), EdgeKinds.DependsOn, IsExternal: true));
        }

        if (packages > 0) result.FileProperties["packageReferences"] = packages.ToString();
        return Task.FromResult(result);
    }

    private static string Truncate(string text, int max) => text.Length > max ? text[..max] + "…" : text;
}

/// <summary>
/// Enricher padrão: consolida no nó <c>package:X</c> as versões referenciadas pelos projetos
/// (ex.: <c>"13.0.1, 13.0.3"</c> denuncia versões divergentes).
/// </summary>
public sealed class PackageVersionEnricher : IGraphEnricher
{
    public string Name => "package-versions";

    public Task EnrichAsync(GraphEnrichmentContext context, CancellationToken cancellationToken)
    {
        var versions = context.Graph.Nodes
            .Where(n => n.Kind == NodeKinds.PackageReference && n.Get(NodeProperties.PackageId) != null)
            .GroupBy(n => n.Get(NodeProperties.PackageId)!, StringComparer.OrdinalIgnoreCase);

        foreach (var group in versions)
        {
            var distinct = group.Select(n => n.Get(NodeProperties.Version)!).Distinct().Order(StringComparer.Ordinal);
            context.Graph.GetNode(NodeIds.Package(group.Key))?.Set(NodeProperties.Version, string.Join(", ", distinct));
        }
        return Task.CompletedTask;
    }
}
