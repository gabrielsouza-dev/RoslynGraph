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

    /// <summary>Bindings do options pattern: (membro que faz o bind, id do tipo de opções, seção).</summary>
    public List<ConfigBinding> ConfigBindings { get; } = new();

    public List<string> Diagnostics { get; } = new();
}

/// <summary>Tipo de opções ligado a uma seção de configuração (ex.: <c>Configure&lt;OrdersOptions&gt;(GetSection("Orders"))</c>).</summary>
public sealed record ConfigBinding(string SourceId, string OptionsTypeId, string Section);
