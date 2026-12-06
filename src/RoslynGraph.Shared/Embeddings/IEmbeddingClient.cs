namespace RoslynGraph.Shared.Embeddings;

/// <summary>
/// Abstraction over an embedding model provider, so callers (indexer, MCP
/// server) don't depend on a specific vendor. Dimensions is fixed per
/// implementation instance — the Neo4j vector index is created against that
/// exact length (see Neo4jSchema.EnsureEmbeddingIndexAsync), so switching to a
/// client with a different Dimensions value means dropping and rebuilding the
/// index and re-embedding every node, not just swapping the client.
/// </summary>
public interface IEmbeddingClient
{
    string ModelName { get; }
    int Dimensions { get; }

    Task<float[]> EmbedAsync(string text, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<float[]>> EmbedBatchAsync(
        IReadOnlyList<string> texts, CancellationToken cancellationToken = default);
}
