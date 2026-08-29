using Microsoft.Build.Locator;
using RepoDNA.Indexer;
using RepoDNA.Shared;

await using var driver = Neo4jConnection.CreateDriver();
await Neo4jSchema.EnsureAsync(driver);
Console.WriteLine("Neo4j schema ensured (constraints/indexes).");

if (args.Length == 0)
{
    Console.WriteLine("No solution path given (usage: dotnet run --project src/RepoDNA.Indexer -- <path-to.sln>). Skipping load/walk.");
    return;
}

MSBuildLocator.RegisterDefaults();
await SolutionIndexer.RunAsync(driver, args[0]);
