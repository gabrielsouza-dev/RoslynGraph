using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using RoslynGraph.Hosting;
using RoslynGraph.Mcp;
using RoslynGraph.Plugins.SemanticGraph;

// Servidor MCP via stdio. IMPORTANTE: stdout é o canal do protocolo — todo log vai para stderr.
var options = ServerArguments.Parse(args);

var builder = Host.CreateApplicationBuilder(args);
builder.Logging.ClearProviders();
builder.Logging.AddConsole(o => o.LogToStandardErrorThreshold = LogLevel.Trace);

builder.Services.AddSingleton(_ => RoslynGraphHost.CreateBuilder()
    .Configure(o => o.IncludeDocuments = !options.NoDocuments)
    .AddSemanticGraph()
    .Build());
builder.Services.AddSingleton(options);
builder.Services.AddHostedService<PreloadService>();

builder.Services
    .AddMcpServer(o =>
    {
        o.ServerInfo = new() { Name = "roslyngraph", Version = typeof(Program).Assembly.GetName().Version?.ToString() ?? "1.0.0" };
        o.ServerInstructions = ServerArguments.Instructions;
    })
    .WithStdioServerTransport()
    .WithToolsFromAssembly();

await builder.Build().RunAsync();
