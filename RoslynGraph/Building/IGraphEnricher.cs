using Microsoft.CodeAnalysis;
using RoslynGraph.Model;

namespace RoslynGraph.Building;

/// <summary>
/// Plugin que roda depois da extração, com o grafo completo. Pode adicionar propriedades, nós e arestas.
/// Exceções são capturadas e viram diagnóstico — um plugin quebrado não derruba a construção.
/// </summary>
public interface IGraphEnricher
{
    string Name { get; }
    Task EnrichAsync(GraphEnrichmentContext context, CancellationToken cancellationToken);
}

public sealed class GraphEnrichmentContext(CodeGraph graph, Solution solution, GraphBuildOptions options)
{
    public CodeGraph Graph { get; } = graph;

    /// <summary>Solução Roslyn usada na construção (para análises semânticas adicionais).</summary>
    public Solution Solution { get; } = solution;

    public GraphBuildOptions Options { get; } = options;

    public List<string> Diagnostics { get; } = new();
}

/// <summary>Resultado de uma construção ou carga de grafo.</summary>
public sealed record GraphBuildResult(CodeGraph Graph, IReadOnlyList<string> Diagnostics, TimeSpan Duration, bool FromCache = false)
{
    /// <summary>Estado para atualização incremental (null quando o grafo veio do cache).</summary>
    public BuildState? State { get; init; }
}
