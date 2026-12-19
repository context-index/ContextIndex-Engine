// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Events;
using ContextIndex.Engine.Indexing;
using ContextIndex.Engine.Runs;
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
}
