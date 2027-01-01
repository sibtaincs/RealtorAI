using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using RealEstateAI.Api.Data;
using RealEstateAI.Api.Models;
using RealEstateAI.Api.Services;
using Xunit;

namespace RealEstateAI.Api.Tests;

/// <summary>
/// Unit tests for RAG retrieval (M2) against an isolated in-memory database and a stub
/// embedder, so no model call is made and the dev Postgres data is untouched.
/// </summary>
public sealed class RetrievalTests
{
    private const string Model = "fake-embed-v1";

    [Fact]
    public async Task Disabled_retrieval_returns_nothing()
    {
        await using var db = await CreateDbAsync();
        db.RagChunks.Add(Chunk(1, "Sea view apartment", "A sea view apartment in Karachi", Vec(1, 0, 0)));
        await db.SaveChangesAsync();

        var service = Build(db, new RagOptions { Enabled = false }, Query("sea view", Vec(1, 0, 0)));

        var result = await service.RetrieveAsync("sea view");

        Assert.False(result.HasPassages);
        Assert.Same(string.Empty, result.ContextText);
    }

    [Fact]
    public async Task An_empty_index_returns_nothing()
    {
        await using var db = await CreateDbAsync();
        var service = Build(db, new RagOptions(), Query("sea view", Vec(1, 0, 0)));

        Assert.False((await service.RetrieveAsync("sea view")).HasPassages);
    }

    [Fact]
    public async Task The_closest_vector_ranks_first()
    {
        await using var db = await CreateDbAsync();
        db.RagChunks.Add(Chunk(1, "Commercial plot", "Commercial plot on a main boulevard", Vec(0, 1, 0)));
        db.RagChunks.Add(Chunk(2, "Seafront flat", "Flat facing the water in Clifton", Vec(1, 0, 0)));
        await db.SaveChangesAsync();

        var service = Build(db, new RagOptions(), Query("seafront", Vec(1, 0, 0)));

        var result = await service.RetrieveAsync("seafront");

        Assert.True(result.HasPassages);
        Assert.Equal("Seafront flat", result.Passages[0].Title);
        Assert.True(result.Passages[0].VectorScore > 0.9);
    }

    [Fact]
    public async Task A_chunk_embedded_by_another_model_is_still_found_lexically()
    {
        await using var db = await CreateDbAsync();

        // Vectors from a different embedder are not comparable, so this chunk must score
        // on its words alone rather than be dropped or scored against the wrong space.
        var stale = Chunk(1, "Bahria Town Phase 7 area guide", "Bahria Town Phase 7 schools and commute", Vec(0, 0, 1));
        stale.EmbeddingModel = "some-older-model";
        db.RagChunks.Add(stale);
        await db.SaveChangesAsync();

        var service = Build(db, new RagOptions(), Query("bahria town phase 7 schools", Vec(1, 0, 0)));

        var result = await service.RetrieveAsync("bahria town phase 7 schools");

        var passage = Assert.Single(result.Passages);
        Assert.Equal(0, passage.VectorScore);
        Assert.True(passage.LexicalScore > 0);
        Assert.Equal(passage.LexicalScore, passage.Score);
    }

    [Fact]
    public async Task A_text_only_chunk_is_still_retrievable()
    {
        await using var db = await CreateDbAsync();

        // What the indexer writes when the embedder was unreachable: text, no vector.
        var unembedded = Chunk(1, "Gulberg price index", "Gulberg price index for 2026", Array.Empty<float>());
        unembedded.EmbeddingModel = string.Empty;
        unembedded.Dimensions = 0;
        db.RagChunks.Add(unembedded);
        await db.SaveChangesAsync();

        var service = Build(db, new RagOptions(), Query("gulberg price index", Vec(1, 0, 0)));

        Assert.Single((await service.RetrieveAsync("gulberg price index")).Passages);
    }

    [Fact]
    public async Task A_chunk_below_the_score_floor_is_left_out()
    {
        await using var db = await CreateDbAsync();
        db.RagChunks.Add(Chunk(1, "Commercial plot", "Commercial plot on a main boulevard", Vec(0, 1, 0)));
        await db.SaveChangesAsync();

        var service = Build(db, new RagOptions { MinScore = 0.5 }, Query("seafront villa", Vec(1, 0, 0)));

        Assert.False((await service.RetrieveAsync("seafront villa")).HasPassages);
    }

    [Fact]
    public async Task TopK_caps_how_many_passages_come_back()
    {
        await using var db = await CreateDbAsync();
        for (var i = 1; i <= 5; i++)
            db.RagChunks.Add(Chunk(i, $"Seafront flat {i}", "Flat facing the water in Clifton", Vec(1, 0, 0)));
        await db.SaveChangesAsync();

        var service = Build(db, new RagOptions { TopK = 2 }, Query("seafront", Vec(1, 0, 0)));

        Assert.Equal(2, (await service.RetrieveAsync("seafront")).Passages.Count);
    }

    [Fact]
    public async Task The_token_budget_caps_the_assembled_context()
    {
        await using var db = await CreateDbAsync();
        for (var i = 1; i <= 3; i++)
        {
            var chunk = Chunk(i, $"Seafront flat {i}", "Flat facing the water in Clifton", Vec(1, 0, 0));
            chunk.TokenCount = 80;
            db.RagChunks.Add(chunk);
        }
        await db.SaveChangesAsync();

        var service = Build(db, new RagOptions { MaxContextTokens = 200 }, Query("seafront", Vec(1, 0, 0)));

        // 80 + 80 fits in 200; the third would take it to 240.
        Assert.Equal(2, (await service.RetrieveAsync("seafront")).Passages.Count);
    }

    [Fact]
    public async Task The_best_passage_is_kept_even_when_it_exceeds_the_budget()
    {
        await using var db = await CreateDbAsync();
        var huge = Chunk(1, "Seafront flat", "Flat facing the water in Clifton", Vec(1, 0, 0));
        huge.TokenCount = 5000;
        db.RagChunks.Add(huge);
        await db.SaveChangesAsync();

        var service = Build(db, new RagOptions { MaxContextTokens = 100 }, Query("seafront", Vec(1, 0, 0)));

        Assert.Single((await service.RetrieveAsync("seafront")).Passages);
    }

    [Fact]
    public async Task Context_text_numbers_passages_in_the_order_they_are_returned()
    {
        await using var db = await CreateDbAsync();
        db.RagChunks.Add(Chunk(1, "Seafront flat", "Flat facing the water in Clifton", Vec(1, 0, 0)));
        db.RagChunks.Add(Chunk(2, "Seafront plot", "Plot facing the water in Clifton", Vec(0.9f, 0.1f, 0)));
        await db.SaveChangesAsync();

        var service = Build(db, new RagOptions(), Query("seafront clifton", Vec(1, 0, 0)));

        var result = await service.RetrieveAsync("seafront clifton");

        Assert.Equal(2, result.Passages.Count);
        Assert.StartsWith($"[1] {result.Passages[0].Title}", result.ContextText);
        Assert.Contains($"[2] {result.Passages[1].Title}", result.ContextText);
    }

    [Fact]
    public async Task A_degraded_embedder_is_reported_and_scored_against_local_vectors()
    {
        await using var db = await CreateDbAsync();

        // Indexed while the embedder was down, so the vectors carry the local model name.
        var local = Chunk(1, "Seafront flat", "Flat facing the water in Clifton", Vec(1, 0, 0));
        local.EmbeddingModel = EmbeddingService.LocalModelName;
        db.RagChunks.Add(local);
        await db.SaveChangesAsync();

        var embedder = Query("seafront", Vec(1, 0, 0));
        embedder.Degraded = true;

        var result = await Build(db, new RagOptions(), embedder).RetrieveAsync("seafront");

        Assert.True(result.Degraded);
        Assert.True(Assert.Single(result.Passages).VectorScore > 0.9);
    }

    [Fact]
    public async Task A_failing_embedder_costs_the_caller_nothing()
    {
        await using var db = await CreateDbAsync();
        db.RagChunks.Add(Chunk(1, "Seafront flat", "Flat facing the water in Clifton", Vec(1, 0, 0)));
        await db.SaveChangesAsync();

        var embedder = Query("seafront", Vec(1, 0, 0));
        embedder.Throw = true;

        var result = await Build(db, new RagOptions(), embedder).RetrieveAsync("seafront");

        Assert.False(result.HasPassages);
    }

    private static RetrievalService Build(AppDbContext db, RagOptions options, FakeEmbedder embedder) =>
        new(db, embedder, new MemoryCache(new MemoryCacheOptions()), options,
            NullLogger<RetrievalService>.Instance);

    private static FakeEmbedder Query(string text, float[] vector) => new(text, vector);

    private static float[] Vec(params float[] values) => Normalize(values);

    private static float[] Normalize(float[] vector)
    {
        double sum = 0;
        foreach (var v in vector) sum += v * v;
        if (sum <= 0) return vector;
        var magnitude = (float)Math.Sqrt(sum);
        for (var i = 0; i < vector.Length; i++) vector[i] /= magnitude;
        return vector;
    }

    private static RagChunk Chunk(int id, string title, string text, float[] embedding) => new()
    {
        Id = id,
        SourceKind = RagIndexer.KindContent,
        SourceId = id,
        ChunkIndex = 0,
        Title = title,
        Text = text,
        Embedding = embedding,
        Dimensions = embedding.Length,
        EmbeddingModel = Model,
        ContentHash = $"hash-{id}",
        TokenCount = Math.Max(1, text.Length / 4)
    };

    private static async Task<AppDbContext> CreateDbAsync()
    {
        var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection).Options;
        var db = new AppDbContext(options);
        await db.Database.EnsureCreatedAsync();
        return db;
    }

    /// <summary>Returns one fixed vector, so scoring is tested without any model call.</summary>
    private sealed class FakeEmbedder : IEmbeddingService
    {
        private readonly string _expectedText;
        private readonly float[] _vector;

        public FakeEmbedder(string expectedText, float[] vector)
        {
            _expectedText = expectedText;
            _vector = vector;
        }

        public bool Degraded { get; set; }

        public bool Throw { get; set; }

        public string ModelName => Degraded ? EmbeddingService.LocalModelName : Model;

        public int Dimensions => _vector.Length;

        public bool LastCallDegraded => Degraded;

        public Task<float[]> EmbedAsync(string text, CancellationToken ct = default)
        {
            if (Throw) throw new InvalidOperationException("embedder down");
            Assert.Equal(_expectedText, text);
            return Task.FromResult(_vector);
        }

        public Task<IReadOnlyList<float[]>> EmbedBatchAsync(
            IReadOnlyList<string> texts, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<float[]>>(texts.Select(_ => _vector).ToArray());
    }
}
