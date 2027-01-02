// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Embeddings;
using ContextIndex.Engine.Events;
using ContextIndex.Engine.Indexing;
using ContextIndex.Engine.Runs;
using ContextIndex.Engine.Searching;
using ContextIndex.Engine.Storage;
using ContextIndex.Engine.Stores;

namespace ContextIndex.Engine.Testing;

/// <summary>The facade: open an index, synchronise, search, with one store and with several.</summary>
public abstract class IndexEngineTests<TFactory> : StoreTestBase<TFactory>
    where TFactory : IStoreFactory, new()
{
    private static CollectionSpec Collection(ScriptedConnector connector, string? storeId = null) =>
        new(CollectionA, [ConnectorSource.Create(SourceA, connector)]) { StoreId = storeId };

    private static ScriptedConnector Connector(string key, string text)
    {
        var connector = new ScriptedConnector();
        connector.Set(key, text);
        return connector;
    }

    private StoreSet Set(params string[] storeIds)
    {
        var set = new StoreSet(new StoreSetOptions { IdleTimeout = Timeout.InfiniteTimeSpan });
        foreach (var storeId in storeIds)
        {
            set.Register(new StoreRegistration(storeId, _ => Factory.Create(storeId)));
        }
        return set;
    }

    [Fact]
    public async Task One_store_is_opened_synchronised_searched_and_opened_again()
    {
        var events = new RecordingEventSink();
        var journal = new InMemoryRunJournal();
        var connector = Connector("a", "alpha");
        var query = new SearchQuery("alpha", [CollectionA]);
        await using (var engine = await EngineBuilder.Create().UseStore(Factory.Create("main")).UseRunJournal(journal).UseEvents(events).OpenAsync(Ct))
        {
            Assert.False(engine.RebuildRequired);
            Assert.Null(engine.Stores);
            engine.SetCollection(Collection(connector));
            Assert.Equal(CollectionA, Assert.Single(engine.Collections).Id);
            var result = await engine.SyncAsync(CollectionA, cancellationToken: Ct);
            Assert.Equal(IndexRunState.Completed, result.Run.State);
            Assert.Equal(IndexRunState.Completed, (await journal.GetAsync(result.Run.Id, Ct))!.State);
            Assert.Equal("a", Assert.Single((await engine.SearchAsync(query, Ct)).Hits).Citation.Passage.DocumentKey);
            Assert.Equal(
                [EngineStage.Parse, EngineStage.Chunk, EngineStage.Write, EngineStage.Search],
                events.OfType<StageMeasured>().Select(stage => stage.Stage));
        }

        // The index is still there, and a store opened read-only is searched but not written.
        await using var reader = await EngineBuilder.Create().UseStore(Factory.Create("main"), StoreOpenMode.ReadOnly).OpenAsync(Ct);
        Assert.Single((await reader.SearchAsync(query, Ct)).Hits);
        reader.SetCollection(Collection(connector));
        var refused = await reader.SyncAsync(CollectionA, cancellationToken: Ct);
        Assert.Equal((IndexRunState.Failed, EngineMessageCodes.StoreReadOnly), (refused.Run.State, refused.Run.ReasonCode));
    }

    /// <summary>"cat" and "pet" mean the same; everything else means something else.</summary>
    private sealed class MeaningProvider(string model = "meaning") : IEmbeddingProvider
    {
        public VectorSpace Space { get; } = new(model, "1", 2, EmbeddingPooling.Mean, EmbeddingNormalization.L2);

        public int MaxInputTokens => 512;

        public int PreferredBatchSize => 1;

        public Action<string>? BeforeText { get; set; }

        public ValueTask<IReadOnlyList<EmbeddingResult>> EmbedAsync(
            IReadOnlyList<string> inputs, EmbeddingPurpose purpose, CancellationToken cancellationToken)
        {
            var results = new List<EmbeddingResult>();
            foreach (var input in inputs)
            {
                BeforeText?.Invoke(input);
                cancellationToken.ThrowIfCancellationRequested();
                results.Add(input.Contains("bad", StringComparison.Ordinal)
                    ? EmbeddingResult.Failure(new EngineMessage(EngineMessageCodes.EmbeddingTextFailed))
                    : EmbeddingResult.Success(input.Contains("cat", StringComparison.Ordinal) || input.Contains("pet", StringComparison.Ordinal)
                        ? new float[] { 1, 0 }
                        : new float[] { 0, 1 }));
            }
            return ValueTask.FromResult<IReadOnlyList<EmbeddingResult>>(results);
        }
    }

    private static async Task<int> PendingAsync(IndexEngine engine, IEmbeddingProvider provider) =>
        (await engine.Store!.GetPendingEmbeddingsPageAsync(CollectionA, provider.Space.Id, null, 100, Ct)).Items.Count;

    [Fact]
    public async Task Without_embeddings_the_passages_stay_pending_and_the_search_uses_words()
    {
        await using var engine = await EngineBuilder.Create().UseStore(Factory.Create("main")).OpenAsync(Ct);
        engine.SetCollection(Collection(Connector("a", "the cat sleeps")));
        var result = await engine.SyncAsync(CollectionA, cancellationToken: Ct);
        Assert.Null(result.Embeddings);
        Assert.Empty(result.Warnings);
        Assert.Equal(1, await PendingAsync(engine, new MeaningProvider()));
        Assert.Empty((await engine.SearchAsync(new SearchQuery("pet", [CollectionA]), Ct)).Hits);
        Assert.Equal(SearchMode.Keyword, (await engine.SearchAsync(new SearchQuery("cat", [CollectionA]), Ct)).ModeUsed);
    }

    [Fact]
    public async Task With_embeddings_a_synchronisation_also_embeds_and_the_search_finds_by_meaning()
    {
        var events = new RecordingEventSink();
        var provider = new MeaningProvider();
        var connector = Connector("a", "the cat sleeps");
        connector.Set("b", "an invoice");
        await using var engine = await EngineBuilder.Create().UseStore(Factory.Create("main")).UseEvents(events).UseEmbeddings(provider).OpenAsync(Ct);
        engine.SetCollection(Collection(connector));
        var result = await engine.SyncAsync(CollectionA, cancellationToken: Ct);
        Assert.Equal((IndexRunState.Completed, 2L), (result.Run.State, result.Embeddings!.Embedded));
        Assert.Empty(result.Warnings);
        Assert.Equal(0, await PendingAsync(engine, provider));
        Assert.Equal(result.Run.Id, Assert.Single(events.OfType<StageMeasured>(), stage => stage.Stage == EngineStage.Embed).RunId);

        var found = await engine.SearchAsync(new SearchQuery("pet", [CollectionA]), Ct);
        Assert.Equal(SearchMode.Hybrid, found.ModeUsed);
        Assert.Equal("a", found.Hits[0].Citation.Passage.DocumentKey);

        Assert.Equal(0, (await engine.SyncAsync(CollectionA, cancellationToken: Ct)).Embeddings!.Embedded);
    }

    [Fact]
    public async Task A_failing_embedder_is_a_warning_and_the_next_synchronisation_catches_up()
    {
        var provider = new MeaningProvider { BeforeText = _ => throw new IOException("secret path") };
        await using var engine = await EngineBuilder.Create().UseStore(Factory.Create("main")).UseEmbeddings(provider).OpenAsync(Ct);
        engine.SetCollection(Collection(Connector("a", "the cat sleeps")));
        var result = await engine.SyncAsync(CollectionA, cancellationToken: Ct);
        Assert.Equal((IndexRunState.Completed, null), (result.Run.State, result.Exception));
        Assert.Null(result.Embeddings);
        var warning = Assert.Single(result.Warnings);
        Assert.Equal((EngineMessageCodes.EmbeddingIncomplete, nameof(IOException)), (warning.Code, warning.Args["Error"]));
        Assert.DoesNotContain("secret", warning.ToString(), StringComparison.Ordinal);
        Assert.Equal(1, await PendingAsync(engine, provider));
        Assert.Single((await engine.SearchAsync(new SearchQuery("cat", [CollectionA]), Ct)).Hits);

        provider.BeforeText = null;
        var next = await engine.SyncAsync(CollectionA, cancellationToken: Ct);
        Assert.Empty(next.Warnings);
        Assert.Equal((0, 1L), (next.Run.Counts.Reindexed, next.Embeddings!.Embedded));
    }

    [Fact]
    public async Task A_passage_that_fails_is_a_warning_and_the_others_get_their_vectors()
    {
        var provider = new MeaningProvider();
        var connector = Connector("a", "bad text");
        connector.Set("b", "the cat sleeps");
        await using var engine = await EngineBuilder.Create().UseStore(Factory.Create("main")).UseEmbeddings(provider).OpenAsync(Ct);
        engine.SetCollection(Collection(connector));
        var result = await engine.SyncAsync(CollectionA, cancellationToken: Ct);
        Assert.Equal((1L, 1L), (result.Embeddings!.Embedded, result.Embeddings.Failed));
        Assert.Equal(EngineMessageCodes.EmbeddingTextFailed, Assert.Single(result.Warnings).Args["Error"]);
        Assert.Equal(1, await PendingAsync(engine, provider));
    }

    [Fact]
    public async Task Cancelling_the_embedding_keeps_the_completed_run()
    {
        using var cancel = new CancellationTokenSource();
        var provider = new MeaningProvider { BeforeText = _ => cancel.Cancel() };
        await using var engine = await EngineBuilder.Create().UseStore(Factory.Create("main")).UseEmbeddings(provider).OpenAsync(Ct);
        engine.SetCollection(Collection(Connector("a", "the cat sleeps")));
        var result = await engine.SyncAsync(CollectionA, cancellationToken: cancel.Token);
        Assert.Equal(IndexRunState.Completed, result.Run.State);
        Assert.Equal("Cancelled", Assert.Single(result.Warnings).Args["Error"]);
        Assert.Equal(1, await PendingAsync(engine, provider));
    }

    [Fact]
    public async Task A_failed_run_embeds_nothing()
    {
        var provider = new MeaningProvider { BeforeText = _ => Assert.Fail("Nothing is to be embedded.") };
        await using (var writer = await EngineBuilder.Create().UseStore(Factory.Create("main")).OpenAsync(Ct))
        {
            writer.SetCollection(Collection(Connector("a", "the cat sleeps")));
            await writer.SyncAsync(CollectionA, cancellationToken: Ct);
        }
        await using var engine = await EngineBuilder.Create().UseStore(Factory.Create("main"), StoreOpenMode.ReadOnly).UseEmbeddings(provider).OpenAsync(Ct);
        engine.SetCollection(Collection(Connector("a", "the cat sleeps")));
        var result = await engine.SyncAsync(CollectionA, cancellationToken: Ct);
        Assert.Equal(IndexRunState.Failed, result.Run.State);
        Assert.Null(result.Embeddings);
        Assert.Empty(result.Warnings);
    }

    [Fact]
    public async Task Another_model_is_a_warning_until_the_host_allows_the_change()
    {
        async Task<IndexRunResult> SyncWithAsync(string model, bool allow)
        {
            await using var engine = await EngineBuilder.Create().UseStore(Factory.Create("main")).UseEmbeddings(new MeaningProvider(model), allow).OpenAsync(Ct);
            engine.SetCollection(Collection(Connector("a", "the cat sleeps")));
            return await engine.SyncAsync(CollectionA, cancellationToken: Ct);
        }

        Assert.Empty((await SyncWithAsync("old", allow: false)).Warnings);
        Assert.Equal(EngineMessageCodes.VectorSpaceMismatch, Assert.Single((await SyncWithAsync("new", allow: false)).Warnings).Args["Error"]);
        Assert.Equal(1, (await SyncWithAsync("new", allow: true)).Embeddings!.Embedded);
    }

    [Fact]
    public async Task The_stores_of_a_set_are_embedded_too()
    {
        var provider = new MeaningProvider();
        var set = new StoreSet(new StoreSetOptions { IdleTimeout = Timeout.InfiniteTimeSpan, EmbedderFor = (_, _) => provider.ToQueryEmbedder() });
        set.Register(new StoreRegistration("pets", _ => Factory.Create("pets")));
        await using var engine = await EngineBuilder.Create().UseStores(set).UseEmbeddings(provider).OpenAsync(Ct);
        engine.SetCollection(Collection(Connector("a", "the cat sleeps"), "pets"));
        Assert.Equal(1, (await engine.SyncAsync(CollectionA, "pets", cancellationToken: Ct)).Embeddings!.Embedded);
        Assert.Single((await engine.SearchStoresAsync(new SearchQuery("pet", [CollectionA]), cancellationToken: Ct)).Hits);
    }

    [Fact]
    public async Task Several_stores_are_synchronised_one_by_one_and_searched_together()
    {
        await using var engine = await EngineBuilder.Create().UseStores(Set("history", "physics")).OpenAsync(Ct);
        engine.SetCollection(Collection(Connector("h", "energy of the crowd"), "history"));
        engine.SetCollection(Collection(Connector("p", "energy and mass"), "physics"));
        Assert.Equal(["history", "physics"], engine.Collections.Select(collection => collection.StoreId));
        Assert.Equal(IndexRunState.Completed, (await engine.SyncAsync(CollectionA, "history", cancellationToken: Ct)).Run.State);
        Assert.Equal(IndexRunState.Completed, (await engine.SyncAsync(CollectionA, "physics", cancellationToken: Ct)).Run.State);

        var query = new SearchQuery("energy", [CollectionA]);
        var all = await engine.SearchStoresAsync(query, cancellationToken: Ct);
        Assert.Empty(all.Failures);
        Assert.Equal(["history/h", "physics/p"], all.Hits.Select(hit => hit.StoreId + "/" + hit.Hit.Citation.Passage.DocumentKey));
        Assert.Equal("physics", Assert.Single((await engine.SearchStoresAsync(query, [new StoreTarget("physics")], Ct)).Hits).StoreId);

        await Assert.ThrowsAsync<InvalidOperationException>(async () => await engine.SearchAsync(query, Ct));
        Assert.Throws<ArgumentException>(() => engine.SetCollection(Collection(Connector("x", "x"))));
        await Assert.ThrowsAsync<ArgumentException>(async () => await engine.SyncAsync(CollectionA, cancellationToken: Ct));
        engine.SetCollection(Collection(Connector("x", "x"), "unknown"));
        var missing = await Assert.ThrowsAsync<StoreUnavailableException>(async () => await engine.SyncAsync(CollectionA, "unknown", cancellationToken: Ct));
        Assert.Equal(EngineMessageCodes.StoreNotRegistered, missing.ErrorCode);
    }

    [Fact]
    public async Task A_removed_collection_is_gone_from_the_list_the_search_and_a_later_synchronisation()
    {
        await using var engine = await EngineBuilder.Create().UseStore(Factory.Create("main")).OpenAsync(Ct);
        engine.SetCollection(Collection(Connector("a", "alpha")));
        await engine.SyncAsync(CollectionA, cancellationToken: Ct);
        var query = new SearchQuery("alpha", [CollectionA]);
        Assert.Single((await engine.SearchAsync(query, Ct)).Hits);

        await engine.RemoveCollectionAsync(CollectionA, cancellationToken: Ct);
        Assert.Empty(engine.Collections);
        Assert.Empty((await engine.SearchAsync(query, Ct)).Hits);
        await Assert.ThrowsAsync<ArgumentException>(async () => await engine.SyncAsync(CollectionA, cancellationToken: Ct));
        await Assert.ThrowsAsync<ArgumentException>(async () => await engine.RemoveCollectionAsync(CollectionA, cancellationToken: Ct));

        // Set again under the same id: a fresh collection, not the removed one come back.
        engine.SetCollection(Collection(Connector("b", "beta")));
        await engine.SyncAsync(CollectionA, cancellationToken: Ct);
        Assert.Equal("b", Assert.Single((await engine.SearchAsync(new SearchQuery("beta", [CollectionA]), Ct)).Hits).Citation.Passage.DocumentKey);
    }

    [Fact]
    public async Task Opening_marks_runs_a_dead_process_left_behind()
    {
        var journal = new InMemoryRunJournal();
        var left = new IndexRun { Id = Guid.NewGuid(), CollectionId = CollectionA, StartedAt = DateTimeOffset.UtcNow };
        await journal.StartAsync(left, Ct);
        await using var engine = await EngineBuilder.Create().UseStore(Factory.Create("main")).UseRunJournal(journal).OpenAsync(Ct);
        Assert.Equal(IndexRunState.Interrupted, (await journal.GetAsync(left.Id, Ct))!.State);
    }

    [Fact]
    public async Task Disposing_cancels_a_running_synchronisation_and_waits_for_it()
    {
        var journal = new InMemoryRunJournal();
        var engine = await EngineBuilder.Create().UseStore(Factory.Create("main")).UseRunJournal(journal).OpenAsync(Ct);
        var connector = Connector("a", "alpha");
        connector.Set("b", "beta");
        engine.SetCollection(Collection(connector));
        var reading = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var goOn = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        connector.BeforeRead = key =>
        {
            reading.TrySetResult();
            goOn.Task.GetAwaiter().GetResult();
            // The cancellation arrives on another thread.
            Assert.True(connector.ReadToken.WaitHandle.WaitOne(TimeSpan.FromSeconds(30)));
        };
        var run = engine.SyncAsync(CollectionA, cancellationToken: Ct).AsTask();
        await reading.Task.WaitAsync(Ct);
        var disposing = engine.DisposeAsync().AsTask();
        Assert.NotEqual(disposing, await Task.WhenAny(disposing, Task.Delay(200, Ct)));
        goOn.SetResult();
        await disposing.WaitAsync(Ct);
        var result = await run;
        Assert.Equal(IndexRunState.Cancelled, result.Run.State);
        Assert.Equal(IndexRunState.Cancelled, (await journal.GetAsync(result.Run.Id, Ct))!.State);

        await engine.DisposeAsync();
        await Assert.ThrowsAsync<ObjectDisposedException>(async () => await engine.SyncAsync(CollectionA, cancellationToken: Ct));
        await Assert.ThrowsAsync<ObjectDisposedException>(async () => await engine.SearchAsync(new SearchQuery("alpha", [CollectionA]), Ct));
    }

    [Fact]
    public async Task Wrong_use_is_rejected()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await EngineBuilder.Create().OpenAsync(Ct));
        await using var set = Set("one");
        await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await EngineBuilder.Create().UseStore(CreateStore("both")).UseStores(set).OpenAsync(Ct));
        var builder = EngineBuilder.Create().UseStore(Factory.Create("main"));
        await using var engine = await builder.OpenAsync(Ct);
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await builder.OpenAsync(Ct));
        await Assert.ThrowsAsync<ArgumentException>(async () => await engine.SyncAsync(CollectionA, cancellationToken: Ct));
        Assert.Throws<ArgumentException>(() => engine.SetCollection(new CollectionSpec(CollectionA, [])));
        await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await engine.SearchStoresAsync(new SearchQuery("alpha", [CollectionA]), cancellationToken: Ct));
    }

    [Fact]
    public async Task A_monitor_ends_with_the_numbers_of_the_result()
    {
        var connector = Connector("a", "cat");
        connector.Set("b", "pet");
        connector.Set("c", "stone");
        var monitor = new IndexRunMonitor();
        await using var engine = await EngineBuilder.Create().UseStore(Factory.Create("main")).UseEmbeddings(new MeaningProvider()).OpenAsync(Ct);
        engine.SetCollection(Collection(connector));

        for (var run = 0; run < 2; run++)
        {
            var result = await engine.SyncAsync(CollectionA, run: new IndexRunOptions { Monitor = monitor }, cancellationToken: Ct);
            var end = monitor.GetSnapshot();
            Assert.Equal((result.Run.Id, RunProgressState.Completed, result.Run.Counts), (end.RunId, end.State, end.Counts));
            Assert.All(end.Stages, stage => Assert.Equal((RunProgressState.Completed, 0), (stage.State, stage.Workers)));
            var parse = end.Find(EngineStage.Parse)!;
            Assert.Equal((3L, 3L, true), (parse.Done, parse.Total, parse.IsTotalFinal));
            var embed = end.Find(EngineStage.Embed)!;
            var done = result.Embeddings!.Embedded + result.Embeddings.Reused + result.Embeddings.Failed;
            Assert.Equal((done, done, run == 0 ? 3 : 0), (embed.Done, embed.Total, done));
        }
    }
}
