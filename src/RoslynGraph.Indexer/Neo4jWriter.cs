using Neo4j.Driver;
using RoslynGraph.Shared;

namespace RoslynGraph.Indexer;

/// <summary>
/// Write stage from parser.md: MERGE on CodeUnit.id (not CREATE), batched via
/// UNWIND. Node labels vary by kind (:CodeUnit:Type, :CodeUnit:Method, ...) and
/// Cypher can't parameterize a label, so nodes are grouped by kind and the label
/// is interpolated into the query text — safe here because `kind` only ever comes
/// from the fixed set below, never from arbitrary/external input.
///
/// CALLS/REFERENCES are deliberately not deduped to one edge per (from, to) pair
/// (a method called from 5 places gets 5 edges) — the MERGE pattern for those
/// includes file/startLine so distinct call sites don't collapse into one
/// relationship, while re-running the indexer on an unchanged call site still
/// MERGEs onto the same edge instead of duplicating it. The structural edge types
/// (CONTAINS/INHERITS/IMPLEMENTS/OVERRIDES) are inherently one per pair, so their
/// MERGE pattern has no extra properties.
/// </summary>
internal static class Neo4jWriter
{
    private const int BatchSize = 500;

    private static readonly HashSet<string> ValidNodeKinds =
        ["Project", "Type", "Method", "Property", "Field", "Event"];

    private static readonly HashSet<string> LocatedEdgeTypes = ["CALLS", "REFERENCES"];

    private static readonly HashSet<string> StructuralEdgeTypes =
        ["CONTAINS", "INHERITS", "IMPLEMENTS", "OVERRIDES"];

    public static async Task WriteAsync(IDriver driver, IReadOnlyList<CodeUnitNode> nodes, IReadOnlyList<CodeUnitEdge> edges)
    {
        await using var session = driver.AsyncSession();

        // Nodes before edges: edge MATCH clauses assume every id already exists.
        foreach (var group in nodes.GroupBy(n => n.Kind))
        {
            if (!ValidNodeKinds.Contains(group.Key))
            {
                throw new InvalidOperationException($"Unknown node kind '{group.Key}'.");
            }

            foreach (var batch in Chunk(group.ToList(), BatchSize))
            {
                var query = $$"""
                    UNWIND $rows AS row
                    MERGE (n:CodeUnit:{{group.Key}} {id: row.id})
                    SET n.name = row.name,
                        n.kind = row.kind,
                        n.language = row.language,
                        n.external = row.external,
                        n.accessibility = row.accessibility,
                        n.file = row.file,
                        n.startLine = row.startLine,
                        n.endLine = row.endLine,
                        n.locationFiles = row.locationFiles,
                        n.locationStartLines = row.locationStartLines,
                        n.locationEndLines = row.locationEndLines
                    SET n += row.extra
                    """;
                await RunAsync(session, query, batch.Select(ToRow).ToList());
            }
        }

        foreach (var group in edges.GroupBy(e => e.Type))
        {
            var isLocated = LocatedEdgeTypes.Contains(group.Key);
            if (!isLocated && !StructuralEdgeTypes.Contains(group.Key))
            {
                throw new InvalidOperationException($"Unknown edge type '{group.Key}'.");
            }

            var relPattern = isLocated
                ? $"[r:{group.Key} {{file: row.file, startLine: row.startLine}}]"
                : $"[r:{group.Key}]";

            foreach (var batch in Chunk(group.ToList(), BatchSize))
            {
                var query = $$"""
                    UNWIND $rows AS row
                    MATCH (from:CodeUnit {id: row.fromId})
                    MATCH (to:CodeUnit {id: row.toId})
                    MERGE (from)-{{relPattern}}->(to)
                    """;
                await RunAsync(session, query, batch.Select(ToRow).ToList());
            }
        }
    }

    private static async Task RunAsync(IAsyncSession session, string query, List<Dictionary<string, object?>> rows)
    {
        await session.ExecuteWriteAsync(async tx =>
        {
            var cursor = await tx.RunAsync(query, new Dictionary<string, object?> { ["rows"] = rows });
            await cursor.ConsumeAsync();
        });
    }

    private static Dictionary<string, object?> ToRow(CodeUnitNode node) => new()
    {
        ["id"] = node.Id,
        ["name"] = node.Name,
        ["kind"] = node.Kind,
        ["language"] = string.IsNullOrEmpty(node.Language) ? null : node.Language,
        ["external"] = node.External,
        ["accessibility"] = node.Accessibility,
        ["file"] = node.File,
        ["startLine"] = node.StartLine,
        ["endLine"] = node.EndLine,
        // Neo4j properties can only be a primitive or an array of one primitive
        // type — never a list of maps — so a partial's multiple declaring
        // locations become three index-aligned parallel arrays instead of the
        // single list-of-{file,startLine,endLine} parser.md describes.
        ["locationFiles"] = node.Locations?.Select(l => l.File).ToList(),
        ["locationStartLines"] = node.Locations?.Select(l => (object?)l.StartLine).ToList(),
        ["locationEndLines"] = node.Locations?.Select(l => (object?)l.EndLine).ToList(),
        ["extra"] = node.ExtraProperties.ToDictionary(kv => kv.Key, kv => (object?)kv.Value),
    };

    private static Dictionary<string, object?> ToRow(CodeUnitEdge edge) => new()
    {
        ["fromId"] = edge.FromId,
        ["toId"] = edge.ToId,
        ["file"] = edge.File,
        ["startLine"] = edge.StartLine,
    };

    private static IEnumerable<List<T>> Chunk<T>(List<T> source, int size)
    {
        for (var i = 0; i < source.Count; i += size)
        {
            yield return source.GetRange(i, Math.Min(size, source.Count - i));
        }
    }
}
