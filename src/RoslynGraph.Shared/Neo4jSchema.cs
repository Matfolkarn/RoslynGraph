using Neo4j.Driver;

namespace RoslynGraph.Shared;

/// <summary>
/// Constraints/indexes backing the `parser.md` node/edge schema. Statements are
/// idempotent (`IF NOT EXISTS`) so this can run on every indexer invocation, not
/// just the first one.
/// </summary>
public static class Neo4jSchema
{
    private static readonly string[] Statements =
    [
        // Backs the `MERGE ... ON CodeUnit.id` write pattern in parser.md — without
        // this, every MERGE degrades to a full label scan.
        "CREATE CONSTRAINT codeunit_id_unique IF NOT EXISTS FOR (n:CodeUnit) REQUIRE n.id IS UNIQUE",

        // Supports v2 MCP tools (search_symbol, filtering by kind) ahead of time.
        "CREATE INDEX codeunit_name IF NOT EXISTS FOR (n:CodeUnit) ON (n.name)",
        "CREATE INDEX codeunit_kind IF NOT EXISTS FOR (n:CodeUnit) ON (n.kind)",
    ];

    public static async Task EnsureAsync(IDriver driver)
    {
        await using var session = driver.AsyncSession();
        foreach (var statement in Statements)
        {
            await session.ExecuteWriteAsync(async tx =>
            {
                var cursor = await tx.RunAsync(statement);
                await cursor.ConsumeAsync();
            });
        }
    }

    /// <summary>
    /// Separate from EnsureAsync deliberately: unlike the constraint/indexes above,
    /// this one is parameterized by the dimension of whatever IEmbeddingClient is
    /// actually configured (see EmbeddingClientFactory), and nothing writes
    /// CodeUnit.embedding yet (v3 summary-generation pass — see DESIGN.md — isn't
    /// built). Call this only once that dimension is known. Verified live against
    /// Neo4j 5.26 Community: CREATE VECTOR INDEX is supported there (unlike
    /// CREATE DATABASE / NODE KEY, which need Enterprise), and a plain float array
    /// node property round-trips fine.
    /// </summary>
    private static readonly HashSet<string> ValidSimilarityFunctions = ["cosine", "euclidean"];

    public static async Task EnsureEmbeddingIndexAsync(
        IDriver driver, int dimensions, string similarityFunction = "cosine")
    {
        if (!ValidSimilarityFunctions.Contains(similarityFunction))
        {
            throw new ArgumentException(
                $"Unsupported similarity function '{similarityFunction}'.", nameof(similarityFunction));
        }

        await using var session = driver.AsyncSession();
        // Cypher's CREATE INDEX doesn't accept parameters in place of the
        // OPTIONS map, so dimensions/similarityFunction still have to be
        // interpolated — safe here because both are validated/typed above
        // (an int, and a value drawn from ValidSimilarityFunctions), not
        // caller-supplied Cypher text.
        var statement =
            "CREATE VECTOR INDEX codeunit_embedding IF NOT EXISTS " +
            "FOR (n:CodeUnit) ON (n.embedding) " +
            "OPTIONS {indexConfig: {" +
            $"`vector.dimensions`: {dimensions}, " +
            $"`vector.similarity_function`: '{similarityFunction}'" +
            "}}";
        await session.ExecuteWriteAsync(async tx =>
        {
            var cursor = await tx.RunAsync(statement);
            await cursor.ConsumeAsync();
        });
    }
}
