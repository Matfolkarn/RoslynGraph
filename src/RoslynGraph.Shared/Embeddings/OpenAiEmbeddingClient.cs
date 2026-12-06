using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Serialization;

namespace RoslynGraph.Shared.Embeddings;

/// <summary>
/// Targets the OpenAI /v1/embeddings wire format — works against the real
/// OpenAI API and against any OpenAI-compatible endpoint (Azure OpenAI's
/// compatibility mode, Ollama, LM Studio, etc.) by pointing BaseAddress
/// elsewhere. This is the one concrete adapter behind IEmbeddingClient; a
/// different provider with an incompatible wire format gets its own
/// implementation rather than branches in this one.
/// </summary>
public sealed class OpenAiEmbeddingClient : IEmbeddingClient
{
    // Provider-side cap on inputs per request; kept well under OpenAI's 2048
    // to leave headroom for large summaries pushing token limits first.
    private const int MaxBatchSize = 100;

    private readonly HttpClient _httpClient;

    public string ModelName { get; }
    public int Dimensions { get; }

    public OpenAiEmbeddingClient(HttpClient httpClient, string apiKey, string modelName, int dimensions)
    {
        _httpClient = httpClient;
        _httpClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        ModelName = modelName;
        Dimensions = dimensions;
    }

    public async Task<float[]> EmbedAsync(string text, CancellationToken cancellationToken = default)
    {
        var result = await EmbedBatchAsync([text], cancellationToken);
        return result[0];
    }

    public async Task<IReadOnlyList<float[]>> EmbedBatchAsync(
        IReadOnlyList<string> texts, CancellationToken cancellationToken = default)
    {
        var results = new float[texts.Count][];

        for (var offset = 0; offset < texts.Count; offset += MaxBatchSize)
        {
            var batch = texts.Skip(offset).Take(MaxBatchSize).ToList();
            var request = new EmbeddingRequest(ModelName, batch, Dimensions);

            using var response = await _httpClient.PostAsJsonAsync("embeddings", request, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                var body = await response.Content.ReadAsStringAsync(cancellationToken);
                throw new HttpRequestException(
                    $"Embedding request failed ({(int)response.StatusCode} {response.StatusCode}): {body}");
            }

            var parsed = await response.Content.ReadFromJsonAsync<EmbeddingResponse>(cancellationToken)
                ?? throw new HttpRequestException("Embedding response body was empty.");

            foreach (var item in parsed.Data)
            {
                if (item.Embedding.Length != Dimensions)
                {
                    throw new InvalidOperationException(
                        $"Embedding model '{ModelName}' returned a {item.Embedding.Length}-dimension vector, " +
                        $"expected {Dimensions} (client was constructed with a mismatched Dimensions value).");
                }

                results[offset + item.Index] = item.Embedding;
            }
        }

        return results;
    }

    private sealed record EmbeddingRequest(
        [property: JsonPropertyName("model")] string Model,
        [property: JsonPropertyName("input")] IReadOnlyList<string> Input,
        [property: JsonPropertyName("dimensions")] int Dimensions);

    private sealed record EmbeddingResponse(
        [property: JsonPropertyName("data")] IReadOnlyList<EmbeddingDatum> Data);

    private sealed record EmbeddingDatum(
        [property: JsonPropertyName("embedding")] float[] Embedding,
        [property: JsonPropertyName("index")] int Index);
}
