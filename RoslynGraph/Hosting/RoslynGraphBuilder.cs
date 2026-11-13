using RoslynGraph.Building;
using RoslynGraph.Documents;

namespace RoslynGraph.Hosting;

/// <summary>Ponto de entrada da biblioteca.</summary>
public static class RoslynGraphHost
{
    /// <summary>Builder com os padrões: MSBuild como loader e provedores JSON e MSBuild (.csproj/.props) registrados.</summary>
    public static RoslynGraphBuilder CreateBuilder() => new();
}

/// <summary>
/// Configuração fluente de uma <see cref="GraphSession"/>. Front-ends (CLI, MCP, testes) montam a sessão
/// por aqui; plugins se registram com métodos de extensão (ex.: <c>AddSemanticGraph()</c>).
/// </summary>
public sealed class RoslynGraphBuilder
{
    private readonly List<IDocumentNodeProvider> _providers = [new JsonDocumentNodeProvider(), new MsBuildProjectNodeProvider()];
    private readonly List<IGraphEnricher> _enrichers = [new PackageVersionEnricher()];
    private ISolutionLoader _loader = new MsBuildSolutionLoader();

    public GraphBuildOptions Options { get; } = new();

    public RoslynGraphBuilder Configure(Action<GraphBuildOptions> configure)
    {
        configure(Options);
        return this;
    }

    public RoslynGraphBuilder UseSolutionLoader(ISolutionLoader loader)
    {
        _loader = loader;
        return this;
    }

    public RoslynGraphBuilder AddDocumentProvider(IDocumentNodeProvider provider)
    {
        // Provedores adicionados depois têm prioridade (permite substituir o JSON padrão).
        _providers.Insert(0, provider);
        return this;
    }

    public RoslynGraphBuilder ClearDocumentProviders()
    {
        _providers.Clear();
        return this;
    }

    public RoslynGraphBuilder AddEnricher(IGraphEnricher enricher)
    {
        if (_enrichers.All(e => e.Name != enricher.Name)) _enrichers.Add(enricher);
        return this;
    }

    public GraphSession Build() => new(_loader, new GraphBuilder(Options, _providers.ToList(), _enrichers.ToList()));
}
