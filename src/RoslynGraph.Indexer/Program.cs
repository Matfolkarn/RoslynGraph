using Microsoft.Build.Locator;
using Neo4j.Driver;
using RoslynGraph.Indexer;
using RoslynGraph.Shared;

// Usage: RoslynGraph.Indexer [--dry-run] [--allow-errors] <path-to.sln>
//   --dry-run       load/walk/resolve and print every edge, but never touch Neo4j
//                   (for checking indexer output, e.g. against fixtures/, without a database)
//   --allow-errors  index even if the solution has compile errors (graph may be incomplete)
var flags = args.Where(a => a.StartsWith("--")).ToHashSet();
var positional = args.Where(a => !a.StartsWith("--")).ToArray();

var unknown = flags.Except(["--dry-run", "--allow-errors"]).ToList();
if (unknown.Count > 0)
{
    Console.Error.WriteLine($"Unknown option(s): {string.Join(", ", unknown)}");
    return 1;
}

var dryRun = flags.Contains("--dry-run");
var allowErrors = flags.Contains("--allow-errors");

if (dryRun)
{
    if (positional.Length == 0)
    {
        Console.Error.WriteLine("--dry-run needs a solution path.");
        return 1;
    }

    MSBuildLocator.RegisterDefaults();
    return await SolutionIndexer.RunAsync(driver: null, positional[0], allowErrors);
}

IDriver driverOrNull;
try
{
    driverOrNull = Neo4jConnection.CreateDriver();
}
catch (InvalidOperationException e)
{
    Console.Error.WriteLine(e.Message);
    return 1;
}

await using var driver = driverOrNull;
await Neo4jSchema.EnsureAsync(driver);
Console.WriteLine("Neo4j schema ensured (constraints/indexes).");

if (positional.Length == 0)
{
    Console.WriteLine("No solution path given (usage: dotnet run --project src/RoslynGraph.Indexer -- [--dry-run] [--allow-errors] <path-to.sln>). Skipping load/walk.");
    return 0;
}

MSBuildLocator.RegisterDefaults();
return await SolutionIndexer.RunAsync(driver, positional[0], allowErrors);
