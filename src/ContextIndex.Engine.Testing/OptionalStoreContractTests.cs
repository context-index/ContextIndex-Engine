// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine;
using ContextIndex.Engine.Storage;
using ContextIndex.Engine.Vectors;
using Xunit;

namespace ContextIndex.Engine.Testing;

/// <summary>
/// OPTIONAL store contract tests, per feature: Native or Emulated → the feature works; NoOp → the call succeeds and
/// changes nothing; NotSupported → the member throws only <see cref="StoreFeatureNotSupportedException"/> and indexing, search and
/// deletion still work. Plus the capability consistency check.
/// </summary>
/// <remarks>
/// With a native streamed write one test measures the memory of the whole process. Put the derived class into a collection with
/// <c>DisableParallelization</c>, so that the memory of other tests does not count.
/// </remarks>
public abstract class OptionalStoreContractTests<TFactory> : StoreTestBase<TFactory>
    where TFactory : IStoreFactory, new()
{
    [Fact]
    public void Capabilities_are_consistent_with_the_overridden_members()
    {
        var store = CreateStore();
        Assert.Empty(StoreCapabilityChecks.FindInconsistencies(store));
    }

    [Fact]
    public async Task The_store_id_survives_reopening_and_changes_only_by_renewal_or_reset()
    {
        string id;
        await using (var store = CreateStore())
        {
            if (!store.Capabilities.IsCallable(StoreFeature.InstanceId))
            {
                return;
            }
            id = (await store.OpenAsync(cancellationToken: Ct)).InstanceId!;
            Assert.Matches("^[0-9a-f]{32}$", id);
            await WriteAsync(store, Doc("a"));
        }
        foreach (var mode in new[] { StoreOpenMode.ReadOnly, StoreOpenMode.ReadWrite })
        {
            await using var store = CreateStore();
            var info = await store.OpenAsync(mode, cancellationToken: Ct);
            Assert.Equal(id, info.InstanceId);
            Assert.Null(info.PreviousInstanceId);
            Assert.False(info.IsSealed);
        }
        await using (var other = CreateStore("other"))
        {
            Assert.NotEqual(id, (await other.OpenAsync(cancellationToken: Ct)).InstanceId);
        }
        string renewed;
        await using (var store = CreateStore())
        {
            await store.OpenAsync(cancellationToken: Ct);
            renewed = await store.RenewInstanceIdAsync(Ct);
            Assert.NotEqual(id, renewed);
            Assert.NotNull(await store.FindDocumentAsync(CollectionA, SourceA, "a", Ct));
        }
        if (await Factory.MarkSchemaOutdatedAsync("main", Ct))
        {
            await using var store = CreateStore();
            var info = await store.OpenAsync(cancellationToken: Ct);
            Assert.True(info.WasReset);
            Assert.Equal(renewed, info.PreviousInstanceId);
            Assert.NotNull(info.InstanceId);
            Assert.NotEqual(renewed, info.InstanceId);
        }
    }

    [Fact]
    public async Task NotSupported_members_throw_only_the_feature_exception_and_the_core_still_works()
    {
        var store = await OpenStoreAsync();
        await WriteAsync(store, Doc("a", ["alpha"]));
        await EmbedAllAsync(store);
        var calls = new Dictionary<StoreFeature, Func<Task>>
        {
            [StoreFeature.StreamedWrite] = async () =>
                await store.UpsertStreamedDocumentAsync(Doc("s") with { Chunks = [] }, AsyncChunks("x"), Ct),
            [StoreFeature.BulkVectorLoad] = async () =>
            {
                await foreach (var _ in store.LoadVectorsAsync(CollectionA, Model, Ct))
                {
                }
            },
            [StoreFeature.VectorSearch] = async () =>
                await store.SearchVectorsAsync(new VectorQuery(Model, Vector(1), 5, new SearchFilter([CollectionA])), Ct),
            [StoreFeature.VectorIndexMaintenance] = async () => await store.MaintainVectorIndexAsync(CollectionA, Model, Ct),
            [StoreFeature.PruneEmbeddings] = async () => await store.PruneEmbeddingsAsync([Model], Ct),
            [StoreFeature.Deduplication] = async () => await store.ReuseEmbeddingsAsync(CollectionA, Model, Ct),
            [StoreFeature.Generation] = async () => await store.GetGenerationAsync(CollectionA, Ct),
            [StoreFeature.Sweep] = async () => await store.BeginRunAsync(CollectionA, SourceA, Ct),
            [StoreFeature.Statistics] = async () => await store.GetStatisticsAsync(CollectionA, Ct),
            [StoreFeature.ReadSnapshot] = async () => await store.BeginReadSnapshotAsync(CollectionA, Ct),
            [StoreFeature.Transfer] = async () => await store.ExportAsync(CollectionA, new ListExportWriter(), Ct),
            [StoreFeature.Graph] = async () => await store.GetGraphAsync(CollectionA, Ct),
            [StoreFeature.VectorRead] = async () => await store.GetVectorsAsync(CollectionA, Model, [1], Ct),
            [StoreFeature.InstanceId] = async () => await store.RenewInstanceIdAsync(Ct),
            [StoreFeature.Facts] = async () => await store.FindFactsAsync(new Facts.FactQuery(new SearchFilter([CollectionA])), Ct),
            [StoreFeature.KeyPrefixSearch] = async () => await store.FindDocumentIdsAsync(CollectionA, "a", cancellationToken: Ct),
            [StoreFeature.CollectionList] = async () => await store.ListCollectionsAsync(Ct),
            [StoreFeature.CollectionEmbeddingPrune] = async () => await store.PruneModelEmbeddingsAsync(CollectionA, Model, Ct),
        };
        Assert.Equal(Enum.GetValues<StoreFeature>().Length, calls.Count);
        foreach (var (feature, call) in calls.Where(c => store.Capabilities.Get(c.Key) == CapabilityLevel.NotSupported))
        {
            var error = await Assert.ThrowsAsync<StoreFeatureNotSupportedException>(call);
            Assert.Equal(feature, error.Feature);
        }
        Assert.Single(await store.KeywordSearchAsync(new KeywordQuery("alpha", ["alpha"], new SearchFilter([CollectionA])), Ct));
        Assert.Equal(1, await store.DeleteDocumentsAsync(CollectionA, SourceA, ["a"], Ct));
    }

    [Fact]
    public async Task Streamed_write_round_trips_and_rejects_bad_ordinals()
    {
        var store = await OpenStoreAsync();
        if (!store.Capabilities.IsCallable(StoreFeature.StreamedWrite))
        {
            return;
        }
        var result = await store.UpsertStreamedDocumentAsync(
            Doc("streamed") with { Chunks = [] }, AsyncChunks("one", "two", "three"), Ct);
        Assert.Equal(1, result.Written);
        var stored = (await store.FindDocumentAsync(CollectionA, SourceA, "streamed", Ct))!;
        Assert.Equal(3, stored.ChunkCount);
        Assert.Equal(["one", "two", "three"], (await ChunksOfAsync(store, stored.Id)).Select(c => c.Text));

        var rejected = await store.UpsertStreamedDocumentAsync(Doc("bad") with { Chunks = [] }, BadOrdinals(), Ct);
        Assert.Equal(EngineMessageCodes.ChunkOrdinalsInvalid, Assert.Single(rejected.Rejected).Reason.Code);
        Assert.Null(await store.FindDocumentAsync(CollectionA, SourceA, "bad", Ct));

        var withChunks = await store.UpsertStreamedDocumentAsync(Doc("header with chunks"), AsyncChunks("x"), Ct);
        Assert.Equal(EngineMessageCodes.DocumentInvalid, Assert.Single(withChunks.Rejected).Reason.Code);
    }

    [Fact]
    public async Task Native_streamed_write_keeps_memory_bounded()
    {
        var store = await OpenStoreAsync();
        if (store.Capabilities.StreamedWrite != CapabilityLevel.Native)
        {
            return;
        }
        // About 96 MB of chunk text (UTF-16) arrives as a stream; a bounded write holds none of the early chunks at its end and
        // its live heap grows by less than half of the stream.
        var measurement = await StreamedWriteProbe.MeasureAsync(
            store, Doc("large streamed") with { Chunks = [] }, chunkCount: 12_000, chunkLength: 4_000, Ct);
        Assert.Equal(1, measurement.Result.Written);
        Assert.True(measurement.IsBounded(), measurement.ToString());
        var stored = (await store.FindDocumentAsync(CollectionA, SourceA, "large streamed", Ct))!;
        Assert.Equal(12_000, stored.ChunkCount);
    }

    [Fact]
    public async Task Vector_read_by_chunk_id_equals_the_paged_read()
    {
        var store = await OpenStoreAsync();
        if (!store.Capabilities.IsCallable(StoreFeature.VectorRead))
        {
            return;
        }
        await WriteAsync(store, Doc("a", ["one", "two", "three"]), Doc("b", ["four"], kind: "row-sample", language: "ar"));
        await WriteAsync(store, Doc("other", ["x"], collectionId: CollectionB));
        await EmbedAllAsync(store);
        await EmbedAllAsync(store, CollectionB);
        var paged = (await store.ReadVectorsAsync(CollectionA, Model, null, 100, Ct)).Items;
        var otherCollection = (await store.ReadVectorsAsync(CollectionB, Model, null, 100, Ct)).Items.Single().ChunkId;
        long[] requested = [paged[3].ChunkId, 999_999, paged[0].ChunkId, otherCollection, paged[2].ChunkId];
        var read = await store.GetVectorsAsync(CollectionA, Model, requested, Ct);
        Assert.Equal([paged[3].ChunkId, paged[0].ChunkId, paged[2].ChunkId], read.Select(v => v.ChunkId));
        foreach (var vector in read)
        {
            var expected = paged.Single(p => p.ChunkId == vector.ChunkId);
            Assert.Equal(expected.DocumentId, vector.DocumentId);
            Assert.Equal(expected.SourceId, vector.SourceId);
            Assert.Equal(expected.Kind, vector.Kind);
            Assert.Equal(expected.Language, vector.Language);
            Assert.Equal(expected.Vector.ToArray(), vector.Vector.ToArray());
        }
        Assert.Empty(await store.GetVectorsAsync(CollectionA, "another-model", [paged[0].ChunkId], Ct));
        Assert.Empty(await store.GetVectorsAsync(CollectionA, Model, [], Ct));
    }

    [Fact]
    public async Task Bulk_load_equals_the_paged_read()
    {
        var store = await OpenStoreAsync();
        if (!store.Capabilities.IsCallable(StoreFeature.BulkVectorLoad))
        {
            return;
        }
        await WriteAsync(store, [.. Enumerable.Range(0, 30).Select(i => Doc($"d{i}", [$"a {i}", $"b {i}"]))]);
        await EmbedAllAsync(store);
        var loaded = new List<StoredVector>();
        await foreach (var vector in store.LoadVectorsAsync(CollectionA, Model, Ct))
        {
            loaded.Add(vector);
        }
        var paged = new List<StoredVector>();
        long? cursor = null;
        do
        {
            var page = await store.ReadVectorsAsync(CollectionA, Model, cursor, 11, Ct);
            paged.AddRange(page.Items);
            cursor = page.NextCursor;
        }
        while (cursor is not null);
        Assert.Equal(60, loaded.Count);
        Assert.Equal(paged.Select(v => v.ChunkId), loaded.Select(v => v.ChunkId));
        Assert.All(loaded.Zip(paged), pair => Assert.Equal(pair.Second.Vector.ToArray(), pair.First.Vector.ToArray()));
    }

    [Fact]
    public async Task Native_vector_search_equals_exact_search_within_epsilon()
    {
        var store = await OpenStoreAsync();
        if (!store.Capabilities.IsCallable(StoreFeature.VectorSearch))
        {
            return;
        }
        await WriteAsync(store, [.. Enumerable.Range(0, 200).Select(i => Doc($"d{i}", [$"text {i}"], sourceId: i % 2 == 0 ? SourceA : SourceB))]);
        await EmbedAllAsync(store, dimensions: 32);
        var all = new List<StoredVector>();
        await foreach (var vector in store.LoadVectorsAsync(CollectionA, Model, Ct))
        {
            all.Add(vector);
        }
        var recallSum = 0.0;
        for (var q = 0; q < 10; q++)
        {
            var query = Vector(10_000 + q, 32);
            var exact = all.OrderByDescending(v => Cosine(query, v.Vector.Span)).ThenBy(v => v.ChunkId).Take(10).Select(v => v.ChunkId).ToHashSet();
            var hits = await store.SearchVectorsAsync(new VectorQuery(Model, query, 10, new SearchFilter([CollectionA])), Ct);
            Assert.Equal(10, hits.Count);
            recallSum += hits.Count(h => exact.Contains(h.ChunkId)) / 10.0;
            foreach (var hit in hits)
            {
                Assert.Equal(Cosine(query, all.Single(v => v.ChunkId == hit.ChunkId).Vector.Span), hit.Score, 0.05);
            }
        }
        Assert.True(recallSum / 10 >= 0.9, $"recall@10 was {recallSum / 10:0.00}");

        var filtered = await store.SearchVectorsAsync(
            new VectorQuery(Model, Vector(5, 32), 10, new SearchFilter([CollectionA]) { SourceIds = [SourceB] }), Ct);
        Assert.All(filtered, hit => Assert.Equal(SourceB, hit.SourceId));
        Assert.Empty(await store.SearchVectorsAsync(new VectorQuery(Model, Vector(5, 32), 10, new SearchFilter([CollectionB])), Ct));
    }

    [Fact]
    public async Task Vector_search_sees_new_vectors_after_writes()
    {
        var store = await OpenStoreAsync();
        if (!store.Capabilities.IsCallable(StoreFeature.VectorSearch))
        {
            return;
        }
        await WriteAsync(store, Doc("a", ["alpha"]));
        await EmbedAllAsync(store);
        Assert.Single(await store.SearchVectorsAsync(new VectorQuery(Model, Vector(1), 10, new SearchFilter([CollectionA])), Ct));
        await WriteAsync(store, Doc("b", ["beta"]));
        await EmbedAllAsync(store);
        Assert.Equal(2, (await store.SearchVectorsAsync(new VectorQuery(Model, Vector(1), 10, new SearchFilter([CollectionA])), Ct)).Count);
        await store.DeleteDocumentsAsync(CollectionA, SourceA, ["a"], Ct);
        Assert.Single(await store.SearchVectorsAsync(new VectorQuery(Model, Vector(1), 10, new SearchFilter([CollectionA])), Ct));
    }

    [Fact]
    public async Task Vector_index_maintenance_succeeds_and_changes_no_result()
    {
        var store = await OpenStoreAsync();
        if (!store.Capabilities.IsCallable(StoreFeature.VectorIndexMaintenance))
        {
            return;
        }
        await WriteAsync(store, Doc("a", ["alpha"]), Doc("b", ["beta"]));
        await EmbedAllAsync(store);
        var before = await VectorSearchAsync(store, Vector(3), new SearchFilter([CollectionA]));
        await store.MaintainVectorIndexAsync(CollectionA, Model, Ct);
        var after = await VectorSearchAsync(store, Vector(3), new SearchFilter([CollectionA]));
        Assert.Equal(before.Select(h => h.ChunkId), after.Select(h => h.ChunkId));
    }

    [Fact]
    public async Task Prune_removes_vectors_of_inactive_models_or_changes_nothing_when_NoOp()
    {
        var store = await OpenStoreAsync();
        var level = store.Capabilities.PruneEmbeddings;
        if (level == CapabilityLevel.NotSupported)
        {
            return;
        }
        await WriteAsync(store, Doc("a", ["alpha", "beta"]));
        await EmbedAllAsync(store);
        var chunks = (await store.GetPendingEmbeddingsPageAsync(CollectionA, "old-model", null, 10, Ct)).Items;
        await store.StoreEmbeddingsAsync(CollectionA, "old-model", [.. chunks.Select(c => new ChunkEmbedding(c.ChunkId, Vector(9)))], Ct);

        var removed = await store.PruneEmbeddingsAsync([Model], Ct);
        var oldVectors = (await store.ReadVectorsAsync(CollectionA, "old-model", null, 10, Ct)).Items;
        if (level == CapabilityLevel.NoOp)
        {
            Assert.Equal(0, removed);
            Assert.Equal(2, oldVectors.Count);
        }
        else
        {
            Assert.Equal(2, removed);
            Assert.Empty(oldVectors);
        }
        Assert.Equal(2, (await store.ReadVectorsAsync(CollectionA, Model, null, 10, Ct)).Items.Count);
    }

    [Fact]
    public async Task Collections_with_documents_are_listed_once_in_ordinal_order()
    {
        var store = await OpenStoreAsync();
        if (!store.Capabilities.IsCallable(StoreFeature.CollectionList))
        {
            return;
        }
        Assert.Empty(await store.ListCollectionsAsync(Ct));
        // Ids are told apart by case and may hold any character a collection id allows.
        string[] ids = [CollectionB, CollectionA, "Collection-A", "a'b\"c; --", "ünïcode \U0001F4C1", "\uE000"];
        foreach (var id in ids)
        {
            await WriteAsync(store, Doc("one", ["alpha"], id), Doc("two", ["beta"], id, SourceB));
        }
        await store.SetMetaAsync("engine.collection.only-meta", "x", Ct);
        Assert.Equal(ids.Order(StringComparer.Ordinal), await store.ListCollectionsAsync(Ct));

        await store.DeleteDocumentsAsync(CollectionA, SourceA, ["one"], Ct);
        Assert.Contains(CollectionA, await store.ListCollectionsAsync(Ct));
        await store.DeleteSourceAsync(CollectionA, SourceB, Ct);
        Assert.DoesNotContain(CollectionA, await store.ListCollectionsAsync(Ct));
        foreach (var id in ids)
        {
            await store.DeleteCollectionAsync(id, Ct);
        }
        Assert.Empty(await store.ListCollectionsAsync(Ct));
    }

    [Fact]
    public async Task A_collection_with_only_a_graph_is_listed_and_a_read_only_store_lists()
    {
        var writer = await OpenStoreAsync();
        if (!writer.Capabilities.IsCallable(StoreFeature.CollectionList))
        {
            return;
        }
        await WriteAsync(writer, Doc("a", ["alpha"]));
        List<string> expected = [CollectionA];
        if (writer.Capabilities.IsCallable(StoreFeature.Graph))
        {
            await writer.ReplaceGraphAsync(CollectionB, new GraphData([new GraphNode("n", "type", "N")], []), Ct);
            expected.Add(CollectionB);
        }
        await writer.DisposeAsync();

        var store = await OpenStoreAsync(mode: StoreOpenMode.ReadOnly);
        Assert.Equal(expected, await store.ListCollectionsAsync(Ct));
    }

    [Fact]
    public async Task Pruning_a_model_of_a_collection_removes_only_those_vectors()
    {
        var store = await OpenStoreAsync();
        if (!store.Capabilities.IsCallable(StoreFeature.CollectionEmbeddingPrune))
        {
            return;
        }
        await WriteAsync(store, Doc("a", ["alpha", "beta"]), Doc("b", ["gamma"], CollectionB));
        foreach (var collectionId in new[] { CollectionA, CollectionB })
        {
            await EmbedAllAsync(store, collectionId);
            var chunks = (await store.GetPendingEmbeddingsPageAsync(collectionId, "old-model", null, 10, Ct)).Items;
            await store.StoreEmbeddingsAsync(
                collectionId, "old-model", [.. chunks.Select(c => new ChunkEmbedding(c.ChunkId, Vector(9)))], Ct);
        }
        var hasGeneration = store.Capabilities.IsCallable(StoreFeature.Generation);
        var generationA = hasGeneration ? await store.GetGenerationAsync(CollectionA, Ct) : 0;
        var generationB = hasGeneration ? await store.GetGenerationAsync(CollectionB, Ct) : 0;

        Assert.Equal(0, await store.PruneModelEmbeddingsAsync(CollectionA, "unknown-model", Ct));
        Assert.Equal(0, await store.PruneModelEmbeddingsAsync("unknown-collection", "old-model", Ct));
        Assert.Equal(0, await store.PruneModelEmbeddingsAsync(CollectionA, "OLD-MODEL", Ct));
        if (hasGeneration)
        {
            Assert.Equal(generationA, await store.GetGenerationAsync(CollectionA, Ct));
        }

        Assert.Equal(2, await store.PruneModelEmbeddingsAsync(CollectionA, "old-model", Ct));

        Assert.Empty((await store.ReadVectorsAsync(CollectionA, "old-model", null, 10, Ct)).Items);
        Assert.Equal(2, (await store.ReadVectorsAsync(CollectionA, Model, null, 10, Ct)).Items.Count);
        Assert.Single((await store.ReadVectorsAsync(CollectionB, "old-model", null, 10, Ct)).Items);
        Assert.Single((await store.ReadVectorsAsync(CollectionB, Model, null, 10, Ct)).Items);
        Assert.Equal(2, (await store.GetPendingEmbeddingsPageAsync(CollectionA, "old-model", null, 10, Ct)).Items.Count);
        Assert.Equal(2, (await ListAllAsync(store, new DocumentListQuery(CollectionA))).Single().ChunkCount);
        if (hasGeneration)
        {
            Assert.True(await store.GetGenerationAsync(CollectionA, Ct) > generationA);
            Assert.Equal(generationB, await store.GetGenerationAsync(CollectionB, Ct));
        }
        Assert.Equal(0, await store.PruneModelEmbeddingsAsync(CollectionA, "old-model", Ct));
    }

    [Fact]
    public async Task A_search_does_not_find_a_pruned_vector_and_the_next_embedding_brings_it_back()
    {
        var store = await OpenStoreAsync();
        if (!store.Capabilities.IsCallable(StoreFeature.CollectionEmbeddingPrune))
        {
            return;
        }
        await WriteAsync(store, Doc("a", ["alpha", "beta"]));
        await EmbedAllAsync(store);
        // Searching first loads whatever the store or the engine keeps in memory.
        var filter = new SearchFilter([CollectionA]);
        Assert.Equal(2, (await VectorSearchAsync(store, Vector(3), filter)).Count);

        Assert.Equal(2, await store.PruneModelEmbeddingsAsync(CollectionA, Model, Ct));
        Assert.Empty(await VectorSearchAsync(store, Vector(3), filter));

        await EmbedAllAsync(store);
        Assert.Equal(2, (await VectorSearchAsync(store, Vector(3), filter)).Count);
    }

    [Fact]
    public async Task Listing_and_pruning_check_their_arguments_and_cancellation()
    {
        var store = await OpenStoreAsync();
        await Assert.ThrowsAsync<EngineValidationException>(async () => await store.PruneModelEmbeddingsAsync("", Model, Ct));
        await Assert.ThrowsAsync<ArgumentException>(async () => await store.PruneModelEmbeddingsAsync(CollectionA, "", Ct));
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await store.ListCollectionsAsync(cancelled.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await store.PruneModelEmbeddingsAsync(CollectionA, Model, cancelled.Token));
    }

    [Fact]
    public async Task Deduplication_reuses_vectors_of_identical_text()
    {
        var store = await OpenStoreAsync();
        if (!store.Capabilities.IsCallable(StoreFeature.Deduplication))
        {
            return;
        }
        await WriteAsync(store, Doc("a", ["same text", "unique a"]));
        await EmbedAllAsync(store);
        await WriteAsync(store, Doc("b", ["same text", "unique b"]));
        Assert.Equal(1, await store.ReuseEmbeddingsAsync(CollectionA, Model, Ct));
        var pending = (await store.GetPendingEmbeddingsPageAsync(CollectionA, Model, null, 10, Ct)).Items;
        Assert.Equal("unique b", Assert.Single(pending).Text);
        Assert.Equal(0, await store.ReuseEmbeddingsAsync(CollectionA, Model, Ct));
    }

    [Fact]
    public async Task Deduplication_needs_the_same_title_and_headings()
    {
        var store = await OpenStoreAsync();
        if (!store.Capabilities.IsCallable(StoreFeature.Deduplication))
        {
            return;
        }
        static IndexDocument With(string key, string? title, params string[]? headings) =>
            Doc(key) with { Title = title, Chunks = [new DocumentChunk(0, "same text") { HeadingPath = headings }] };
        await WriteAsync(store, With("embedded", "Guide", "Orders"));
        await EmbedAllAsync(store);
        await WriteAsync(store, With("equal", "Guide", "Orders"), With("title", "Manual", "Orders"), With("heading", "Guide", "Returns"), With("none", null, null));
        Assert.Equal(1, await store.ReuseEmbeddingsAsync(CollectionA, Model, Ct));
        Assert.Equal(3, (await store.GetPendingEmbeddingsPageAsync(CollectionA, Model, null, 10, Ct)).Items.Count);
    }

    [Fact]
    public async Task Generation_rises_on_every_committed_write_and_not_on_reads()
    {
        var store = await OpenStoreAsync();
        if (!store.Capabilities.IsCallable(StoreFeature.Generation))
        {
            return;
        }
        var last = await store.GetGenerationAsync(CollectionA, Ct);
        async Task AssertRisesAsync(Func<Task> write)
        {
            await write();
            var next = await store.GetGenerationAsync(CollectionA, Ct);
            Assert.True(next > last, $"generation {next} did not rise above {last}");
            last = next;
        }
        await AssertRisesAsync(async () => await WriteAsync(store, Doc("a", ["alpha"])));
        await AssertRisesAsync(async () => await store.UpdateRevisionsAsync(CollectionA, [new RevisionUpdate(SourceA, "a", "t")], Ct));
        await AssertRisesAsync(async () => await EmbedAllAsync(store));
        await AssertRisesAsync(async () => await store.DeleteDocumentsAsync(CollectionA, SourceA, ["a"], Ct));
        await AssertRisesAsync(async () => await WriteAsync(store, Doc("b", ["beta"])));
        await AssertRisesAsync(async () => await store.DeleteCollectionAsync(CollectionA, Ct));

        await store.FindDocumentAsync(CollectionA, SourceA, "b", Ct);
        await store.ListDocumentsAsync(new DocumentListQuery(CollectionA), Ct);
        Assert.Equal(last, await store.GetGenerationAsync(CollectionA, Ct));
        var other = await store.GetGenerationAsync(CollectionB, Ct);
        await WriteAsync(store, Doc("c", ["gamma"]));
        Assert.Equal(other, await store.GetGenerationAsync(CollectionB, Ct));
    }

    [Fact]
    public async Task Sweep_removes_unseen_documents_and_keeps_documents_written_during_the_run()
    {
        var store = await OpenStoreAsync();
        if (!store.Capabilities.IsCallable(StoreFeature.Sweep))
        {
            return;
        }
        await WriteAsync(store, Doc("keep"), Doc("drop"), Doc("other source", ["x"], sourceId: SourceB));
        var run = await store.BeginRunAsync(CollectionA, SourceA, Ct);
        await store.MarkSeenAsync(run, ["keep", "never existed"], Ct);
        await WriteAsync(store, Doc("new during run"));
        var removed = await store.RemoveUnseenAsync(run, Ct);

        if (store.Capabilities.Sweep == CapabilityLevel.NoOp)
        {
            Assert.Equal(0, removed);
            return;
        }
        Assert.Equal(1, removed);
        Assert.Equal(["keep", "new during run"],
            (await store.GetDocumentStatesAsync(CollectionA, SourceA, Ct)).Select(s => s.Key).Order(StringComparer.Ordinal));
        Assert.Single(await store.GetDocumentStatesAsync(CollectionA, SourceB, Ct));

        var second = await store.BeginRunAsync(CollectionA, SourceA, Ct);
        Assert.Equal(2, await store.RemoveUnseenAsync(second, Ct));
    }

    [Fact]
    public async Task Statistics_count_documents_and_chunks()
    {
        var store = await OpenStoreAsync();
        if (!store.Capabilities.IsCallable(StoreFeature.Statistics))
        {
            return;
        }
        await WriteAsync(store, Doc("a", ["1", "2", "3"]), Doc("b", ["4"]), Doc("c", ["5"], collectionId: CollectionB));
        await EmbedAllAsync(store);
        var statistics = await store.GetStatisticsAsync(CollectionA, Ct);
        Assert.Equal(2, statistics.Documents);
        Assert.Equal(4, statistics.Chunks);
        if (store.Capabilities.Statistics == CapabilityLevel.Native)
        {
            Assert.Equal(4, statistics.Vectors);
            Assert.True(statistics.SizeBytes > 0);
        }
    }

    [Fact]
    public async Task Read_snapshot_reports_a_moved_generation()
    {
        var store = await OpenStoreAsync();
        if (!store.Capabilities.IsCallable(StoreFeature.ReadSnapshot))
        {
            return;
        }
        await WriteAsync(store, Doc("a"));
        await using var snapshot = await store.BeginReadSnapshotAsync(CollectionA, Ct);
        Assert.True(await snapshot.IsCurrentAsync(Ct));
        await store.FindDocumentAsync(CollectionA, SourceA, "a", Ct);
        Assert.True(await snapshot.IsCurrentAsync(Ct));
        await WriteAsync(store, Doc("b"));
        Assert.False(await snapshot.IsCurrentAsync(Ct));
    }

    [Fact]
    public async Task Emulated_read_snapshot_reads_from_the_store_itself()
    {
        var store = await OpenStoreAsync();
        if (store.Capabilities.ReadSnapshot != CapabilityLevel.Emulated)
        {
            return;
        }
        await WriteAsync(store, Doc("a"));
        var snapshot = await store.BeginReadSnapshotAsync(CollectionA, Ct);
        Assert.Same(store, snapshot.Reader);
        Assert.Equal(await store.GetGenerationAsync(CollectionA, Ct), snapshot.Generation);
        await snapshot.DisposeAsync();
        await snapshot.DisposeAsync();
        Assert.False(await snapshot.IsCurrentAsync(Ct));
        Assert.NotNull(await store.FindDocumentAsync(CollectionA, SourceA, "a", Ct));
    }

    [Fact]
    public async Task Native_read_snapshot_hides_later_writes_from_every_read_member()
    {
        var store = await OpenStoreAsync();
        if (store.Capabilities.ReadSnapshot != CapabilityLevel.Native)
        {
            return;
        }
        await WriteAsync(store,
            Doc("a", ["alpha one", "alpha two"]) with
            {
                Chunks = [new DocumentChunk(0, "alpha one") { HeadingPath = ["H1"] }, new DocumentChunk(1, "alpha two") { HeadingPath = ["H2"] }],
            },
            Doc("b", ["alpha three"], sourceId: SourceB));
        await EmbedAllAsync(store);
        await WriteAsync(store, Doc("pending", ["alpha four"]));
        await store.SetMetaAsync("host", "before", Ct);
        var before = await ReadEverythingAsync(store);

        await using (var snapshot = await store.BeginReadSnapshotAsync(CollectionA, Ct))
        {
            Assert.Equal(before, await ReadEverythingAsync(snapshot.Reader));

            // A writer is not blocked by the snapshot: every kind of write commits while it is held.
            await WriteWhileHeldAsync(store).WaitAsync(TimeSpan.FromMinutes(1), Ct);

            Assert.Equal(before, await ReadEverythingAsync(snapshot.Reader));
            Assert.False(await snapshot.IsCurrentAsync(Ct));
            Assert.NotEqual(snapshot.Generation, await store.GetGenerationAsync(CollectionA, Ct));
            Assert.Equal(snapshot.Generation, await snapshot.Reader.GetGenerationAsync(CollectionA, Ct));
            Assert.NotEqual(before, await ReadEverythingAsync(store));
        }
        await using var next = await store.BeginReadSnapshotAsync(CollectionA, Ct);
        Assert.True(await next.IsCurrentAsync(Ct));
        Assert.Equal(await ReadEverythingAsync(store), await ReadEverythingAsync(next.Reader));
    }

    [Fact]
    public async Task Native_read_snapshot_stays_consistent_under_a_steady_writer()
    {
        var store = await OpenStoreAsync();
        if (store.Capabilities.ReadSnapshot != CapabilityLevel.Native)
        {
            return;
        }
        // Every write keeps "left" and "right" at the same number, so any mix of two states is visible.
        Task WritePairAsync(int i) => WriteAsync(store, Doc("left", [$"n{i}"]), Doc("right", [$"n{i}"]));
        await WritePairAsync(0);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var written = 0;
        var writer = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                await WritePairAsync(written + 1);
                Interlocked.Increment(ref written);
            }
        }, Ct);
        for (var round = 0; round < 20; round++)
        {
            await using var snapshot = await store.BeginReadSnapshotAsync(CollectionA, Ct);
            var left = (await snapshot.Reader.FindDocumentAsync(CollectionA, SourceA, "left", Ct))!;
            var leftText = await snapshot.Reader.GetDocumentContentAsync(left.Id, Ct);
            var seen = Volatile.Read(ref written);
            while (Volatile.Read(ref written) == seen && !writer.IsCompleted)
            {
                await Task.Delay(1, Ct);
            }
            var right = (await snapshot.Reader.FindDocumentAsync(CollectionA, SourceA, "right", Ct))!;
            Assert.Equal(leftText, await snapshot.Reader.GetDocumentContentAsync(right.Id, Ct));
        }
        await stop.CancelAsync();
        await writer;
    }

    [Fact]
    public async Task Native_read_snapshot_reader_serves_concurrent_and_nested_reads()
    {
        var store = await OpenStoreAsync();
        if (store.Capabilities.ReadSnapshot != CapabilityLevel.Native)
        {
            return;
        }
        await WriteAsync(store, [.. Enumerable.Range(0, 20).Select(i => Doc($"d{i}", [$"text {i}"]))]);
        await EmbedAllAsync(store);
        await using var snapshot = await store.BeginReadSnapshotAsync(CollectionA, Ct);
        var reader = snapshot.Reader;
        var found = await Task.WhenAll(Enumerable.Range(0, 20)
            .Select(i => Task.Run(async () => await reader.FindDocumentAsync(CollectionA, SourceA, $"d{i}", Ct), Ct)));
        Assert.Equal(Enumerable.Range(0, 20).Select(i => $"d{i}"), found.Select(d => d!.Key));

        async Task<int> ReadInsideTheVectorStreamAsync()
        {
            var count = 0;
            await foreach (var vector in reader.LoadVectorsAsync(CollectionA, Model, Ct))
            {
                Assert.NotNull(await reader.GetDocumentAsync(vector.DocumentId, Ct));
                count++;
            }
            return count;
        }
        Assert.Equal(20, await ReadInsideTheVectorStreamAsync().WaitAsync(TimeSpan.FromMinutes(1), Ct));

        var nested = await reader.BeginReadSnapshotAsync(CollectionA, Ct);
        Assert.Equal(snapshot.Generation, nested.Generation);
        await nested.DisposeAsync();
        Assert.NotNull(await reader.FindDocumentAsync(CollectionA, SourceA, "d0", Ct));
    }

    [Fact]
    public async Task Native_read_snapshot_reader_rejects_writes()
    {
        var store = await OpenStoreAsync();
        if (store.Capabilities.ReadSnapshot != CapabilityLevel.Native)
        {
            return;
        }
        await WriteAsync(store, Doc("a"));
        await using var snapshot = await store.BeginReadSnapshotAsync(CollectionA, Ct);
        var reader = snapshot.Reader;
        Assert.Equal(StoreOpenMode.ReadOnly, reader.OpenMode);
        Func<Task>[] writes =
        [
            async () => await reader.UpsertDocumentsAsync([Doc("b")], Ct),
            async () => await reader.DeleteDocumentsAsync(CollectionA, SourceA, ["a"], Ct),
            async () => await reader.DeleteCollectionAsync(CollectionA, Ct),
            async () => await reader.SetMetaAsync("host", "x", Ct),
            async () => await reader.SetFormatFingerprintAsync("x", Ct),
            async () => await reader.StoreEmbeddingsAsync(CollectionA, Model, [new ChunkEmbedding(1, Vector(1))], Ct),
        ];
        foreach (var write in writes)
        {
            await Assert.ThrowsAsync<StoreReadOnlyException>(write);
        }
        Assert.True(await snapshot.IsCurrentAsync(Ct));
    }

    [Fact]
    public async Task Native_read_snapshot_ends_when_disposed()
    {
        var store = await OpenStoreAsync();
        if (store.Capabilities.ReadSnapshot != CapabilityLevel.Native)
        {
            return;
        }
        await WriteAsync(store, Doc("a"));
        var snapshot = await store.BeginReadSnapshotAsync(CollectionA, Ct);
        Assert.True(await snapshot.IsCurrentAsync(Ct));
        await snapshot.DisposeAsync();
        await snapshot.DisposeAsync();
        Assert.False(await snapshot.IsCurrentAsync(Ct));
        await Assert.ThrowsAsync<ObjectDisposedException>(async () =>
            await snapshot.Reader.FindDocumentAsync(CollectionA, SourceA, "a", Ct));
        await WriteAsync(store, Doc("b"));
        Assert.NotNull(await store.FindDocumentAsync(CollectionA, SourceA, "b", Ct));
    }

    [Fact]
    public async Task Read_snapshot_older_than_a_schema_reset_is_never_current_again()
    {
        var store = await OpenStoreAsync();
        if (!store.Capabilities.IsCallable(StoreFeature.ReadSnapshot))
        {
            return;
        }
        await WriteAsync(store, Doc("a"));
        await using var snapshot = await store.BeginReadSnapshotAsync(CollectionA, Ct);
        Assert.True(await snapshot.IsCurrentAsync(Ct));
        if (!await Factory.MarkSchemaOutdatedAsync("main", Ct))
        {
            return;
        }
        var resetting = CreateStore();
        Assert.True((await resetting.OpenAsync(cancellationToken: Ct)).WasReset);
        Assert.Null(await resetting.FindDocumentAsync(CollectionA, SourceA, "a", Ct));
        Assert.False(await snapshot.IsCurrentAsync(Ct));

        // The rebuild repeats the writes: a counter that started again must not make the old snapshot look current.
        for (var i = 0; i < 3; i++)
        {
            await WriteAsync(resetting, Doc("a"));
            Assert.False(await snapshot.IsCurrentAsync(Ct), $"current again after write {i + 1}");
        }
        if (store.Capabilities.ReadSnapshot == CapabilityLevel.Native)
        {
            Assert.Equal(snapshot.Generation, await snapshot.Reader.GetGenerationAsync(CollectionA, Ct));
            Assert.NotNull(await snapshot.Reader.FindDocumentAsync(CollectionA, SourceA, "a", Ct));
        }
    }

    [Fact]
    public async Task Vector_index_loaded_before_a_schema_reset_reloads_after_the_same_number_of_writes()
    {
        var store = await OpenStoreAsync();
        if (!store.Capabilities.IsCallable(StoreFeature.Generation))
        {
            return;
        }
        float[] vector = [1, 0];
        await WriteAsync(store, Doc("a"));
        await EmbedInOrderAsync(store, vector);
        var before = await store.GetGenerationAsync(CollectionA, Ct);
        using var index = new InMemoryVectorIndex(store, CollectionA, Model);
        Assert.Single(await index.SearchAsync(vector, 10, cancellationToken: Ct));
        Assert.Single(await VectorSearchAsync(store, vector, new SearchFilter([CollectionA])));
        if (!await Factory.MarkSchemaOutdatedAsync("main", Ct))
        {
            return;
        }

        // Another store resets the storage and commits as many writes as before: a counter that started again is at the old value.
        var resetting = CreateStore();
        Assert.True((await resetting.OpenAsync(cancellationToken: Ct)).WasReset);
        await WriteAsync(resetting, Doc("a"), Doc("b"));
        await EmbedInOrderAsync(resetting, vector, vector);

        Assert.Equal(2, (await index.SearchAsync(vector, 10, cancellationToken: Ct)).Count);
        Assert.Equal(2, (await VectorSearchAsync(store, vector, new SearchFilter([CollectionA]))).Count);
        Assert.True(await store.GetGenerationAsync(CollectionA, Ct) > before, "the generation did not keep rising over the reset");
    }

    [Fact]
    public async Task Vector_index_loaded_before_a_schema_reset_keeps_no_old_vector()
    {
        var store = await OpenStoreAsync();
        if (!store.Capabilities.IsCallable(StoreFeature.Generation))
        {
            return;
        }
        float[] right = [1, 0];
        float[] up = [0, 1];
        await WriteAsync(store, Doc("a"), Doc("b"));
        await EmbedInOrderAsync(store, right, up);
        // One candidate only: an old vector that stayed in the index decides the result.
        using var index = new InMemoryVectorIndex(
            store, CollectionA, Model, new InMemoryVectorIndexOptions { RerankFactor = 1, MinRerankCandidates = 0 });
        Assert.Single(await index.SearchAsync(right, 1, cancellationToken: Ct));
        if (!await Factory.MarkSchemaOutdatedAsync("main", Ct))
        {
            return;
        }

        // The rebuild swaps the vectors and commits one write more, so the counter differs from the old value in any case. Chunk ids
        // that started again would let an incremental refresh keep the old vectors under the new ids.
        var resetting = CreateStore();
        Assert.True((await resetting.OpenAsync(cancellationToken: Ct)).WasReset);
        await WriteAsync(resetting, Doc("a"), Doc("b"));
        await EmbedInOrderAsync(resetting, up, right);
        await resetting.UpdateRevisionsAsync(CollectionA, [new RevisionUpdate(SourceA, "a", "t")], Ct);

        var hit = Assert.Single(await index.SearchAsync(right, 1, cancellationToken: Ct));
        var expected = (await resetting.FindDocumentAsync(CollectionA, SourceA, "b", Ct))!;
        Assert.Equal(expected.Id, hit.DocumentId);
        Assert.Equal(2, index.Count);
    }

    [Fact]
    public async Task Export_then_import_round_trips_documents_chunks_and_vectors()
    {
        var source = await OpenStoreAsync("export-source");
        if (!source.Capabilities.IsCallable(StoreFeature.Transfer))
        {
            return;
        }
        await WriteAsync(source,
            Doc("ar", ["مرحبا", "بالعالم"], language: "ar", token: "t1") with { Title = "عنوان" },
            Doc("row", ["row sample"], kind: "row-sample") with
            {
                Chunks = [new DocumentChunk(3, "row sample", "row sample") { Lines = new LineRange(1, 2), HeadingPath = ["H"], Page = 7 }],
            });
        await EmbedAllAsync(source);
        var writer = new ListExportWriter();
        await source.ExportAsync(CollectionA, writer, Ct);
        Assert.Equal(2, writer.Documents.Count);

        var target = await OpenStoreAsync("export-target");
        var result = await target.ImportAsync(new ListImportReader(writer.Documents), Ct);
        Assert.Equal(2, result.Documents);
        Assert.Equal(3, result.Vectors);
        Assert.Equal([CollectionA], result.CollectionIds);

        foreach (var exported in writer.Documents)
        {
            var original = exported.Document;
            var copy = (await target.FindDocumentAsync(original.CollectionId, original.SourceId, original.Key, Ct))!;
            Assert.Equal(original.Kind, copy.Kind);
            Assert.Equal(original.Title, copy.Title);
            Assert.Equal(original.ChangeToken, copy.ChangeToken);
            Assert.Equal(original.ContentHash, copy.ContentHash);
            var chunks = await ChunksOfAsync(target, copy.Id);
            Assert.Equal(original.Chunks.Select(c => (c.Ordinal, c.Text, c.Lines, c.Page)), chunks.Select(c => (c.Ordinal, c.Text, c.Lines, c.Page)));
        }
        var sourceVectors = (await source.ReadVectorsAsync(CollectionA, Model, null, 10, Ct)).Items.Select(v => v.Vector.ToArray()).ToList();
        var targetVectors = (await target.ReadVectorsAsync(CollectionA, Model, null, 10, Ct)).Items.Select(v => v.Vector.ToArray()).ToList();
        Assert.Equal(sourceVectors, targetVectors);
    }

    [Fact]
    public async Task Graph_round_trips_and_is_replaced_as_a_whole()
    {
        var store = await OpenStoreAsync();
        if (!store.Capabilities.IsCallable(StoreFeature.Graph))
        {
            return;
        }
        var graph = new GraphData(
            [new GraphNode("type:Order", "type", "Order") { SourceId = SourceA, DocumentKey = "src/Order.cs" }, new GraphNode("type:Customer", "type", "Customer")],
            [new GraphEdge("type:Order", "type:Customer", "references")]);
        await store.ReplaceGraphAsync(CollectionA, graph, Ct);
        var stored = await store.GetGraphAsync(CollectionA, Ct);
        Assert.Equal(graph.Nodes.OrderBy(n => n.Id, StringComparer.Ordinal), stored.Nodes);
        Assert.Equal(graph.Edges, stored.Edges);
        Assert.Empty((await store.GetGraphAsync(CollectionB, Ct)).Nodes);
        await store.ReplaceGraphAsync(CollectionA, GraphData.Empty, Ct);
        Assert.Empty((await store.GetGraphAsync(CollectionA, Ct)).Nodes);
    }

    private static async Task WriteWhileHeldAsync(IndexStoreBase store)
    {
        await WriteAsync(store, Doc("a", ["alpha changed"]), Doc("new", ["alpha new"]));
        await store.UpdateRevisionsAsync(CollectionA, [new RevisionUpdate(SourceA, "pending", "changed-token")], Ct);
        await store.DeleteDocumentsAsync(CollectionA, SourceB, ["b"], Ct);
        await EmbedAllAsync(store);
        await store.SetMetaAsync("host", "after", Ct);
        await store.SetFormatFingerprintAsync("after", Ct);
        if (store.Capabilities.IsCallable(StoreFeature.Graph))
        {
            await store.ReplaceGraphAsync(CollectionA, new GraphData([new GraphNode("n", "type", "N")], []), Ct);
        }
    }

    /// <summary>The result of every read member for <c>CollectionA</c>, as comparable lines.</summary>
    private static async Task<List<string>> ReadEverythingAsync(IndexStoreBase store)
    {
        var lines = new List<string>();
        void Add(string member, params object?[] values) => lines.Add(member + ": " + string.Join(" | ", values));
        static string Numbers(ReadOnlyMemory<float> vector) => string.Join(",", vector.ToArray());

        Add("meta", await store.GetMetaAsync("host", Ct));
        Add("fingerprint", await store.GetFormatFingerprintAsync(Ct));
        Add("generation", await store.GetGenerationAsync(CollectionA, Ct));
        foreach (var source in new[] { SourceA, SourceB })
        {
            foreach (var state in await store.GetDocumentStatesAsync(CollectionA, source, Ct))
            {
                Add("state", state);
            }
        }
        var documents = await ListAllAsync(store, new DocumentListQuery(CollectionA) { Limit = 2 });
        // Fixed ids as well: rows deleted or added by a later write must show as they were.
        long[] documentIds = [.. Enumerable.Range(1, 10)];
        long[] chunkIds = [.. Enumerable.Range(1, 20)];
        foreach (var document in documents.Concat(await store.GetDocumentsAsync(documentIds, Ct)))
        {
            Add("document", document.Id, document.Key, document.ChangeToken, document.ContentHash, document.ChunkCount);
            Add("found", (await store.FindDocumentAsync(CollectionA, document.SourceId, document.Key, Ct))?.Id);
            Add("by id", (await store.GetDocumentAsync(document.Id, Ct))?.Key);
            Add("content", await store.GetDocumentContentAsync(document.Id, Ct));
            Add("page", [.. (await ChunksOfAsync(store, document.Id)).Select(c => c.Text)]);
            Add("sections", [.. (await store.GetSectionsAsync(document.Id, Ct)).Select(s => string.Join("/", s.HeadingPath))]);
        }
        Add("chunks", [.. (await store.GetChunksAsync(chunkIds, Ct)).Select(c => $"{c.Id} {c.Text}")]);
        var filter = new SearchFilter([CollectionA]);
        Add("keyword", [.. (await store.KeywordSearchAsync(new KeywordQuery("alpha", ["alpha"], filter) { Limit = 50 }, Ct)).Select(h => $"{h.ChunkId} {h.DocumentKey}")]);
        Add("pending", [.. (await store.GetPendingEmbeddingsPageAsync(CollectionA, Model, null, 50, Ct)).Items.Select(p => p.ChunkId)]);
        Add("vectors", [.. (await store.ReadVectorsAsync(CollectionA, Model, null, 50, Ct)).Items.Select(v => $"{v.ChunkId} {Numbers(v.Vector)}")]);
        if (store.Capabilities.IsCallable(StoreFeature.VectorRead))
        {
            Add("vectors by id", [.. (await store.GetVectorsAsync(CollectionA, Model, chunkIds, Ct)).Select(v => v.ChunkId)]);
        }
        if (store.Capabilities.IsCallable(StoreFeature.BulkVectorLoad))
        {
            await foreach (var vector in store.LoadVectorsAsync(CollectionA, Model, Ct))
            {
                Add("loaded", vector.ChunkId);
            }
        }
        Add("vector search", [.. (await VectorSearchAsync(store, Vector(1), filter)).Select(h => $"{h.ChunkId} {h.Score:0.0000}")]);
        if (store.Capabilities.IsCallable(StoreFeature.Statistics))
        {
            Add("statistics", await store.GetStatisticsAsync(CollectionA, Ct));
        }
        if (store.Capabilities.IsCallable(StoreFeature.Graph))
        {
            Add("graph", [.. (await store.GetGraphAsync(CollectionA, Ct)).Nodes.Select(n => n.Id)]);
        }
        if (store.Capabilities.IsCallable(StoreFeature.Transfer))
        {
            var writer = new ListExportWriter();
            await store.ExportAsync(CollectionA, writer, Ct);
            foreach (var exported in writer.Documents)
            {
                Add("export", exported.Document.Key, exported.Document.Chunks.Count, exported.Vectors.Count);
            }
        }
        return lines;
    }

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

    private static async IAsyncEnumerable<DocumentChunk> BadOrdinals()
    {
        yield return new DocumentChunk(1, "b");
        await Task.Yield();
        yield return new DocumentChunk(0, "a");
    }

    private sealed class ListExportWriter : IStoreExportWriter
    {
        public List<ExportedDocument> Documents { get; } = [];

        public ValueTask WriteAsync(ExportedDocument document, CancellationToken cancellationToken)
        {
            Documents.Add(document);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class ListImportReader(IReadOnlyList<ExportedDocument> documents) : IStoreImportReader
    {
        public async IAsyncEnumerable<ExportedDocument> ReadAsync(
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
        {
            foreach (var document in documents)
            {
                await Task.Yield();
                yield return document;
            }
        }
    }
}
