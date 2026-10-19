using Microsoft.Build.Locator;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Spectre.Console.Cli;

// Must run before any Microsoft.CodeAnalysis.Workspaces type is touched.
MSBuildLocator.RegisterDefaults();

if (args is ["check", ..])
    return await Cli.Create().RunAsync(args);

var builder = Host.CreateApplicationBuilder(args);
// stdout is the MCP protocol channel, so logs go to stderr.
builder.Logging.AddConsole(o => o.LogToStandardErrorThreshold = LogLevel.Trace);
builder.Services
    .AddSingleton<SolutionSession>()
    .AddMcpServer()
    .WithStdioServerTransport()
    .WithToolsFromAssembly(serializerOptions: Metadata.Json)
    .WithResourcesFromAssembly()
    .WithPromptsFromAssembly(serializerOptions: Metadata.Json);
await builder.Build().RunAsync();
return 0;
