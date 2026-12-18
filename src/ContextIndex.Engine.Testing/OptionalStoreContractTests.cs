// Copyright (c) 2026 Husam Ebish. All rights reserved. Licence terms to be added before the repository becomes public.

using ContextIndex.Engine;
using ContextIndex.Engine.Storage;
using Xunit;

namespace ContextIndex.Engine.Testing;

/// <summary>
/// OPTIONAL store contract tests (design 3.3, 6), per feature: Native or Emulated → the feature works; NoOp → the call succeeds and
/// changes nothing; NotSupported → the member throws only <see cref="StoreFeatureNotSupportedException"/> and indexing, search and
/// deletion still work. Plus the capability consistency check.
/// </summary>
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
