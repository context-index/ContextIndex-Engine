// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Reflection;
using ContextIndex.Engine.Events;
using ContextIndex.Engine.Indexing;
using ContextIndex.Engine.Runs;
using ContextIndex.Engine.Storage;
using ContextIndex.Engine.Testing;
using ContextIndex.Engine.Vectors;

namespace ContextIndex.Engine.Tests;

public sealed class InMemoryStoreSetTests : StoreSetTests<InMemoryStoreFactory>;

public sealed class InMemoryRankingQualityTests : RankingQualityTests<InMemoryStoreFactory>;

public sealed class CoreEngineExceptionTests : EngineExceptionTests
{
    protected override Assembly[] Assemblies => [typeof(IndexStoreBase).Assembly, typeof(EngineStoreOpener).Assembly];
}

/// <summary>Timing of store writes.</summary>
public sealed class WriteMeasurementTests
{
    private static readonly Guid Source = Guid.Parse("2f1b6c1e-9a35-4b0e-8f4f-6d1c2b3a4e01");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_run_reports_one_write_measurement_with_the_documents_written()
    {
        await using var store = new InMemoryIndexStore();
        await store.OpenAsync(cancellationToken: Ct);
        var events = new RecordingEventSink();
        var runner = new IndexRunner(new InMemoryRunJournal(), new IndexRunnerOptions { Events = events });

        async Task<IndexRun> RunAsync(params string[] keys)
        {
            var outcome = await runner.RunAsync("c", Source, async (context, ct) =>
                await SourceSynchronizer.SyncAsync(
                    store, "c", Source, Items(keys),
                    (item, _) => ValueTask.FromResult(new ExtractedDocument(DocumentKind.Text, item.Key, [new DocumentChunk(0, item.Key)])),
                    new SyncOptions { BatchSize = 2, Run = context, Events = events }, ct), Ct);
            Assert.Null(outcome.Exception);
            return outcome.Run;
        }

        var run = await RunAsync("a", "b", "c", "d", "e");
        var measured = Assert.Single(events.OfType<StageMeasured>());
        Assert.Equal(run.Id, Assert.IsType<IndexRunFinished>(events.Events[^1]).RunId);
        Assert.Equal((EngineStage.Write, 5L, MeasuredUnit.Documents, run.Id), (measured.Stage, measured.Count, measured.Unit, measured.RunId!.Value));
        Assert.True(measured.Duration > TimeSpan.Zero);

        await RunAsync("a", "b", "x");
        Assert.Equal([5L, 1L], events.OfType<StageMeasured>().Select(e => e.Count));
    }

    private static async IAsyncEnumerable<SourceItem> Items(string[] keys)
    {
        foreach (var key in keys)
        {
            await Task.Yield();
            yield return new SourceItem(key, "t");
        }
    }
}

/// <summary>The shared memory limit of vector indexes.</summary>
public sealed class VectorMemoryBudgetTests
{
    private static readonly Guid Source = Guid.Parse("2f1b6c1e-9a35-4b0e-8f4f-6d1c2b3a4e02");
    private static readonly float[] Query = [1, 0];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_least_recently_searched_index_unloads_first()
    {
        await using var store = await CreateStoreAsync();
        var one = await SizeOfOneAsync(store);
        var budget = new VectorMemoryBudget(one * 2);
        using var a = Index(store, "a", budget);
        using var b = Index(store, "b", budget);
        using var c = Index(store, "c", budget);
        await a.SearchAsync(Query, 1, cancellationToken: Ct);
        await b.SearchAsync(Query, 1, cancellationToken: Ct);
        await a.SearchAsync(Query, 1, cancellationToken: Ct);
        await c.SearchAsync(Query, 1, cancellationToken: Ct);
        Assert.Equal((true, false, true), (a.IsLoaded, b.IsLoaded, c.IsLoaded));
        Assert.Equal(one * 2, budget.LoadedBytes);

        c.Unload();
        Assert.Equal(one, budget.LoadedBytes);
        a.Dispose();
        Assert.Equal(0, budget.LoadedBytes);
        Assert.Single(await b.SearchAsync(Query, 1, cancellationToken: Ct));
        Assert.Equal(1, budget.UnloadAll());
        Assert.False(b.IsLoaded);
    }

    [Fact]
    public async Task An_index_larger_than_the_budget_answers_but_is_not_kept()
    {
        await using var store = await CreateStoreAsync();
        var budget = new VectorMemoryBudget(1);
        using var index = Index(store, "a", budget);
        Assert.Single(await index.SearchAsync(Query, 1, cancellationToken: Ct));
        Assert.Single(await index.SearchAsync(Query, 1, cancellationToken: Ct));
        Assert.False(index.IsLoaded);
        Assert.Equal(2, index.FullLoads);
        Assert.Equal(0, budget.LoadedBytes);
    }

    private static InMemoryVectorIndex Index(IndexStoreBase store, string collection, VectorMemoryBudget budget) =>
        new(store, collection, "m", new InMemoryVectorIndexOptions { Budget = budget });

    private static async Task<long> SizeOfOneAsync(IndexStoreBase store)
    {
        using var index = new InMemoryVectorIndex(store, "a", "m");
        await index.SearchAsync(Query, 1, cancellationToken: Ct);
        return index.LoadedBytes;
    }

    private static async Task<InMemoryIndexStore> CreateStoreAsync()
    {
        var store = new InMemoryIndexStore();
        await store.OpenAsync(cancellationToken: Ct);
        foreach (var collection in new[] { "a", "b", "c" })
        {
            await store.UpsertDocumentsAsync(
                [
                    new IndexDocument
                    {
                        CollectionId = collection, SourceId = Source, Key = "k", Kind = DocumentKind.Text,
                        ContentHash = ContentHash.Compute("x"), Chunks = [new DocumentChunk(0, "x")],
                    },
                ],
                Ct);
            var pending = Assert.Single((await store.GetPendingEmbeddingsPageAsync(collection, "m", null, 10, Ct)).Items);
            await store.StoreEmbeddingsAsync(collection, "m", [new ChunkEmbedding(pending.ChunkId, Query)], Ct);
        }
        return store;
    }
}
