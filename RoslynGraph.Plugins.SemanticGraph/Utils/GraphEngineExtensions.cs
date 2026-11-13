using RoslynGraph.Core;
using RoslynGraph.Interfaces;
using RoslynGraph.Models.Graph.Edges;
using RoslynGraph.Models.Graph.Nodes;
using RoslynGraph.Plugins.SemanticGraph.Core;
using RoslynGraph.Utils;
using System.Threading.Channels;

namespace RoslynGraph.Plugins.SemanticGraph.Utils;

public static class GraphEngineExtensions
{
    public static (GraphEngine, SemanticGraphEngine) AsSemanticGraph(this SolutionPath path)
    {
        var nodeChannel = Channel.CreateUnbounded<DeclarationNode>();
        var edgeChannel = Channel.CreateUnbounded<InvocationEdge>();

        var codeGraph = new GraphEngine(path.Value, nodeChannel, edgeChannel);
        var semanticGraph = new SemanticGraphEngine(codeGraph, nodeChannel, edgeChannel);

        return (codeGraph, semanticGraph);
    }

    public static SemanticGraphHandler Build(this (GraphEngine codeGraph, SemanticGraphEngine semanticGrah) graphs)
    {
        return new SemanticGraphHandler(graphs.codeGraph, graphs.semanticGrah);
    }
}
