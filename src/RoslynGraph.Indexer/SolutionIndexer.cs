using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.MSBuild;
using Neo4j.Driver;

namespace RoslynGraph.Indexer;

/// <summary>
/// Deliberately kept out of Program.cs: MSBuildLocator.RegisterDefaults() must run
/// before any method that references MSBuild/Workspace types is JIT-compiled, and
/// Program.cs's top-level statements form Main() itself. Referencing
/// MSBuildWorkspace here instead means Main only calls RegisterDefaults() and then
/// this method — never touches the types directly.
/// </summary>
internal static class SolutionIndexer
{
    /// <param name="driver">Null = dry run: print edges instead of writing them.</param>
    /// <param name="allowErrors">Index even if the solution has compile errors.</param>
    /// <returns>Process exit code.</returns>
    public static async Task<int> RunAsync(IDriver? driver, string solutionPathArg, bool allowErrors)
    {
        var solutionPath = Path.GetFullPath(solutionPathArg);
        if (!File.Exists(solutionPath))
        {
            Console.Error.WriteLine($"Solution file not found: {solutionPath}");
            return 1;
        }

        using var workspace = MSBuildWorkspace.Create();
        workspace.WorkspaceFailed += (_, e) =>
            Console.Error.WriteLine($"[workspace:{e.Diagnostic.Kind}] {e.Diagnostic.Message}");

        Console.WriteLine($"Loading solution: {solutionPath}");
        var solution = await workspace.OpenSolutionAsync(solutionPath);
        Console.WriteLine($"Loaded {solution.Projects.Count()} project(s).");

        var repoRoot = Path.GetDirectoryName(solutionPath)!;
        var result = await GraphBuilder.BuildAsync(solution, repoRoot);

        // A compile error means some symbols didn't resolve, so the graph would be
        // quietly wrong (missing CALLS, fake external nodes). Refuse by default.
        if (result.SourceErrorCount > 0 && !allowErrors)
        {
            Console.Error.WriteLine(
                $"Aborting: {result.SourceErrorCount} compile error(s) in source files (see [compile] above). " +
                "Usually unrestored packages — run `dotnet restore` on the solution. " +
                "Pass --allow-errors to index anyway.");
            return 2;
        }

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

        if (driver is null)
        {
            foreach (var edge in result.Edges.OrderBy(e => e.Type).ThenBy(e => e.FromId).ThenBy(e => e.StartLine))
            {
                var where = edge.File is null ? string.Empty : $"  @ {edge.File}:{edge.StartLine + 1}";
                Console.WriteLine($"{edge.Type,-11} {edge.FromId} -> {edge.ToId}{where}");
            }

            // Neo4jWriter MATCHes both endpoints, so an edge to an id with no node is
            // silently dropped on write — surface those here instead.
            var nodeIds = result.Nodes.Select(n => n.Id).ToHashSet();
            var dangling = result.Edges.Where(e => !nodeIds.Contains(e.FromId) || !nodeIds.Contains(e.ToId)).ToList();
            foreach (var edge in dangling)
            {
                Console.WriteLine($"DANGLING    {edge.Type} {edge.FromId} -> {edge.ToId}");
            }

            Console.WriteLine($"Dry run: nothing written to Neo4j ({dangling.Count} dangling edge(s)).");
            return 0;
        }

        Console.WriteLine("Writing to Neo4j...");
        await Neo4jWriter.WriteAsync(driver, result.Nodes, result.Edges);
        Console.WriteLine("Done.");
        return 0;
    }
}
