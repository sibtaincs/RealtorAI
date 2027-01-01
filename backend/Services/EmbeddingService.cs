using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Net.Http.Headers;

namespace RealEstateAI.Api.Services;

/// <summary>Bound from the "Ai:Embedding" configuration section (M2 RAG).</summary>
public sealed class EmbeddingOptions
{
    /// <summary>OpenAI-compatible embeddings endpoint. Ollama serves this at /v1/embeddings.</summary>
    public string Endpoint { get; set; } = "http://localhost:11434/v1/embeddings";

    /// <summary>Embedding model name. nomic-embed-text returns 768 dimensions.</summary>
    public string Model { get; set; } = "nomic-embed-text";

    /// <summary>Expected dimension count, used to size the local fallback vectors.</summary>
    public int Dimensions { get; set; } = 768;

    /// <summary>Texts per request. Ollama handles small batches comfortably.</summary>
    public int BatchSize { get; set; } = 16;

    /// <summary>Seconds to wait for the embeddings endpoint before falling back.</summary>
    public int TimeoutSeconds { get; set; } = 30;
}

public interface IEmbeddingService
{
    /// <summary>
    /// Identifies which embedder produced a vector. Vectors from different models are not
    /// comparable, so RagChunk stores this and retrieval only scores chunks that match the
    /// embedder currently in use.
    /// </summary>
    string ModelName { get; }

    int Dimensions { get; }

    /// <summary>True when the last attempt fell back to the local hashing embedder.</summary>
    bool LastCallDegraded { get; }

    Task<float[]> EmbedAsync(string text, CancellationToken ct = default);

    /// <summary>
    /// Embeds many texts, returning one vector per input in the same order. All vectors in
    /// one call come from the same embedder: a provider failure degrades the whole batch to
    /// the local hashing embedder rather than mixing two incomparable vector spaces.
    /// </summary>
    Task<IReadOnlyList<float[]>> EmbedBatchAsync(IReadOnlyList<string> texts, CancellationToken ct = default);
}

/// <summary>
/// Turns text into unit-length vectors for the RAG index (M2).
///
/// Follows the same degrade-locally rule as AiService: with no Ai:ApiKey, with the budget
/// kill switch on, or with the endpoint unreachable, it returns deterministic hashed
/// vectors instead of throwing, so indexing and retrieval keep working offline and in CI.
/// Those vectors carry the model name "local-hash-v1" so they are never scored against
/// real embeddings.
///
/// Every provider call records an AiUsageRecord through AiBudgetService, which puts
/// embedding spend in the same monthly ceiling and cost log as chat completions.
/// </summary>
public class EmbeddingService : IEmbeddingService
{
    /// <summary>Model name stamped on vectors from the offline fallback.</summary>
    public const string LocalModelName = "local-hash-v1";

    private readonly HttpClient _http;
    private readonly IAiBudgetService _budget;
    private readonly EmbeddingOptions _options;
    private readonly ILogger<EmbeddingService> _logger;
    private readonly string _apiKey;

    private bool _degraded;

    public EmbeddingService(
        HttpClient http,
        IAiBudgetService budget,
        EmbeddingOptions options,
        IConfiguration config,
        ILogger<EmbeddingService> logger)
    {
        _http = http;
        _budget = budget;
        _options = options;
        _logger = logger;
        _apiKey = config["Ai:ApiKey"] ?? string.Empty;

        _http.Timeout = TimeSpan.FromSeconds(Math.Max(1, _options.TimeoutSeconds));
    }

    public string ModelName => string.IsNullOrWhiteSpace(_apiKey) ? LocalModelName : _options.Model;

    public int Dimensions => Math.Max(1, _options.Dimensions);

    public bool LastCallDegraded => _degraded;

    public async Task<float[]> EmbedAsync(string text, CancellationToken ct = default)
    {
        var result = await EmbedBatchAsync(new[] { text }, ct);
        return result.Count > 0 ? result[0] : LocalEmbed(text);
    }

    public async Task<IReadOnlyList<float[]>> EmbedBatchAsync(
        IReadOnlyList<string> texts,
        CancellationToken ct = default)
    {
        _degraded = false;

        if (texts.Count == 0) return Array.Empty<float[]>();

        // No key means no provider at all, exactly as in AiService: go straight to local.
        if (string.IsNullOrWhiteSpace(_apiKey))
        {
            _degraded = true;
            return texts.Select(t => LocalEmbed(t)).ToArray();
        }

        // The kill switch and monthly ceilings gate embeddings too, so a runaway reindex
        // cannot quietly spend the month's budget.
        if (!await _budget.CanCallModelAsync())
        {
            _degraded = true;
            return texts.Select(t => LocalEmbed(t)).ToArray();
        }

        var vectors = new List<float[]>(texts.Count);

        for (var offset = 0; offset < texts.Count; offset += Math.Max(1, _options.BatchSize))
        {
            var slice = texts.Skip(offset).Take(Math.Max(1, _options.BatchSize)).ToArray();
            var embedded = await CallProviderAsync(slice, ct);

            if (embedded is null)
            {
                // One failed slice degrades the entire call. Returning a mix of provider and
                // hashed vectors would put two incomparable vector spaces in one index, and
                // every later similarity score against them would be meaningless.
                _degraded = true;
                return texts.Select(t => LocalEmbed(t)).ToArray();
            }

            vectors.AddRange(embedded);
        }

        return vectors;
    }

    /// <summary>
    /// Posts one batch to the OpenAI-compatible embeddings endpoint. Returns null on any
    /// failure, which is the caller's signal to degrade; it never throws.
    /// </summary>
    private async Task<IReadOnlyList<float[]>?> CallProviderAsync(
        IReadOnlyList<string> slice,
        CancellationToken ct)
    {
        try
        {
            var body = new { model = _options.Model, input = slice };

            using var request = new HttpRequestMessage(HttpMethod.Post, _options.Endpoint);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _apiKey);
            request.Content = new StringContent(
                JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");

            using var response = await _http.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning(
                    "Embeddings endpoint returned {Status}; using the local hashing embedder",
                    (int)response.StatusCode);
                await RecordAsync(0, succeeded: false);
                return null;
            }

            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));

            if (!doc.RootElement.TryGetProperty("data", out var data) ||
                data.ValueKind != JsonValueKind.Array)
            {
                await RecordAsync(0, succeeded: false);
                return null;
            }

            var vectors = new List<float[]>(slice.Count);
            foreach (var item in data.EnumerateArray())
            {
                if (!item.TryGetProperty("embedding", out var embedding) ||
                    embedding.ValueKind != JsonValueKind.Array)
                {
                    await RecordAsync(0, succeeded: false);
                    return null;
                }

                var vector = new float[embedding.GetArrayLength()];
                var i = 0;
                foreach (var component in embedding.EnumerateArray())
                    vector[i++] = (float)component.GetDouble();

                vectors.Add(Normalize(vector));
            }

            // A short batch would silently misalign vectors with their source chunks.
            if (vectors.Count != slice.Count)
            {
                _logger.LogWarning(
                    "Embeddings endpoint returned {Got} vectors for {Want} inputs", vectors.Count, slice.Count);
                await RecordAsync(0, succeeded: false);
                return null;
            }

            var promptTokens = 0;
            if (doc.RootElement.TryGetProperty("usage", out var usage) &&
                usage.TryGetProperty("prompt_tokens", out var p) && p.TryGetInt32(out var pv))
            {
                promptTokens = pv;
            }
            else
            {
                // Ollama omits usage. Estimate so embedding spend is not invisible.
                promptTokens = slice.Sum(EstimateTokens);
            }

            await RecordAsync(promptTokens, succeeded: true);
            return vectors;
        }
        catch (Exception ex)
        {
            // Includes a refused connection, which is the normal case when Ollama is not
            // running, and the cancellation-as-timeout case.
            _logger.LogWarning(ex, "Embeddings call failed; using the local hashing embedder");
            await RecordAsync(0, succeeded: false);
            return null;
        }
    }

    private async Task RecordAsync(int promptTokens, bool succeeded)
    {
        try
        {
            // Embeddings have no completion half, so the completion count is always zero.
            await _budget.RecordAsync(_options.Model, promptTokens, 0, succeeded);
        }
        catch (Exception ex)
        {
            // Metering must never replace the caller's vectors.
            _logger.LogError(ex, "Could not record embedding usage");
        }
    }

    /// <summary>Rough token estimate: ~4 characters per token, as used for context caps.</summary>
    public static int EstimateTokens(string text) =>
        string.IsNullOrEmpty(text) ? 0 : Math.Max(1, text.Length / 4);

    /// <summary>
    /// Deterministic offline embedding: hashes word unigrams and bigrams into a fixed number
    /// of buckets, so repeated words and shared phrases make vectors converge. Quality is
    /// close to keyword matching, which is why these vectors are stamped with
    /// <see cref="LocalModelName"/> and never mixed with provider vectors.
    /// </summary>
    public float[] LocalEmbed(string text) => LocalEmbed(text, Dimensions);

    internal static float[] LocalEmbed(string text, int dimensions)
    {
        var vector = new float[Math.Max(1, dimensions)];
        if (string.IsNullOrWhiteSpace(text)) return vector;

        var words = text
            .ToLowerInvariant()
            .Split(
                new[] { ' ', '\t', '\n', '\r', '.', ',', ';', ':', '!', '?', '"', '\'', '(', ')', '[', ']', '/', '|', '-' },
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToArray();

        foreach (var word in words)
            vector[Bucket(word, vector.Length)] += 1f;

        for (var i = 1; i < words.Length; i++)
            vector[Bucket(words[i - 1] + " " + words[i], vector.Length)] += 0.5f;

        return Normalize(vector);
    }

    /// <summary>
    /// Stable bucket index. SHA-256 rather than string.GetHashCode, which is randomised per
    /// process and would make stored vectors disagree with query vectors after a restart.
    /// </summary>
    private static int Bucket(string token, int dimensions)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(token));
        var value = BitConverter.ToUInt32(hash, 0);
        return (int)(value % (uint)dimensions);
    }

    /// <summary>
    /// Scales a vector to unit length so similarity is a plain dot product. A zero vector is
    /// returned unchanged; retrieval treats it as matching nothing.
    /// </summary>
    internal static float[] Normalize(float[] vector)
    {
        double sum = 0;
        foreach (var component in vector) sum += component * component;

        if (sum <= 0) return vector;

        var magnitude = (float)Math.Sqrt(sum);
        for (var i = 0; i < vector.Length; i++) vector[i] /= magnitude;

        return vector;
    }
}
