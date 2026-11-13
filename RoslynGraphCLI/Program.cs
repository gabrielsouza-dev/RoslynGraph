using RoslynGraph.Cli;
using RoslynGraph.Hosting;
using RoslynGraph.Plugins.SemanticGraph;

// CLI fina sobre a GraphSession: modo interativo (REPL) ou comando único com --command/-c.
var cli = CliArguments.Parse(args);
if (cli.Path is null)
{
    Console.Error.WriteLine("Usage: RoslynGraphCLI --path=<solution.sln|.slnx|.csproj> [--cache] [--command=\"search Order\"]");
    return 2;
}

await using var session = RoslynGraphHost.CreateBuilder().AddSemanticGraph().Build();
var shell = new CommandShell(session, Console.Out);

var load = await shell.ExecuteAsync(cli.UseCache ? "load --cache" : "load", cli.Path);
if (!load) return 1;

if (cli.Command is not null)
    return await shell.ExecuteAsync(cli.Command) ? 0 : 1;

if (!Console.IsOutputRedirected) shell.PrintBanner();

while (true)
{
    Console.Write("> ");
    var line = Console.ReadLine();
    if (line is null) break; // EOF (stdin fechado/redirecionado)
    line = line.Trim();
    if (line.Length == 0) continue;
    if (line is "exit" or "quit") break;
    await shell.ExecuteAsync(line);
}
return 0;
