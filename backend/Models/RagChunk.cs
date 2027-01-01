namespace RealEstateAI.Api.Models;

/// <summary>
/// One retrievable passage of the knowledge base, with its embedding (M2 RAG).
/// Written only by RagIndexer; read by RetrievalService, which caches every row in
/// memory and scores cosine similarity in C#. The corpus is small (tens of sources,
/// hundreds of chunks), so no vector extension is installed: Embedding is a plain
/// real[] column. Swapping to pgvector later is a change inside RetrievalService.
/// </summary>
public class RagChunk
{
    public int Id { get; set; }

    /// <summary>"property" or "content" — which table SourceId points at.</summary>
    public string SourceKind { get; set; } = string.Empty;

    /// <summary>Primary key of the source row (PropertyListing.Id or ContentItem.Id).</summary>
    public int SourceId { get; set; }

    /// <summary>0-based position of this chunk inside its source, for stable ordering.</summary>
    public int ChunkIndex { get; set; }

    /// <summary>Human-readable label used when citing this chunk back to the user.</summary>
    public string Title { get; set; } = string.Empty;

    /// <summary>The passage handed to the model. Also the lexical-search target.</summary>
    public string Text { get; set; } = string.Empty;

    /// <summary>
    /// Embedding vector, normalised to unit length at index time so retrieval scoring is
    /// a plain dot product. Empty when the embedder was unreachable and the chunk was
    /// stored text-only; lexical search still finds it.
    /// </summary>
    public float[] Embedding { get; set; } = Array.Empty<float>();

    /// <summary>Dimension count of <see cref="Embedding"/>; 0 when not embedded.</summary>
    public int Dimensions { get; set; }

    /// <summary>Model that produced the embedding, so a model switch can force a rebuild.</summary>
    public string EmbeddingModel { get; set; } = string.Empty;

    /// <summary>
    /// SHA-256 of Text. Re-indexing compares this and skips unchanged chunks, which is
    /// what keeps startup re-index free of embedding calls and therefore free of spend.
    /// </summary>
    public string ContentHash { get; set; } = string.Empty;

    /// <summary>Rough token count of Text, used to cap the assembled prompt context.</summary>
    public int TokenCount { get; set; }

    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}
