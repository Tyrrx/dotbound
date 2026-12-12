using Application;
using Infrastructure;
using Mcp;
using ModelContextProtocol.Protocol;
using Microsoft.Build.Locator;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using System.Reflection;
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
    .AddSingleton(sp => Composition.UseCases(sp.GetRequiredService<SolutionSession>()))
    .AddMcpServer(o =>
    {
        o.ServerInstructions = ArchPrompts.Instructions;
        // otherwise the SDK reports the assembly name "Mcp"
        var version = typeof(Composition).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0";
        o.ServerInfo = new Implementation { Name = BuildCheck.Command, Version = version.Split('+')[0] };
    })
    .WithStdioServerTransport()
    .WithRequestFilters(f => f.AddCallToolFilter(ArchTools.ReportErrors))
    .WithToolsFromAssembly(serializerOptions: JsonModelStore.Json)
    .WithResourcesFromAssembly()
    .WithPromptsFromAssembly(serializerOptions: JsonModelStore.Json);
await builder.Build().RunAsync();
return 0;

namespace Mcp
{
    /// <summary>Wires the use cases to their adapters; shared by the MCP server, the CLI and the tests.</summary>
    public static class Composition
    {
        public static ArchitectureUseCases UseCases(IFactSource facts) => new(facts, new JsonModelStore(), new AnnotationWriter());
    }
}
