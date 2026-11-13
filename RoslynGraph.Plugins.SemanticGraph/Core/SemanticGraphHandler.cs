using RoslynGraph.Core;

namespace RoslynGraph.Plugins.SemanticGraph.Core;

public class SemanticGraphHandler : IGraphHandler
{
    private readonly GraphEngine _graphCode;
    private readonly SemanticGraphEngine _graphSemantic;
    public SemanticGraphHandler(GraphEngine graphCode, SemanticGraphEngine graphSemantic)
    {
        _graphCode = graphCode;
        _graphSemantic = graphSemantic;
    }

    public Task<Models.Graph.Graph?> SearchInGraph(string id)
    {
        throw new NotImplementedException();
    }

    public Task<Models.Graph.Graph?> SearchInSource(string id)
    {
        throw new NotImplementedException();
    }
}