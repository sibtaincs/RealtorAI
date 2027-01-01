using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RealEstateAI.Api.Data;
using RealEstateAI.Api.Models;

namespace RealEstateAI.Api.Services;

/// <summary>Bound from the "Ai:Rag" configuration section (M2).</summary>
public sealed class RagOptions
{
    /// <summary>False leaves the index untouched and sends retrieval back to the old behaviour.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Rebuild the index when the API starts.</summary>
    public bool ReindexOnStartup { get; set; } = true;

    /// <summary>Target size of one chunk, in estimated tokens.</summary>
    public int ChunkTokens { get; set; } = 400;

    /// <summary>Tokens repeated from the previous chunk, so a sentence split across two chunks still matches.</summary>
    public int ChunkOverlapTokens { get; set; } = 50;

    /// <summary>Chunks returned by one retrieval.</summary>
    public int TopK { get; set; } = 6;

    /// <summary>Hard ceiling on the assembled context handed to the model.</summary>
    public int MaxContextTokens { get; set; } = 2000;

    /// <summary>Minimum similarity for a chunk to be used at all, 0–1.</summary>
    public double MinScore { get; set; } = 0.15;
}

/// <summary>What one reindex pass changed.</summary>
public sealed record RagIndexStats(
    int SourcesScanned,
    int ChunksTotal,
    int Inserted,
    int Updated,
    int Unchanged,
    int Deleted,
    int Embedded,
    bool Degraded,
    string EmbeddingModel);

public interface IRagIndexer
{
    /// <summary>
    /// Rebuilds the chunk table from properties and content items. Unchanged chunks keep
    /// their stored vector, so a routine pass makes no embedding calls at all; pass
    /// force to re-embed everything, which is what a model change needs.
    /// </summary>
    Task<RagIndexStats> ReindexAsync(bool force = false, CancellationToken ct = default);
}

/// <summary>
/// Builds the RAG index (M2). Sources are active property listings and every content item.
///
/// Chunk identity is (SourceKind, SourceId, ChunkIndex) and the unique index on those three
/// columns is what makes a repeated pass idempotent rather than duplicating the corpus.
/// Re-embedding is driven by ContentHash: equal text plus an equal EmbeddingModel means the
/// stored vector is reused untouched.
/// </summary>
public class RagIndexer : IRagIndexer
{
    /// <summary>SourceKind for a property listing.</summary>
    public const string KindProperty = "property";

    /// <summary>SourceKind for an editorial content item.</summary>
    public const string KindContent = "content";

    /// <summary>
    /// Payload keys skipped when flattening content JSON: identifiers and URLs are noise in
    /// a passage, and embedding them dilutes the vector with tokens nobody searches for.
    /// </summary>
    private static readonly HashSet<string> SkippedPayloadKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "id", "slug", "url", "image", "imageUrl", "images", "thumbnail", "icon", "href", "link"
    };

    private readonly AppDbContext _db;
    private readonly IEmbeddingService _embeddings;
    private readonly RagOptions _options;
    private readonly ILogger<RagIndexer> _logger;

    public RagIndexer(
        AppDbContext db,
        IEmbeddingService embeddings,
        RagOptions options,
        ILogger<RagIndexer> logger)
    {
        _db = db;
        _embeddings = embeddings;
        _options = options;
        _logger = logger;
    }

    public async Task<RagIndexStats> ReindexAsync(bool force = false, CancellationToken ct = default)
    {
        var model = _embeddings.ModelName;

        var desired = new List<PendingChunk>();
        var sources = 0;

        // Only Active listings, matching PropertyService.GetForAiContextAsync: a sold or
        // pending property must never come back as something the user can go and buy.
        var properties = await _db.Properties.AsNoTracking()
            .Where(p => p.Status == ListingStatus.Active)
            .ToListAsync(ct);

        foreach (var property in properties)
        {
            sources++;
            AddChunks(desired, KindProperty, property.Id, PropertyTitle(property), PropertyText(property));
        }

        var contentItems = await _db.ContentItems.AsNoTracking().ToListAsync(ct);

        foreach (var item in contentItems)
        {
            sources++;
            var (title, text) = ContentText(item);
            if (string.IsNullOrWhiteSpace(text)) continue;
            AddChunks(desired, KindContent, item.Id, title, text);
        }

        var existing = await _db.RagChunks.ToListAsync(ct);
        var existingByKey = existing.ToDictionary(
            c => (c.SourceKind, c.SourceId, c.ChunkIndex));

        var inserted = 0;
        var updated = 0;
        var unchanged = 0;

        var needEmbedding = new List<(PendingChunk Pending, RagChunk Row)>();

        foreach (var pending in desired)
        {
            var key = (pending.SourceKind, pending.SourceId, pending.ChunkIndex);

            if (existingByKey.TryGetValue(key, out var row))
            {
                // Same text and same embedder means the stored vector is still correct, so
                // the common case of a restart costs nothing.
                var reusable = !force
                    && row.ContentHash == pending.ContentHash
                    && row.EmbeddingModel == model
                    && row.Embedding.Length > 0;

                if (reusable)
                {
                    unchanged++;
                    continue;
                }

                row.Title = pending.Title;
                row.Text = pending.Text;
                row.TokenCount = pending.TokenCount;
                row.ContentHash = pending.ContentHash;
                row.UpdatedAt = DateTime.UtcNow;
                needEmbedding.Add((pending, row));
                updated++;
            }
            else
            {
                row = new RagChunk
                {
                    SourceKind = pending.SourceKind,
                    SourceId = pending.SourceId,
                    ChunkIndex = pending.ChunkIndex,
                    Title = pending.Title,
                    Text = pending.Text,
                    TokenCount = pending.TokenCount,
                    ContentHash = pending.ContentHash,
                    UpdatedAt = DateTime.UtcNow
                };

                _db.RagChunks.Add(row);
                needEmbedding.Add((pending, row));
                inserted++;
            }
        }

        // Anything no longer produced by a source is stale: a deleted listing, a listing
        // that went Sold, or a chunk that disappeared because its source text got shorter.
        var desiredKeys = desired
            .Select(p => (p.SourceKind, p.SourceId, p.ChunkIndex))
            .ToHashSet();

        var orphans = existing
            .Where(c => !desiredKeys.Contains((c.SourceKind, c.SourceId, c.ChunkIndex)))
            .ToList();

        if (orphans.Count > 0) _db.RagChunks.RemoveRange(orphans);

        var degraded = false;

        if (needEmbedding.Count > 0)
        {
            var vectors = await _embeddings.EmbedBatchAsync(
                needEmbedding.Select(x => x.Pending.Text).ToArray(), ct);

            degraded = _embeddings.LastCallDegraded;

            // EmbedBatchAsync returns one vector per input in order; a mismatch would pair
            // chunks with the wrong vectors, so the index is left alone instead.
            if (vectors.Count != needEmbedding.Count)
            {
                _logger.LogError(
                    "Embedder returned {Got} vectors for {Want} chunks; index not written",
                    vectors.Count, needEmbedding.Count);

                return new RagIndexStats(
                    sources, existing.Count, 0, 0, unchanged, 0, 0, true, model);
            }

            // The model name is whatever actually produced these vectors, so a degraded pass
            // is recorded as local-hash-v1 and a later real pass re-embeds it.
            var writtenModel = degraded ? EmbeddingService.LocalModelName : model;

            for (var i = 0; i < needEmbedding.Count; i++)
            {
                var row = needEmbedding[i].Row;
                row.Embedding = vectors[i];
                row.Dimensions = vectors[i].Length;
                row.EmbeddingModel = writtenModel;
            }
        }

        await _db.SaveChangesAsync(ct);

        var stats = new RagIndexStats(
            SourcesScanned: sources,
            ChunksTotal: desired.Count,
            Inserted: inserted,
            Updated: updated,
            Unchanged: unchanged,
            Deleted: orphans.Count,
            Embedded: needEmbedding.Count,
            Degraded: degraded,
            EmbeddingModel: degraded ? EmbeddingService.LocalModelName : model);

        _logger.LogInformation(
            "RAG reindex: {Sources} sources, {Chunks} chunks (+{Inserted} ~{Updated} ={Unchanged} -{Deleted}), {Embedded} embedded with {Model}{Degraded}",
            stats.SourcesScanned, stats.ChunksTotal, stats.Inserted, stats.Updated,
            stats.Unchanged, stats.Deleted, stats.Embedded, stats.EmbeddingModel,
            stats.Degraded ? " (degraded to local hashing embedder)" : string.Empty);

        return stats;
    }

    private void AddChunks(List<PendingChunk> target, string kind, int sourceId, string title, string text)
    {
        var index = 0;
        foreach (var piece in Split(text, _options.ChunkTokens, _options.ChunkOverlapTokens))
        {
            target.Add(new PendingChunk(
                kind, sourceId, index++, title, piece,
                EmbeddingService.EstimateTokens(piece), Hash(piece)));
        }
    }

    /// <summary>
    /// Splits text into word-bounded pieces of roughly <paramref name="chunkTokens"/>,
    /// repeating <paramref name="overlapTokens"/> worth of words at each boundary so a fact
    /// stated across a split is still retrievable from either side. Short text yields one
    /// piece, which is the normal case for this corpus.
    /// </summary>
    internal static IEnumerable<string> Split(string text, int chunkTokens, int overlapTokens)
    {
        text = (text ?? string.Empty).Trim();
        if (text.Length == 0) yield break;

        // ~4 characters per token, matching EmbeddingService.EstimateTokens.
        var chunkChars = Math.Max(200, chunkTokens * 4);
        if (text.Length <= chunkChars)
        {
            yield return text;
            yield break;
        }

        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var overlapWords = Math.Max(0, overlapTokens * 4 / 5);

        var current = new StringBuilder();
        var window = new List<string>();

        foreach (var word in words)
        {
            if (current.Length + word.Length + 1 > chunkChars && current.Length > 0)
            {
                yield return current.ToString();

                current.Clear();
                // Carry the tail of the finished chunk into the next one.
                var carried = window.Skip(Math.Max(0, window.Count - overlapWords));
                foreach (var tail in carried)
                {
                    if (current.Length > 0) current.Append(' ');
                    current.Append(tail);
                }
                window.Clear();
            }

            if (current.Length > 0) current.Append(' ');
            current.Append(word);
            window.Add(word);
        }

        if (current.Length > 0) yield return current.ToString();
    }

    private static string PropertyTitle(PropertyListing p) =>
        $"#{p.Id} {p.Title}";

    /// <summary>
    /// The passage for a listing. Prices are written in both the raw figure and the
    /// lakh/crore wording the UI uses, because a user asking for "2 crore" should match a
    /// listing whose stored price is 20000000.
    /// </summary>
    internal static string PropertyText(PropertyListing p)
    {
        var parts = new List<string>
        {
            $"Property #{p.Id}: {p.Title}.",
            $"{p.Type} for {p.ListingType} in {p.Locality}, {p.City}.",
            $"Price: {AiService.FormatPkr(p.Price, p.ListingType)} ({p.Price:N0} PKR)."
        };

        if (p.AreaMarla.HasValue) parts.Add($"Area: {p.AreaMarla} marla.");
        if (p.AreaSqFt.HasValue) parts.Add($"Covered area: {p.AreaSqFt} sq ft.");
        if (p.Bedrooms.HasValue) parts.Add($"Bedrooms: {p.Bedrooms}.");
        if (p.Bathrooms.HasValue) parts.Add($"Bathrooms: {p.Bathrooms}.");
        if (!string.IsNullOrWhiteSpace(p.Address)) parts.Add($"Address: {p.Address}.");
        if (!string.IsNullOrWhiteSpace(p.FurnishingStatus)) parts.Add($"Furnishing: {p.FurnishingStatus}.");
        if (!string.IsNullOrWhiteSpace(p.CompletionStatus)) parts.Add($"Completion: {p.CompletionStatus}.");
        if (!string.IsNullOrWhiteSpace(p.OwnershipStatus)) parts.Add($"Ownership: {p.OwnershipStatus}.");
        if (p.BuiltInYear.HasValue) parts.Add($"Built in {p.BuiltInYear}.");
        if (p.ParkingSpaces.HasValue) parts.Add($"Parking spaces: {p.ParkingSpaces}.");
        if (p.IsReadyForPossession) parts.Add("Ready for possession.");
        if (p.InstallmentAvailable) parts.Add("Installments available.");

        var amenities = new List<string>();
        if (p.IsGym) amenities.Add("gym");
        if (p.IsSwimmingPool) amenities.Add("swimming pool");
        if (p.IsSauna) amenities.Add("sauna");
        if (p.IsJacuzzi) amenities.Add("jacuzzi");
        if (p.IsBbq) amenities.Add("BBQ area");
        if (p.IsKidsPlayArea) amenities.Add("kids play area");
        if (p.IsPrayerRoom) amenities.Add("prayer room");
        if (p.IsServantQuarters) amenities.Add("servant quarters");
        if (p.IsPetsAllowed) amenities.Add("pets allowed");
        if (p.IsIntercom) amenities.Add("intercom");
        if (p.IsElevator) amenities.Add("elevator");
        if (p.IsPowerBackup) amenities.Add("power backup");
        if (amenities.Count > 0) parts.Add("Amenities: " + string.Join(", ", amenities) + ".");

        if (!string.IsNullOrWhiteSpace(p.Description)) parts.Add(p.Description.Trim());

        return string.Join(" ", parts);
    }

    /// <summary>
    /// Flattens a content item's payload into a passage. Deliberately generic: it walks the
    /// JSON rather than switching on Kind, so a new content kind becomes retrievable by
    /// adding its DTO and projection, with no change here.
    /// </summary>
    internal static (string Title, string Text) ContentText(ContentItem item)
    {
        var kind = item.Kind.Replace('-', ' ');
        var title = kind;
        var parts = new List<string>();

        try
        {
            using var doc = JsonDocument.Parse(
                string.IsNullOrWhiteSpace(item.PayloadJson) ? "{}" : item.PayloadJson);

            Flatten(doc.RootElement, string.Empty, parts, ref title);
        }
        catch (JsonException)
        {
            // A malformed payload must not stop the whole reindex; it is simply not indexed.
            return (title, string.Empty);
        }

        if (parts.Count == 0) return (title, string.Empty);

        return ($"{kind}: {title}", $"{kind} — {title}. " + string.Join(" ", parts));
    }

    private static void Flatten(JsonElement element, string path, List<string> parts, ref string title)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    if (SkippedPayloadKeys.Contains(property.Name)) continue;

                    // The first name-ish field becomes the citation label.
                    if (title.Length == 0 || IsTitleKey(property.Name))
                    {
                        if (property.Value.ValueKind == JsonValueKind.String)
                        {
                            var candidate = property.Value.GetString();
                            if (!string.IsNullOrWhiteSpace(candidate) && IsTitleKey(property.Name))
                                title = candidate.Trim();
                        }
                    }

                    Flatten(property.Value, property.Name, parts, ref title);
                }
                break;

            case JsonValueKind.Array:
                foreach (var child in element.EnumerateArray())
                    Flatten(child, path, parts, ref title);
                break;

            case JsonValueKind.String:
                var text = element.GetString();
                if (!string.IsNullOrWhiteSpace(text))
                    parts.Add(Label(path) + text.Trim() + ".");
                break;

            case JsonValueKind.Number:
                parts.Add(Label(path) + element.GetRawText() + ".");
                break;

            case JsonValueKind.True:
            case JsonValueKind.False:
                parts.Add(Label(path) + (element.ValueKind == JsonValueKind.True ? "yes" : "no") + ".");
                break;
        }
    }

    private static bool IsTitleKey(string key) =>
        key.Equals("title", StringComparison.OrdinalIgnoreCase) ||
        key.Equals("name", StringComparison.OrdinalIgnoreCase) ||
        key.Equals("plot", StringComparison.OrdinalIgnoreCase);

    private static string Label(string path) =>
        string.IsNullOrEmpty(path) ? string.Empty : $"{path}: ";

    private static string Hash(string text)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(text));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    private sealed record PendingChunk(
        string SourceKind,
        int SourceId,
        int ChunkIndex,
        string Title,
        string Text,
        int TokenCount,
        string ContentHash);
}

/// <summary>
/// Rebuilds the RAG index once when the API starts, in its own scope. Failures are logged
/// and swallowed: a broken index must not stop the API from serving, because every AI path
/// still has its local fallback.
/// </summary>
public class RagIndexWorker : BackgroundService
{
    private readonly IServiceProvider _services;
    private readonly RagOptions _options;
    private readonly ILogger<RagIndexWorker> _logger;

    public RagIndexWorker(
        IServiceProvider services,
        RagOptions options,
        ILogger<RagIndexWorker> logger)
    {
        _services = services;
        _options = options;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.Enabled || !_options.ReindexOnStartup) return;

        try
        {
            using var scope = _services.CreateScope();
            var indexer = scope.ServiceProvider.GetRequiredService<IRagIndexer>();
            await indexer.ReindexAsync(force: false, ct: stoppingToken);
        }
        catch (OperationCanceledException)
        {
            // Shutdown during startup indexing is not an error.
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Startup RAG reindex failed; retrieval will use whatever is already indexed");
        }
    }
}
