using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Neo4j.Driver;
using RoslynGraph.Shared;

var builder = Host.CreateApplicationBuilder(args);

// MCP servers talk stdio to the agent process, so stdout must stay reserved for
// protocol frames. Send our own logs to stderr instead of the default stdout.
builder.Logging.ClearProviders();
builder.Logging.AddConsole(options =>
{
    options.LogToStandardErrorThreshold = LogLevel.Trace;
});

// Created up front, not lazily in the DI factory: a missing password should stop
// the server at startup with a clear message, not fail the agent's first tool call.
IDriver driver;
try
{
    driver = Neo4jConnection.CreateDriver();
}
catch (InvalidOperationException e)
{
    Console.Error.WriteLine(e.Message);
    return 1;
}

builder.Services.AddSingleton(driver);

builder.Services
    .AddMcpServer()
    .WithStdioServerTransport()
    .WithToolsFromAssembly();

await builder.Build().RunAsync();
return 0;
