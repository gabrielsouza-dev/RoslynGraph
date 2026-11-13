using RoslynGraph.Core;
using RoslynGraph.Plugins.SemanticGraph.Core;

namespace RoslynGraph.Utils;
public static class GraphEngineFactory
{
    public static SolutionPath WithPath(string path)
    {
            return new SolutionPath() { Value = path };
    }

    public static GraphHandler Build(this SolutionPath path)
    {
        var graph = new GraphEngine(path.Value);

        return new GraphHandler(graph);
    }
}

public class SolutionPath()
{
    public string Value { get; set; }
}