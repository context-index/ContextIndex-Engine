// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Storage;
using ContextIndex.Engine.Testing;
using ContextIndex.Engine.Vectors;

namespace ContextIndex.Engine.Tests;

/// <summary>
/// <see cref="InMemoryVectorIndex"/> beyond ranking (design 3.4): float32 re-rank, incremental refresh, the rules that force a full
/// reload, and unloading after an idle time or under memory pressure.
/// </summary>
public sealed class InMemoryVectorIndexRefreshTests
{
    private const string Model = "m";
    private static readonly Guid Source = Guid.Parse("2f6a9c3e-7b1d-4c8e-a5f0-3d2b1c0e9f01");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Rerank_returns_exact_cosine_scores_and_the_exact_top_k()
    {
        await using var store = await StoreAsync(new SpyStore(), count: 500, dimensions: 64);
        using var index = new InMemoryVectorIndex(store, "c", Model);
        var all = (await store.ReadVectorsAsync("c", Model, null, 10_000, Ct)).Items;
        var found = 0;
        for (var q = 0; q < 10; q++)
        {
            var query = RandomVector(new Random(500 + q), 64);
            var exact = all.Select(v => (v.ChunkId, Score: Cosine(query, v.Vector.Span)))
                .OrderByDescending(x => x.Score).ThenBy(x => x.ChunkId).Take(10).ToArray();
            var hits = await index.SearchAsync(query, 10, cancellationToken: Ct);
            foreach (var hit in hits)
            {
                Assert.Equal(Cosine(query, all.Single(v => v.ChunkId == hit.ChunkId).Vector.Span), hit.Score, 1e-9);
            }
            found += hits.Count(hit => exact.Any(e => e.ChunkId == hit.ChunkId));
        }
        Assert.True(found >= 99, $"{found} of 100 exact top-10 hits found");
    }

    [Fact]
    public async Task Without_vector_reads_scores_are_approximate_and_every_change_reloads()
    {
        await using var store = await StoreAsync(new SpyStore { VectorRead = CapabilityLevel.NotSupported }, count: 50, dimensions: 32);
        using var index = new InMemoryVectorIndex(store, "c", Model);
        var query = RandomVector(new Random(9), 32);
        var hit = (await index.SearchAsync(query, 1, cancellationToken: Ct))[0];
        var stored = (await store.ReadVectorsAsync("c", Model, hit.ChunkId - 1, 1, Ct)).Items[0];
        var exact = Cosine(query, stored.Vector.Span);
        Assert.NotEqual(exact, hit.Score);
        Assert.Equal(exact, hit.Score, 0.05);

        await AddAndEmbedAsync(store, "late", 32, seed: 77);
        await index.SearchAsync(query, 1, cancellationToken: Ct);
        Assert.Equal((2, 0), (index.FullLoads, index.IncrementalRefreshes));
        Assert.Equal(51, index.Count);
    }

    [Fact]
    public async Task A_generation_change_with_new_vectors_reads_only_the_new_vectors()
    {
        var spy = new SpyStore();
        await using var store = await StoreAsync(spy, count: 100, dimensions: 16);
        using var index = new InMemoryVectorIndex(store, "c", Model);
        await index.SearchAsync(RandomVector(new Random(1), 16), 5, cancellationToken: Ct);
        Assert.Equal(100, spy.PagedRowsRead);

        var added = await AddAndEmbedAsync(store, "new", 16, seed: 4242, documents: 5);
        var hits = await index.SearchAsync(added[0], 1, cancellationToken: Ct);
        Assert.Equal((1, 1), (index.FullLoads, index.IncrementalRefreshes));
        Assert.Equal(105, spy.PagedRowsRead);
        Assert.Equal(105, index.Count);
        Assert.Equal(1.0, hits[0].Score, 1e-9);
    }

    [Fact]
    public async Task A_deleted_candidate_forces_a_full_reload_and_is_never_returned()
    {
        await using var store = await StoreAsync(new SpyStore(), count: 30, dimensions: 16);
        using var index = new InMemoryVectorIndex(store, "c", Model);
        var target = (await store.ReadVectorsAsync("c", Model, null, 100, Ct)).Items[7];
        var query = target.Vector.ToArray();
        Assert.Equal(target.ChunkId, (await index.SearchAsync(query, 1, cancellationToken: Ct))[0].ChunkId);

        var document = (await store.GetDocumentAsync(target.DocumentId, Ct))!;
        await store.DeleteDocumentsAsync("c", Source, [document.Key], Ct);
        var hits = await index.SearchAsync(query, 3, cancellationToken: Ct);
        Assert.DoesNotContain(hits, hit => hit.ChunkId == target.ChunkId);
        Assert.Equal(3, hits.Count);
        Assert.Equal(2, index.FullLoads);
        Assert.Equal(29, index.Count);
    }

    [Fact]
    public async Task A_candidate_whose_kind_changed_forces_a_full_reload()
    {
        await using var store = await StoreAsync(new SpyStore(), count: 10, dimensions: 16);
        using var index = new InMemoryVectorIndex(store, "c", Model);
        var target = (await store.ReadVectorsAsync("c", Model, null, 100, Ct)).Items[3];
        var query = target.Vector.ToArray();
        Assert.Equal(DocumentKind.Text, (await index.SearchAsync(query, 1, cancellationToken: Ct))[0].Kind);

        var document = (await store.GetDocumentAsync(target.DocumentId, Ct))!;
        await store.UpsertDocumentsAsync([Document(document.Key) with { Kind = "row-sample" }], Ct);
        var hit = (await index.SearchAsync(query, 1, cancellationToken: Ct))[0];
        Assert.Equal((target.ChunkId, "row-sample"), (hit.ChunkId, hit.Kind));
        Assert.Equal(2, index.FullLoads);
        Assert.Single(await index.SearchAsync(query, 5, new SearchFilter(["c"]) { Kinds = ["row-sample"] }, Ct));
    }

    [Fact]
    public async Task A_chunk_pending_below_the_loaded_maximum_forces_a_full_reload_when_it_gets_its_vector()
    {
        await using var store = new SpyStore();
        await store.OpenAsync(cancellationToken: Ct);
        await store.UpsertDocumentsAsync([Document("early"), Document("late")], Ct);
        var pending = (await store.GetPendingEmbeddingsPageAsync("c", Model, null, 10, Ct)).Items;
        await store.StoreEmbeddingsAsync("c", Model, [new ChunkEmbedding(pending[1].ChunkId, RandomVector(new Random(2), 8))], Ct);
        using var index = new InMemoryVectorIndex(store, "c", Model);
        Assert.Single(await index.SearchAsync(RandomVector(new Random(3), 8), 5, cancellationToken: Ct));

        var early = RandomVector(new Random(4), 8);
        await store.StoreEmbeddingsAsync("c", Model, [new ChunkEmbedding(pending[0].ChunkId, early)], Ct);
        var hits = await index.SearchAsync(early, 5, cancellationToken: Ct);
        Assert.Equal(2, hits.Count);
        Assert.Equal(pending[0].ChunkId, hits[0].ChunkId);
        Assert.Equal((2, 0), (index.FullLoads, index.IncrementalRefreshes));
    }

    [Fact]
    public async Task After_the_configured_number_of_refreshes_the_next_one_is_a_full_load()
    {
        await using var store = await StoreAsync(new SpyStore(), count: 5, dimensions: 8);
        using var index = new InMemoryVectorIndex(store, "c", Model, new InMemoryVectorIndexOptions { FullReloadAfterRefreshes = 2 });
        var query = RandomVector(new Random(5), 8);
        await index.SearchAsync(query, 1, cancellationToken: Ct);
        for (var i = 0; i < 3; i++)
        {
            await AddAndEmbedAsync(store, "more" + i, 8, seed: 100 + i);
            await index.SearchAsync(query, 1, cancellationToken: Ct);
        }
        Assert.Equal((2, 2), (index.FullLoads, index.IncrementalRefreshes));
        Assert.Equal(8, index.Count);
    }

    [Fact]
    public async Task An_idle_index_unloads_and_loads_again_on_the_next_search()
    {
        var time = new ManualTime();
        await using var store = await StoreAsync(new SpyStore(), count: 5, dimensions: 8);
        using var index = new InMemoryVectorIndex(
            store, "c", Model, new InMemoryVectorIndexOptions { IdleTimeout = TimeSpan.FromMinutes(5), TimeProvider = time });
        var query = RandomVector(new Random(6), 8);
        await index.SearchAsync(query, 1, cancellationToken: Ct);
        Assert.True(index.LoadedBytes > 5 * 8);

        time.Advance(TimeSpan.FromMinutes(4));
        Assert.False(index.UnloadIfIdle());
        time.Advance(TimeSpan.FromMinutes(2));
        Assert.True(index.UnloadIfIdle());
        Assert.False(index.IsLoaded);
        Assert.Equal(0, index.LoadedBytes);
        Assert.Single(await index.SearchAsync(query, 1, cancellationToken: Ct));
        Assert.Equal(2, index.FullLoads);
    }

    [Fact]
    public async Task The_trimmer_unloads_idle_indexes_and_everything_under_memory_pressure()
    {
        var time = new ManualTime();
        var pressure = false;
        await using var store = await StoreAsync(new SpyStore(), count: 5, dimensions: 8);
        var options = new InMemoryVectorIndexOptions { IdleTimeout = TimeSpan.FromMinutes(5), TimeProvider = time };
        using var idle = new InMemoryVectorIndex(store, "c", Model, options);
        using var busy = new InMemoryVectorIndex(store, "c", Model, options);
        using var trimmer = new VectorIndexTrimmer(() => pressure);
        trimmer.Register(idle);
        trimmer.Register(busy);
        var query = RandomVector(new Random(7), 8);
        await idle.SearchAsync(query, 1, cancellationToken: Ct);
        time.Advance(TimeSpan.FromMinutes(6));
        await busy.SearchAsync(query, 1, cancellationToken: Ct);

        Assert.Equal(1, trimmer.Tick());
        Assert.False(idle.IsLoaded);
        Assert.True(busy.IsLoaded);
        pressure = true;
        Assert.Equal(1, trimmer.Tick());
        Assert.False(busy.IsLoaded);
        Assert.Equal(0, trimmer.Trim(VectorIndexTrimReason.MemoryPressure));
    }

    private static async Task<SpyStore> StoreAsync(SpyStore store, int count, int dimensions)
    {
        await store.OpenAsync(cancellationToken: Ct);
        await store.UpsertDocumentsAsync([.. Enumerable.Range(0, count).Select(i => Document("doc-" + i))], Ct);
        var random = new Random(42);
        var pending = (await store.GetPendingEmbeddingsPageAsync("c", Model, null, 10_000, Ct)).Items;
        await store.StoreEmbeddingsAsync("c", Model, [.. pending.Select(p => new ChunkEmbedding(p.ChunkId, RandomVector(random, dimensions)))], Ct);
        return store;
    }

    private static async Task<float[][]> AddAndEmbedAsync(IndexStoreBase store, string prefix, int dimensions, int seed, int documents = 1)
    {
        await store.UpsertDocumentsAsync([.. Enumerable.Range(0, documents).Select(i => Document(prefix + i))], Ct);
        var random = new Random(seed);
        var pending = (await store.GetPendingEmbeddingsPageAsync("c", Model, null, 10_000, Ct)).Items;
        var vectors = pending.Select(_ => RandomVector(random, dimensions)).ToArray();
        await store.StoreEmbeddingsAsync("c", Model, [.. pending.Select((p, i) => new ChunkEmbedding(p.ChunkId, vectors[i]))], Ct);
        return vectors;
    }

    private static IndexDocument Document(string key) => new()
    {
        CollectionId = "c",
        SourceId = Source,
        Key = key,
        Kind = DocumentKind.Text,
        ContentHash = ContentHash.Compute(key),
        AnalyzerFingerprint = "a",
        Chunks = [new DocumentChunk(0, key)],
    };

    private static float[] RandomVector(Random random, int dimensions) =>
        [.. Enumerable.Range(0, dimensions).Select(_ => (float)(random.NextDouble() * 2 - 1))];

    private static double Cosine(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
    {
        double dot = 0, na = 0, nb = 0;
        for (var i = 0; i < a.Length; i++)
        {
            dot += (double)a[i] * b[i];
            na += (double)a[i] * a[i];
            nb += (double)b[i] * b[i];
        }
        return dot / (Math.Sqrt(na) * Math.Sqrt(nb));
    }

    /// <summary>The in-memory store counting the vector rows read by pages (single-row reads of the emulated lookup excluded).</summary>
    private sealed class SpyStore : InMemoryIndexStore
    {
        private int _pagedRowsRead;

        public CapabilityLevel VectorRead { get; init; } = CapabilityLevel.Emulated;

        public override StoreCapabilities Capabilities => StoreCapabilities.Defaults with { VectorRead = VectorRead };

        public int PagedRowsRead => Volatile.Read(ref _pagedRowsRead);

        protected override async ValueTask<VectorPage> ReadVectorsCoreAsync(
            string collectionId, string model, long? afterChunkId, int limit, CancellationToken cancellationToken)
        {
            var page = await base.ReadVectorsCoreAsync(collectionId, model, afterChunkId, limit, cancellationToken);
            if (limit > 1)
            {
                Interlocked.Add(ref _pagedRowsRead, page.Items.Count);
            }
            return page;
        }
    }

    private sealed class ManualTime : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }
}
