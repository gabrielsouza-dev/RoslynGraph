using RoslynGraph.Core;
using RoslynGraph.Models.Graph;

namespace RoslynGraph.Plugins.SemanticGraph.Core;

public class GraphHandler : IGraphHandler
{
    private readonly GraphEngine _graphCode;

    public GraphHandler(GraphEngine graphCode)
    {
        _graphCode = graphCode;
    }

    public async Task<Graph?> SearchInGraph(string id) => await _graphCode.SearchInGraph(id);
    public async Task<Graph?> SearchInSource(string id) => throw new NotImplementedException();
}

public interface IGraphHandler
{
    Task<Graph?> SearchInSource(string id);
    Task<Graph?> SearchInGraph(string id);

}