// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Storage;
using ContextIndex.Engine.Testing;
using ContextIndex.Engine.Vectors;

namespace ContextIndex.Engine.Tests;

public sealed class InMemoryVectorIndexTests
{
    private const string Model = "m";
    private static readonly Guid SourceA = Guid.Parse("8d3c6b1a-0e8f-4e0e-9a55-1f6e2d7c0b01");
    private static readonly Guid SourceB = Guid.Parse("8d3c6b1a-0e8f-4e0e-9a55-1f6e2d7c0b02");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void Simd_dot_equals_the_scalar_dot()
    {
        var random = new Random(7);
        foreach (var length in new[] { 1, 15, 16, 31, 32, 33, 384, 768, 1025 })
        {
            var a = Enumerable.Range(0, length).Select(_ => (sbyte)random.Next(-127, 128)).ToArray();
            var b = Enumerable.Range(0, length).Select(_ => (sbyte)random.Next(-127, 128)).ToArray();
            var expected = a.Zip(b).Sum(p => p.First * p.Second);
            Assert.Equal(expected, InMemoryVectorIndex.Dot(a, b));
        }
    }

    [Fact]
    public void Quantize_rejects_zero_and_non_finite_vectors()
    {
        var target = new sbyte[3];
        Assert.False(InMemoryVectorIndex.Quantize([0f, 0f, 0f], target, out _));
        Assert.False(InMemoryVectorIndex.Quantize([1f, float.NaN, 0f], target, out _));
        Assert.True(InMemoryVectorIndex.Quantize([3f, -4f, 0f], target, out var scale));
        Assert.Equal([95, -127, 0], target.Select(v => (int)v));
        Assert.Equal(0.8 / 127, scale, 1e-6);
    }

    [Fact]
    public async Task Ranking_matches_exact_cosine_search()
    {
        await using var store = await StoreWithVectorsAsync(count: 500, dimensions: 64);
        using var index = new InMemoryVectorIndex(store, "c", Model);
        var all = (await ReadAllAsync(store)).ToList();
        var recall = 0.0;
        for (var q = 0; q < 20; q++)
        {
            var query = RandomVector(new Random(1000 + q), 64);
            var exact = all.OrderByDescending(v => Cosine(query, v.Vector.Span)).Take(10).Select(v => v.ChunkId).ToHashSet();
            var hits = await index.SearchAsync(query, 10, cancellationToken: Ct);
            Assert.Equal(10, hits.Count);
            Assert.True(hits.Zip(hits.Skip(1)).All(p => p.First.Score >= p.Second.Score));
            recall += hits.Count(h => exact.Contains(h.ChunkId)) / 10.0;
        }
        Assert.True(recall / 20 >= 0.9, $"recall@10 {recall / 20:0.00}");
        Assert.Equal(500, index.Count);
    }

    [Fact]
    public async Task Filters_restrict_sources_kinds_and_languages()
    {
        await using var store = await StoreWithVectorsAsync(count: 60, dimensions: 8);
        using var index = new InMemoryVectorIndex(store, "c", Model);
        var query = RandomVector(new Random(3), 8);
        var bySource = await index.SearchAsync(query, 100, new SearchFilter(["c"]) { SourceIds = [SourceB] }, Ct);
        Assert.Equal(30, bySource.Count);
        Assert.All(bySource, h => Assert.Equal(SourceB, h.SourceId));
        var byKind = await index.SearchAsync(query, 100, new SearchFilter(["c"]) { Kinds = ["table"] }, Ct);
        Assert.Equal(20, byKind.Count);
        Assert.All(byKind, h => Assert.Equal("table", h.Kind));
        Assert.Equal(15, (await index.SearchAsync(query, 100, new SearchFilter(["c"]) { Languages = ["ar"] }, Ct)).Count);
    }

    [Fact]
    public async Task Equal_scores_are_ordered_by_chunk_id()
    {
        await using var store = new InMemoryIndexStore();
        await store.OpenAsync(cancellationToken: Ct);
        await store.UpsertDocumentsAsync([Doc("a", 3)], Ct);
        var pending = (await store.GetPendingEmbeddingsPageAsync("c", Model, null, 10, Ct)).Items;
        await store.StoreEmbeddingsAsync("c", Model, [.. pending.Select(p => new ChunkEmbedding(p.ChunkId, new float[] { 1, 0, 0 }))], Ct);
        using var index = new InMemoryVectorIndex(store, "c", Model);
        var hits = await index.SearchAsync(new float[] { 1, 0, 0 }, 2, cancellationToken: Ct);
        Assert.Equal(pending.Take(2).Select(p => p.ChunkId), hits.Select(h => h.ChunkId));
    }

    [Fact]
    public async Task The_index_reloads_when_the_generation_moves()
    {
        await using var store = await StoreWithVectorsAsync(count: 10, dimensions: 8);
        using var index = new InMemoryVectorIndex(store, "c", Model);
        var query = RandomVector(new Random(1), 8);
        await index.SearchAsync(query, 5, cancellationToken: Ct);
        var loaded = index.LoadedGeneration;
        Assert.Equal(10, index.Count);

        await store.DeleteDocumentsAsync("c", SourceA, ["doc-0"], Ct);
        Assert.Equal(9, (await index.SearchAsync(query, 100, cancellationToken: Ct)).Count);
        Assert.NotEqual(loaded, index.LoadedGeneration);

        index.Unload();
        Assert.Equal(0, index.Count);
        Assert.Equal(9, (await index.SearchAsync(query, 100, cancellationToken: Ct)).Count);
    }

    [Fact]
    public async Task Wrong_dimensions_and_empty_collections()
    {
        await using var store = await StoreWithVectorsAsync(count: 3, dimensions: 8);
        using var index = new InMemoryVectorIndex(store, "c", Model);
        await Assert.ThrowsAsync<ArgumentException>(async () => await index.SearchAsync(new float[4], 5, cancellationToken: Ct));
        using var empty = new InMemoryVectorIndex(store, "other", Model);
        Assert.Empty(await empty.SearchAsync(new float[8], 5, cancellationToken: Ct));
        Assert.Empty(await index.SearchAsync(new float[8], 5, cancellationToken: Ct));
    }

    private static async Task<InMemoryIndexStore> StoreWithVectorsAsync(int count, int dimensions)
    {
        var store = new InMemoryIndexStore();
        await store.OpenAsync(cancellationToken: Ct);
        var documents = Enumerable.Range(0, count).Select(i => Doc($"doc-{i}", 1) with
        {
            SourceId = i % 2 == 0 ? SourceA : SourceB,
            Kind = i % 3 == 0 ? "table" : "text",
            Language = i % 4 == 0 ? "ar" : "en",
        });
        await store.UpsertDocumentsAsync([.. documents], Ct);
        var random = new Random(42);
        var pending = (await store.GetPendingEmbeddingsPageAsync("c", Model, null, 10_000, Ct)).Items;
        await store.StoreEmbeddingsAsync("c", Model, [.. pending.Select(p => new ChunkEmbedding(p.ChunkId, RandomVector(random, dimensions)))], Ct);
        return store;
    }

    private static async Task<IReadOnlyList<StoredVector>> ReadAllAsync(IndexStoreBase store) =>
        (await store.ReadVectorsAsync("c", Model, null, 10_000, Ct)).Items;

    private static IndexDocument Doc(string key, int chunks) => new()
    {
        CollectionId = "c",
        SourceId = SourceA,
        Key = key,
        Kind = DocumentKind.Text,
        ContentHash = ContentHash.Compute(key),
        Chunks = [.. Enumerable.Range(0, chunks).Select(i => new DocumentChunk(i, $"{key} {i}"))],
    };

    private static float[] RandomVector(Random random, int dimensions) =>
        [.. Enumerable.Range(0, dimensions).Select(_ => (float)(random.NextDouble() * 2 - 1))];

    private static double Cosine(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
    {
        double dot = 0, na = 0, nb = 0;
        for (var i = 0; i < a.Length; i++)
        {
            dot += a[i] * b[i];
            na += a[i] * a[i];
            nb += b[i] * b[i];
        }
        return dot / (Math.Sqrt(na) * Math.Sqrt(nb));
    }
}
