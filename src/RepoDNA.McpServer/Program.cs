using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Neo4j.Driver;
using RepoDNA.Shared;

var builder = Host.CreateApplicationBuilder(args);

// MCP servers talk stdio to the agent process, so stdout must stay reserved for
// protocol frames. Send our own logs to stderr instead of the default stdout.
builder.Logging.ClearProviders();
builder.Logging.AddConsole(options =>
{
    options.LogToStandardErrorThreshold = LogLevel.Trace;
});

builder.Services.AddSingleton<IDriver>(_ => Neo4jConnection.CreateDriver());

builder.Services
    .AddMcpServer()
    .WithStdioServerTransport()
    .WithToolsFromAssembly();

await builder.Build().RunAsync();
