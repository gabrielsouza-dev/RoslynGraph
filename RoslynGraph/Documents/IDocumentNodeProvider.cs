using RoslynGraph.Building;
using RoslynGraph.Model;

namespace RoslynGraph.Documents;

/// <summary>
/// Ponto de extensão para arquivos não-C#. O núcleo cria os nós de pasta e arquivo; o provedor cria os nós
/// da estrutura interna do arquivo, sempre como descendentes de <see cref="DocumentContext.FileNodeId"/>.
/// </summary>
/// <remarks>
/// Para um novo formato (YAML, XML, Markdown...): implemente esta interface, use
/// <see cref="DocumentContext.NodeId"/> para gerar ids e registre com <c>RoslynGraphBuilder.AddDocumentProvider</c>.
/// O provedor não deve lançar exceção por conteúdo inválido: reporte em <see cref="DocumentExtraction.ParseError"/>.
/// </remarks>
public interface IDocumentNodeProvider
{
    string Name { get; }

    /// <summary>Decide pelo caminho (normalmente pela extensão) se o arquivo é tratado por este provedor.</summary>
    bool CanHandle(string filePath);

    Task<DocumentExtraction> ExtractAsync(DocumentContext context, CancellationToken cancellationToken);
}

/// <summary>Dados do arquivo entregues ao provedor (o texto já vem lido).</summary>
public sealed record DocumentContext(
    string FilePath,
    string RelativePath,
    string ProjectName,
    string FileNodeId,
    string Text,
    GraphBuildOptions Options)
{
    /// <summary>Id padrão para um nó interno: <c>&lt;prefixo&gt;:&lt;projeto&gt;/&lt;caminho&gt;#&lt;chave&gt;</c>.</summary>
    public string NodeId(string prefix, string keyPath) => $"{prefix}:{ProjectName}/{NodeIds.Normalize(RelativePath)}#{keyPath}";
}

public sealed class DocumentExtraction
{
    public List<GraphNode> Nodes { get; } = new();
    public List<GraphEdge> Edges { get; } = new();

    /// <summary>Erro de leitura/parse (vira propriedade do nó do arquivo, sem abortar a construção).</summary>
    public string? ParseError { get; set; }

    /// <summary>Propriedades extras para o nó do arquivo (ex.: contagem de chaves, truncamento).</summary>
    public Dictionary<string, string> FileProperties { get; } = new();
}
