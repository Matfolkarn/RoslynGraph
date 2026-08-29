using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.MSBuild;
using Neo4j.Driver;

namespace RepoDNA.Indexer;

/// <summary>
/// Deliberately kept out of Program.cs: MSBuildLocator.RegisterDefaults() must run
/// before any method that references MSBuild/Workspace types is JIT-compiled, and
/// Program.cs's top-level statements form Main() itself. Referencing
/// MSBuildWorkspace here instead means Main only calls RegisterDefaults() and then
/// this method — never touches the types directly.
/// </summary>
internal static class SolutionIndexer
{
    public static async Task RunAsync(IDriver driver, string solutionPathArg)
    {
        var solutionPath = Path.GetFullPath(solutionPathArg);
        if (!File.Exists(solutionPath))
        {
            Console.Error.WriteLine($"Solution file not found: {solutionPath}");
            return;
        }

        using var workspace = MSBuildWorkspace.Create();
        workspace.WorkspaceFailed += (_, e) =>
            Console.Error.WriteLine($"[workspace:{e.Diagnostic.Kind}] {e.Diagnostic.Message}");

        Console.WriteLine($"Loading solution: {solutionPath}");
        var solution = await workspace.OpenSolutionAsync(solutionPath);
        Console.WriteLine($"Loaded {solution.Projects.Count()} project(s).");

        var repoRoot = Path.GetDirectoryName(solutionPath)!;
        var result = await GraphBuilder.BuildAsync(solution, repoRoot);

        Console.WriteLine($"Collected {result.Nodes.Count} node(s):");
        foreach (var group in result.Nodes.GroupBy(n => n.Kind).OrderBy(g => g.Key))
        {
            Console.WriteLine($"  {group.Key,-10} {group.Count()}");
        }

        Console.WriteLine($"Collected {result.Edges.Count} edge(s):");
        foreach (var group in result.Edges.GroupBy(e => e.Type).OrderBy(g => g.Key))
        {
            Console.WriteLine($"  {group.Key,-11} {group.Count()}");
        }

        Console.WriteLine("Writing to Neo4j...");
        await Neo4jWriter.WriteAsync(driver, result.Nodes, result.Edges);
        Console.WriteLine("Done.");
    }
}
