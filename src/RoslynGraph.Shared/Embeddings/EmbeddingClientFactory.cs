namespace RoslynGraph.Shared.Embeddings;

public static class EmbeddingClientFactory
{
    public static IEmbeddingClient Create()
    {
        var baseUrl = Environment.GetEnvironmentVariable("ROSLYNGRAPH_EMBEDDING_BASE_URL")
            ?? "https://api.openai.com/v1/";
        var apiKey = Environment.GetEnvironmentVariable("ROSLYNGRAPH_EMBEDDING_API_KEY")
            ?? throw new InvalidOperationException("ROSLYNGRAPH_EMBEDDING_API_KEY environment variable is not set.");
        var model = Environment.GetEnvironmentVariable("ROSLYNGRAPH_EMBEDDING_MODEL")
            ?? "text-embedding-3-small";
        var dimensions = int.TryParse(Environment.GetEnvironmentVariable("ROSLYNGRAPH_EMBEDDING_DIMENSIONS"), out var parsed)
            ? parsed
            : 1536; // text-embedding-3-small's native output size.

        var httpClient = new HttpClient { BaseAddress = new Uri(baseUrl) };
        return new OpenAiEmbeddingClient(httpClient, apiKey, model, dimensions);
    }
}
