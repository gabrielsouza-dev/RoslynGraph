using RoslynGraph.Model;

namespace RoslynGraph.Building;

/// <summary>
/// Resultado parcial de um extrator (um documento). Fragmentos são produzidos em paralelo e
/// mesclados no grafo em ordem determinística.
/// </summary>
public sealed class GraphFragment
{
    public List<GraphNode> Nodes { get; } = new();
    public List<GraphEdge> Edges { get; } = new();

    /// <summary>Leituras de configuração encontradas no código: (id do membro, caminho da chave).</summary>
    public List<(string SourceId, string Key)> ConfigReferences { get; } = new();

    public List<string> Diagnostics { get; } = new();
}
