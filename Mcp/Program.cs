using Infrastructure;
using Mcp;
using Microsoft.Build.Locator;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Spectre.Console.Cli;

// Must run before any Microsoft.CodeAnalysis.Workspaces type is touched.
MSBuildLocator.RegisterDefaults();

// any argument means CLI (check, validate, --help); no arguments starts the MCP stdio server
if (args is [_, ..])
    return await Cli.Create().RunAsync(args);

// Content root defaults to the cwd, which the config reload watcher scans recursively: in a big repo
// startup outlasts the MCP client's connect timeout. Nothing here reads files relative to the content root.
var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { Args = args, ContentRootPath = AppContext.BaseDirectory });
// stdout is the MCP protocol channel, so logs go to stderr.
builder.Logging.AddConsole(o => o.LogToStandardErrorThreshold = LogLevel.Trace);
builder.Services
    .AddSingleton<SolutionSession>()
    .AddMcpServer(o => o.ServerInstructions = ArchPrompts.Instructions)
    .WithStdioServerTransport()
    .WithRequestFilters(f => f.AddCallToolFilter(ArchTools.ReportErrors))
    .WithToolsFromAssembly(serializerOptions: ModelStore.Json)
    .WithResourcesFromAssembly()
    .WithPromptsFromAssembly(serializerOptions: ModelStore.Json);
await builder.Build().RunAsync();
return 0;
