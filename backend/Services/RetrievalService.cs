using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using RealEstateAI.Api.Data;
using RealEstateAI.Api.Models;

namespace RealEstateAI.Api.Services;

/// <summary>One passage selected by retrieval, with the score that selected it.</summary>
public sealed record RetrievedPassage(
    int ChunkId,
    string SourceKind,
    int SourceId,
    string Title,
    string Text,
    int TokenCount,
    double Score,
    double VectorScore,
    double LexicalScore);

/// <summary>
/// The result of one retrieval: the chosen passages, the block of text to paste into the
/// prompt, and whether scoring ran on the offline hashing embedder.
/// </summary>
public sealed record RagContext(
    IReadOnlyList<RetrievedPassage> Passages,
    string ContextText,
    bool Degraded)
{
    public bool HasPassages => Passages.Count > 0;

    public static readonly RagContext Empty =
        new(Array.Empty<RetrievedPassage>(), string.Empty, false);
}

public interface IRetrievalService
{
    /// <summary>True when Ai:Rag:Enabled is set; false sends callers back to their old context.</summary>
    bool Enabled { get; }

    /// <summary>
    /// Finds the passages most relevant to a query. Never throws: an unreachable embedder,
    /// an empty index or a database failure all return <see cref="RagContext.Empty"/>, and
    /// the caller then answers exactly as it did before RAG existed.
    /// </summary>
    Task<RagContext> RetrieveAsync(string query, int? topK = null, CancellationToken ct = default);

    /// <summary>Drops the cached chunk snapshot, so the next retrieval re-reads the table.</summary>
    void InvalidateCache();
}

/// <summary>
/// Reads the RAG index built by <see cref="RagIndexer"/> and picks the passages for a query (M2).
///
/// Scoring is hybrid: cosine similarity between the query vector and the chunk vector, plus a
/// lexical overlap term. The lexical half matters for two reasons — it rescues chunks stored
/// text-only because the embedder was down, and it keeps exact tokens that embeddings blur
/// (a society name, "Bahria Town Phase 7", a plot number) from being outscored by passages
/// that are merely on topic.
///
/// Vectors from different embedders are not comparable, so a chunk only contributes a vector
/// score when its EmbeddingModel matches whatever embedder produced the query vector; when
/// the two disagree the chunk is scored lexically instead of being thrown away.
///
/// The whole table is cached in memory for a minute and cosine runs in C#. The corpus is
/// hundreds of chunks, so this is far cheaper than a vector extension; when it stops being
/// small, pgvector replaces the body of ScoreAll and nothing outside this file changes.
/// </summary>
public class RetrievalService : IRetrievalService
{
    private const string CacheKey = "rag:chunks:v1";
    private static readonly TimeSpan CacheTtl = TimeSpan.FromMinutes(1);

    /// <summary>
    /// Weight of the vector half of the score. The lexical half gets the remainder. Vector
    /// similarity carries the meaning of the question; lexical pins the proper nouns.
    /// </summary>
    private const double VectorWeight = 0.75;

    private static readonly char[] WordSeparators =
    {
        ' ', '\t', '\n', '\r', '.', ',', ';', ':', '!', '?', '"', '\'',
        '(', ')', '[', ']', '/', '|', '-', '_'
    };

    /// <summary>
    /// Words too common in this domain to signal anything. Everything a visitor asks is
    /// about a property in a city for a price, so those tokens match every chunk equally.
    /// </summary>
    private static readonly HashSet<string> StopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "the", "and", "for", "are", "with", "that", "this", "from", "have", "has", "can",
        "you", "your", "what", "which", "where", "when", "how", "why", "who", "about",
        "any", "all", "some", "there", "their", "they", "them", "its", "it's", "was",
        "were", "will", "would", "should", "could", "near", "want", "need", "looking",
        "please", "tell", "show", "give", "find", "best", "good", "property", "properties"
    };

    private readonly AppDbContext _db;
    private readonly IEmbeddingService _embeddings;
    private readonly IMemoryCache _cache;
    private readonly RagOptions _options;
    private readonly ILogger<RetrievalService> _logger;

    public RetrievalService(
        AppDbContext db,
        IEmbeddingService embeddings,
        IMemoryCache cache,
        RagOptions options,
        ILogger<RetrievalService> logger)
    {
        _db = db;
        _embeddings = embeddings;
        _cache = cache;
        _options = options;
        _logger = logger;
    }

    public bool Enabled => _options.Enabled;

    public void InvalidateCache() => _cache.Remove(CacheKey);

    public async Task<RagContext> RetrieveAsync(
        string query,
        int? topK = null,
        CancellationToken ct = default)
    {
        if (!_options.Enabled || string.IsNullOrWhiteSpace(query)) return RagContext.Empty;

        try
        {
            var chunks = await GetChunksAsync(ct);
            if (chunks.Count == 0) return RagContext.Empty;

            // Embedding the query is the only outbound call retrieval makes, and it is
            // already budget-gated: a tripped kill switch returns a hashed vector, which
            // scores against hashed chunks and otherwise leaves lexical matching in charge.
            var queryVector = await _embeddings.EmbedAsync(query, ct);
            var degraded = _embeddings.LastCallDegraded;
            var queryModel = degraded ? EmbeddingService.LocalModelName : _embeddings.ModelName;

            var queryTerms = Tokenize(query);

            var scored = ScoreAll(chunks, queryVector, queryModel, queryTerms);

            var wanted = Math.Max(1, topK ?? _options.TopK);

            var selected = scored
                .Where(p => p.Score >= _options.MinScore)
                .OrderByDescending(p => p.Score)
                .ThenBy(p => p.ChunkId)
                .Take(wanted)
                .ToList();

            if (selected.Count == 0) return RagContext.Empty;

            var capped = CapToBudget(selected, _options.MaxContextTokens);
            if (capped.Count == 0) return RagContext.Empty;

            return new RagContext(capped, BuildContextText(capped), degraded);
        }
        catch (Exception ex)
        {
            // Retrieval is an enhancement. A failure here must never cost the user an answer.
            _logger.LogWarning(ex, "RAG retrieval failed; answering without retrieved context");
            return RagContext.Empty;
        }
    }

    /// <summary>
    /// The chunk table, cached for a minute. RagIndexer runs at startup and rarely after, so
    /// a short TTL keeps a reindex visible without re-reading every vector on every question.
    /// </summary>
    private async Task<IReadOnlyList<RagChunk>> GetChunksAsync(CancellationToken ct)
    {
        if (_cache.TryGetValue(CacheKey, out IReadOnlyList<RagChunk>? cached) && cached is not null)
            return cached;

        var chunks = await _db.RagChunks.AsNoTracking().ToListAsync(ct);

        _cache.Set(CacheKey, (IReadOnlyList<RagChunk>)chunks, CacheTtl);
        return chunks;
    }

    private static List<RetrievedPassage> ScoreAll(
        IReadOnlyList<RagChunk> chunks,
        float[] queryVector,
        string queryModel,
        IReadOnlyCollection<string> queryTerms)
    {
        var results = new List<RetrievedPassage>(chunks.Count);

        foreach (var chunk in chunks)
        {
            // Only vectors from the same embedder live in the same space; mixing them would
            // produce confident-looking scores that mean nothing.
            var comparable =
                chunk.Embedding.Length == queryVector.Length &&
                chunk.Embedding.Length > 0 &&
                string.Equals(chunk.EmbeddingModel, queryModel, StringComparison.OrdinalIgnoreCase);

            var vectorScore = comparable ? Dot(queryVector, chunk.Embedding) : 0d;
            var lexicalScore = Lexical(chunk.Text, chunk.Title, queryTerms);

            // With no comparable vector the lexical score is the whole signal, so it is not
            // scaled down; otherwise a text-only chunk could never clear MinScore.
            var score = comparable
                ? (VectorWeight * vectorScore) + ((1 - VectorWeight) * lexicalScore)
                : lexicalScore;

            if (score <= 0) continue;

            results.Add(new RetrievedPassage(
                chunk.Id, chunk.SourceKind, chunk.SourceId, chunk.Title, chunk.Text,
                chunk.TokenCount, score, vectorScore, lexicalScore));
        }

        return results;
    }

    /// <summary>
    /// Both vectors are unit length by the time they are stored, so cosine similarity is the
    /// dot product. Negative similarity is clamped away: it means "unrelated", not "opposite".
    /// </summary>
    private static double Dot(float[] a, float[] b)
    {
        double sum = 0;
        for (var i = 0; i < a.Length; i++) sum += a[i] * b[i];
        return Math.Clamp(sum, 0d, 1d);
    }

    /// <summary>
    /// Fraction of the query's meaningful terms that appear in the passage, with a title hit
    /// worth more than a body hit: a chunk titled "DHA Phase 6, Lahore — area guide" is a
    /// better answer about DHA Phase 6 than a listing that merely mentions it in passing.
    /// </summary>
    private static double Lexical(string text, string title, IReadOnlyCollection<string> queryTerms)
    {
        if (queryTerms.Count == 0) return 0;

        var haystack = text.ToLowerInvariant();
        var titleHaystack = title.ToLowerInvariant();

        double hits = 0;
        foreach (var term in queryTerms)
        {
            if (titleHaystack.Contains(term, StringComparison.Ordinal)) hits += 1.0;
            else if (haystack.Contains(term, StringComparison.Ordinal)) hits += 0.6;
        }

        return Math.Clamp(hits / queryTerms.Count, 0d, 1d);
    }

    /// <summary>Distinct, lowercase, meaningful words of three characters or more.</summary>
    private static IReadOnlyCollection<string> Tokenize(string text) =>
        text.ToLowerInvariant()
            .Split(WordSeparators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(w => w.Length >= 3 && !StopWords.Contains(w))
            .Distinct(StringComparer.Ordinal)
            .ToArray();

    /// <summary>
    /// Takes passages in score order until the token budget is spent. A passage that does not
    /// fit is skipped rather than ending the loop, so one long listing cannot hide the three
    /// short area guides behind it; and the best passage is always kept, even oversized,
    /// because returning nothing is worse than returning one long answer.
    /// </summary>
    private static List<RetrievedPassage> CapToBudget(
        IReadOnlyList<RetrievedPassage> passages,
        int maxTokens)
    {
        var budget = Math.Max(1, maxTokens);
        var kept = new List<RetrievedPassage>(passages.Count);
        var used = 0;

        foreach (var passage in passages)
        {
            var cost = passage.TokenCount > 0
                ? passage.TokenCount
                : EmbeddingService.EstimateTokens(passage.Text);

            if (kept.Count == 0)
            {
                kept.Add(passage);
                used += cost;
                continue;
            }

            if (used + cost > budget) continue;

            kept.Add(passage);
            used += cost;
        }

        return kept;
    }

    /// <summary>
    /// Numbers the passages so the model can cite them as [1], [2]. The numbering is the
    /// contract with the prompt: the same order is what the caller shows the user as sources.
    /// </summary>
    private static string BuildContextText(IReadOnlyList<RetrievedPassage> passages) =>
        string.Join("\n\n", passages.Select((p, i) => $"[{i + 1}] {p.Title}\n{p.Text}"));
}
