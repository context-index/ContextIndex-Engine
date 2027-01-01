// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Collections.Concurrent;
using ContextIndex.Engine.Embeddings;
using ContextIndex.Engine.Events;
using ContextIndex.Engine.Indexing;
using ContextIndex.Engine.Rebuilding;
using ContextIndex.Engine.Resources;
using ContextIndex.Engine.Runs;
using ContextIndex.Engine.Sources;
using ContextIndex.Engine.Storage;
using ContextIndex.Engine.Testing;
using ContextIndex.Engine.Tests.Embeddings;

namespace ContextIndex.Engine.Tests;

/// <summary>The live progress of a run: what a monitor shows while the engine works, and that watching costs nothing.</summary>
public sealed class IndexRunMonitorTests : StoreTestBase<InMemoryStoreFactory>
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(60);

    private static readonly VectorSpace Space = new("m", "1", 2, EmbeddingPooling.Mean, EmbeddingNormalization.L2);

    private readonly IndexRunMonitor _monitor = new();

    [Fact]
    public void A_count_lower_than_one_reported_before_is_not_shown()
    {
        var reporter = _monitor.Start(Guid.NewGuid(), "c");
        reporter.SetCounts(new RunCounts { Reindexed = 5, Unchanged = 2, PassagesWritten = 9 });
        reporter.SetCounts(new RunCounts { Reindexed = 3, Unchanged = 4, Skipped = 1, PassagesWritten = 6 });

        Assert.Equal(new RunCounts { Reindexed = 5, Unchanged = 4, Skipped = 1, PassagesWritten = 9 }, _monitor.GetSnapshot().Counts);
    }

    /// <summary>A provider whose calls the test looks into. It names its device.</summary>
    private sealed class WatchedProvider(Action<int> onCall) : IEmbeddingProvider
    {
        private int _calls;

        public VectorSpace Space => IndexRunMonitorTests.Space;

        public int MaxInputTokens => 512;

        public int PreferredBatchSize => 2;

        public ValueTask<IReadOnlyList<EmbeddingResult>> EmbedAsync(
            IReadOnlyList<string> inputs, EmbeddingPurpose purpose, CancellationToken cancellationToken)
        {
            onCall(++_calls);
            cancellationToken.ThrowIfCancellationRequested();
            return new([.. inputs.Select(input => input.Contains("bad", StringComparison.Ordinal)
                ? EmbeddingResult.Failure(new EngineMessage(EngineMessageCodes.EmbeddingTextFailed)) with { DeviceId = "gpu" }
                : EmbeddingResult.Success(new float[] { 1, 0 }, 3) with { DeviceId = "gpu" })]);
        }
    }

    private sealed class PoolProvider(params TestExecutor[] executors) : IEmbeddingProvider, IEmbeddingPoolSource
    {
        public VectorSpace Space => IndexRunMonitorTests.Space;

        public int MaxInputTokens => 512;

        public int PreferredBatchSize => 2;

        public ValueTask<IReadOnlyList<EmbeddingResult>> EmbedAsync(
            IReadOnlyList<string> inputs, EmbeddingPurpose purpose, CancellationToken cancellationToken) => throw new NotSupportedException();

        public ValueTask<IReadOnlyList<EmbeddingPoolDevice>> ListPoolDevicesAsync(CancellationToken cancellationToken = default) =>
            new([.. executors.Select(executor => new EmbeddingPoolDevice(executor.DeviceId, executor.Info))]);

        public ValueTask<IEmbeddingPool> OpenPoolAsync(IReadOnlyList<EmbeddingPoolDeviceUse> devices, CancellationToken cancellationToken = default) =>
            new(new TestPool(executors));
    }

    /// <summary>Gives the first pending passage a vector, as a store does that knows an equal passage.</summary>
    private sealed class ReusingStore(IndexStoreBase inner) : DelegatingIndexStore(inner)
    {
        public override StoreCapabilities Capabilities => base.Capabilities with { Deduplication = CapabilityLevel.Native };

        protected override async ValueTask<long> ReuseEmbeddingsCoreAsync(string collectionId, string model, CancellationToken cancellationToken)
        {
            var pending = await GetPendingEmbeddingsPageAsync(collectionId, model, null, 1, cancellationToken);
            await StoreEmbeddingsAsync(collectionId, model, [new ChunkEmbedding(pending.Items[0].ChunkId, new float[] { 0, 1 })], cancellationToken);
            return 1;
        }
    }

    private static ScriptedConnector Connector(int documents, string prefix = "d")
    {
        var connector = new ScriptedConnector();
        for (var i = 0; i < documents; i++)
        {
            connector.Set($"{prefix}{i}", $"Text of {prefix} {i}.", "t1");
        }
        return connector;
    }

    private async Task<IndexPipeline> PipelineAsync(IndexPipelineOptions? options = null)
    {
        var store = CreateStore();
        return new IndexPipeline(store, await EngineStoreOpener.OpenAsync(store, new EngineStoreOpenOptions(), null, Ct), new InMemoryRunJournal(), options);
    }

    private async Task<IndexEngine> EngineAsync(IEmbeddingProvider provider, ScriptedConnector connector, EngineOptions? options = null)
    {
        var engine = await EngineBuilder.Create(options).UseStore(CreateStore()).UseEmbeddings(provider).OpenAsync(Ct);
        engine.SetCollection(new CollectionSpec(CollectionA, [ConnectorSource.Create(SourceA, connector)]));
        return engine;
    }

    private IndexRunOptions Watched => new() { Monitor = _monitor };

    private static (RunProgressState State, long Done, long? Total, int Workers) Of(IndexRunSnapshot snapshot, EngineStage stage) =>
        snapshot.Find(stage) is { } found ? (found.State, found.Done, found.Total, found.Workers) : throw new InvalidOperationException($"No {stage}.");

    private async Task<IndexRunSnapshot> WhenAsync(Func<IndexRunSnapshot, bool> condition)
    {
        var until = DateTime.UtcNow + Limit;
        IndexRunSnapshot snapshot;
        while (!condition(snapshot = _monitor.GetSnapshot()))
        {
            Assert.True(DateTime.UtcNow < until, $"Not reached: {snapshot}");
            await Task.Delay(5, Ct);
        }
        return snapshot;
    }

    [Fact]
    public void A_monitor_shows_nothing_before_its_first_run_and_one_run_at_a_time()
    {
        Assert.Same(IndexRunSnapshot.None, _monitor.GetSnapshot());
        Assert.Equal(RunProgressState.Waiting, _monitor.GetSnapshot().State);

        var first = _monitor.Start(SourceA, CollectionA);
        Assert.Throws<InvalidOperationException>(() => _monitor.Start(SourceB, CollectionA));
        first.End(RunProgressState.Completed);
        var second = _monitor.Start(SourceB, CollectionB);

        // A late report of the first run does not touch the second one.
        first.Advance(EngineStage.Write, 7);
        first.End(RunProgressState.Failed);
        var snapshot = _monitor.GetSnapshot();
        Assert.Equal((SourceB, CollectionB, RunProgressState.Working), (snapshot.RunId, snapshot.CollectionId, snapshot.State));
        Assert.Empty(snapshot.Stages);
        second.End(RunProgressState.Cancelled);
        Assert.Equal(RunProgressState.Cancelled, _monitor.GetSnapshot().State);

        var third = _monitor.Start(SourceA, CollectionA);
        third.Expect(EngineStage.Parse);
        third.End(RunProgressState.Skipped);
        Assert.Equal(RunProgressState.Skipped, _monitor.GetSnapshot().State);
        Assert.Equal(RunProgressState.Waiting, Of(_monitor.GetSnapshot(), EngineStage.Parse).State);
    }

    [Fact]
    public void A_reporter_refuses_what_makes_no_sense()
    {
        var reporter = _monitor.Start(SourceA, CollectionA);
        Assert.Throws<ArgumentOutOfRangeException>(() => reporter.Enter((EngineStage)99));
        Assert.Throws<ArgumentOutOfRangeException>(() => reporter.Enter((EngineStage)(-1)));
        Assert.Throws<ArgumentOutOfRangeException>(() => reporter.Advance(EngineStage.Parse, -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => reporter.SetTotal(EngineStage.Parse, -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => reporter.SetSource(SourceA, 2, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => reporter.EndStage(EngineStage.Parse, RunProgressState.Paused));
        Assert.Throws<ArgumentOutOfRangeException>(() => reporter.End(RunProgressState.Working));
        Assert.Throws<ArgumentOutOfRangeException>(() => reporter.EndStage(EngineStage.Parse, RunProgressState.Skipped));
        Assert.Empty(_monitor.GetSnapshot().Stages);
    }

    [Fact]
    public void A_snapshot_never_changes_and_is_made_again_only_after_a_change()
    {
        var reporter = _monitor.Start(SourceA, CollectionA);
        reporter.SetTotal(EngineStage.Embed, 2, isFinal: false);
        reporter.Enter(EngineStage.Embed, "gpu");
        var before = _monitor.GetSnapshot();
        Assert.Same(before, _monitor.GetSnapshot());

        reporter.Leave(EngineStage.Embed, "gpu");
        reporter.AdvanceDevice("gpu", 3);
        reporter.Advance(EngineStage.Embed, 3);
        var after = _monitor.GetSnapshot();
        Assert.NotSame(before, after);
        Assert.Equal((RunProgressState.Working, 0L, 2L, 1), Of(before, EngineStage.Embed));
        Assert.Equal(new DeviceProgress("gpu", EmbeddingDeviceState.Active, 0, 1), Assert.Single(before.Devices));
        // More than was announced: the total is never below what is done.
        Assert.Equal((RunProgressState.Working, 3L, 3L, 0), Of(after, EngineStage.Embed));
        Assert.Equal(new DeviceProgress("gpu", EmbeddingDeviceState.Active, 3, 0), Assert.Single(after.Devices));
        Assert.False(after.Find(EngineStage.Embed)!.IsTotalFinal);
    }

    [Fact]
    public void The_end_of_a_run_ends_its_stages()
    {
        foreach (var end in new[] { RunProgressState.Completed, RunProgressState.Failed, RunProgressState.Cancelled })
        {
            var reporter = _monitor.Start(SourceA, CollectionA);
            reporter.Expect(EngineStage.Facts);
            reporter.BeginStage(EngineStage.Parse);
            reporter.EndStage(EngineStage.Parse, RunProgressState.Completed);
            reporter.Enter(EngineStage.Embed, "gpu");
            reporter.SetPaused(true);
            Assert.Equal((RunProgressState.Paused, RunProgressState.Paused), (_monitor.GetSnapshot().State, Of(_monitor.GetSnapshot(), EngineStage.Embed).State));
            reporter.End(end);

            var snapshot = _monitor.GetSnapshot();
            Assert.Equal(end, snapshot.State);
            Assert.Equal((end, 0), (Of(snapshot, EngineStage.Embed).State, Of(snapshot, EngineStage.Embed).Workers));
            Assert.Equal(RunProgressState.Completed, Of(snapshot, EngineStage.Parse).State);
            Assert.Equal(end == RunProgressState.Completed ? end : RunProgressState.Waiting, Of(snapshot, EngineStage.Facts).State);
            Assert.Equal(0, Assert.Single(snapshot.Devices).Workers);
        }
    }

    /// <summary>
    /// The count of the thread is not only the reporter's own. Under the load of the whole suite, in Release, the runtime now and then charges
    /// the thread once with a few kilobytes, less than one allocation quantum (seen: 3856, 7848 and 8104 bytes in 4 of 37 runs, never in
    /// Debug or alone), inside one call of the 90,000 that allocate nothing, a different call each time, with no collection and no
    /// compilation on the thread. An allocation of the reporter happens in every round, so a round without one is enough.
    /// </summary>
    [Fact]
    public void A_report_allocates_nothing()
    {
        var reporter = _monitor.Start(SourceA, CollectionA);
        var counts = new RunCounts { Reindexed = 1 };
        void Report(int rounds)
        {
            for (var i = 0; i < rounds; i++)
            {
                reporter.SetSource(SourceA, 1, 1);
                reporter.SetTotal(EngineStage.Embed, i);
                reporter.Enter(EngineStage.Embed, "gpu");
                reporter.SetPaused(i % 2 == 0);
                reporter.AdvanceDevice("gpu");
                reporter.SetDeviceState("gpu", EmbeddingDeviceState.Active);
                reporter.Advance(EngineStage.Embed);
                reporter.SetCounts(counts);
                reporter.Leave(EngineStage.Embed, "gpu");
            }
        }
        Report(10);
        var fewest = long.MaxValue;
        var rounds = 0;
        while (fewest != 0 && rounds < 3)
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            Report(10_000);
            fewest = Math.Min(fewest, GC.GetAllocatedBytesForCurrentThread() - before);
            rounds++;
        }
        Assert.Equal(0, fewest);
        Assert.Equal(10 + (10_000 * rounds), Of(_monitor.GetSnapshot(), EngineStage.Embed).Done);
    }

    [Fact]
    public async Task Reports_of_many_threads_are_all_counted_and_every_snapshot_fits_together()
    {
        const int Threads = 8, Rounds = 20_000;
        var reporter = _monitor.Start(SourceA, CollectionA);
        using var stop = new CancellationTokenSource();
        // A dedicated thread, like the writers below: on a CPU-constrained runner, a plain thread-pool task can be
        // starved of any time slice until the writers (all LongRunning) finish, leaving reads at 0.
        var reader = Task.Factory.StartNew(() =>
        {
            long last = 0, reads = 0;
            while (!stop.IsCancellationRequested)
            {
                var snapshot = _monitor.GetSnapshot();
                if (snapshot.Find(EngineStage.Embed) is { } stage)
                {
                    Assert.InRange(stage.Workers, 0, Threads);
                    Assert.Equal(stage.Workers, snapshot.Devices.Sum(device => device.Workers));
                    Assert.True(stage.Done >= last, "The progress went back.");
                    // A thread reports its device first, so the devices are at most one piece per thread ahead.
                    Assert.InRange(snapshot.Devices.Sum(device => device.Done) - stage.Done, 0, Threads);
                    last = stage.Done;
                }
                reads++;
            }
            return reads;
        }, Ct, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        await Task.WhenAll(Enumerable.Range(0, Threads).Select(thread => Task.Factory.StartNew(() =>
        {
            var device = thread % 2 == 0 ? "a" : "b";
            for (var i = 0; i < Rounds; i++)
            {
                reporter.Enter(EngineStage.Embed, device);
                reporter.AdvanceDevice(device);
                reporter.Advance(EngineStage.Embed);
                reporter.Leave(EngineStage.Embed, device);
            }
        }, Ct, TaskCreationOptions.LongRunning, TaskScheduler.Default)));
        await stop.CancelAsync();
        Assert.True(await reader > 0);

        var end = _monitor.GetSnapshot();
        Assert.Equal((RunProgressState.Working, (long)Threads * Rounds, null, 0), Of(end, EngineStage.Embed));
        Assert.All(end.Devices, device => Assert.Equal((Threads / 2L * Rounds, 0), (device.Done, device.Workers)));
    }

    [Fact]
    public async Task An_index_run_shows_every_document_while_it_works()
    {
        var connector = Connector(5);
        var seen = new List<IndexRunSnapshot>();
        connector.BeforeRead = _ => seen.Add(_monitor.GetSnapshot());
        var pipeline = await PipelineAsync(new IndexPipelineOptions { BatchSize = 2 });

        var result = await pipeline.RunAsync(CollectionA, [ConnectorSource.Create(SourceA, connector)], Watched, cancellationToken: Ct);

        Assert.Equal(IndexRunState.Completed, result.Run.State);
        Assert.Equal(5, seen.Count);
        for (var i = 0; i < seen.Count; i++)
        {
            Assert.Equal((result.Run.Id, CollectionA, RunProgressState.Working), (seen[i].RunId, seen[i].CollectionId, seen[i].State));
            Assert.Equal((EngineStage.Parse, SourceA, 1, 1), (seen[i].Stage, seen[i].SourceId, seen[i].SourceNumber, seen[i].SourceCount));
            Assert.Equal((RunProgressState.Working, i, 5L, 1), Of(seen[i], EngineStage.Parse));
            Assert.True(seen[i].Find(EngineStage.Parse)!.IsTotalFinal);
            // Two documents per write.
            Assert.Equal((i / 2 * 2, null, 0), (Of(seen[i], EngineStage.Write).Done, Of(seen[i], EngineStage.Write).Total, Of(seen[i], EngineStage.Write).Workers));
            Assert.Equal(i / 2 * 2, seen[i].Counts.Reindexed);
        }
        Assert.Equal(RunProgressState.Waiting, Of(seen[0], EngineStage.Write).State);
        var end = _monitor.GetSnapshot();
        Assert.Equal((RunProgressState.Completed, result.Run.Counts), (end.State, end.Counts));
        Assert.Equal([EngineStage.Parse, EngineStage.Chunk, EngineStage.Write], end.Stages.Select(stage => stage.Stage));
        Assert.All(end.Stages, stage => Assert.Equal((RunProgressState.Completed, 5L, 0), (stage.State, stage.Done, stage.Workers)));
        Assert.Equal(
            result.Run.Stages.Select(stage => (stage.Stage, stage.Count, stage.Unit)), end.Stages.Select(stage => (stage.Stage, stage.Done, stage.Unit)));

        // Nothing has changed: every document is done, none is read or written.
        await pipeline.RunAsync(CollectionA, [ConnectorSource.Create(SourceA, connector)], Watched, cancellationToken: Ct);
        end = _monitor.GetSnapshot();
        Assert.NotEqual(result.Run.Id, end.RunId);
        Assert.Equal((RunProgressState.Completed, 5L, 5L, 0), Of(end, EngineStage.Parse));
        Assert.Equal((RunProgressState.Completed, 0L, null, 0), Of(end, EngineStage.Write));
        Assert.Equal(5, seen.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_total_is_final_when_the_last_source_is_listed(bool lastFails)
    {
        var (first, second) = (Connector(3), Connector(2, "e"));
        IndexRunSnapshot? inFirst = null, inSecond = null;
        first.BeforeRead = _ => inFirst = _monitor.GetSnapshot();
        second.BeforeRead = _ => inSecond ??= _monitor.GetSnapshot();
        second.ScanFailure = lastFails ? new IOException("gone") : null;

        var result = await (await PipelineAsync()).RunAsync(
            CollectionA, [ConnectorSource.Create(SourceA, first), ConnectorSource.Create(SourceB, second)], Watched, cancellationToken: Ct);

        Assert.Equal((2L, 3L, false), (inFirst!.Find(EngineStage.Parse)!.Done, inFirst.Find(EngineStage.Parse)!.Total, inFirst.Find(EngineStage.Parse)!.IsTotalFinal));
        Assert.Equal((1, 2), (inFirst.SourceNumber, inFirst.SourceCount));
        var end = _monitor.GetSnapshot();
        Assert.Equal((SourceB, 2, 2), (end.SourceId, end.SourceNumber, end.SourceCount));
        Assert.True(end.Find(EngineStage.Parse)!.IsTotalFinal);
        if (lastFails)
        {
            Assert.Equal((IndexRunState.Failed, RunProgressState.Failed), (result.Run.State, end.State));
            Assert.Equal((RunProgressState.Failed, 3L, 3L, 0), Of(end, EngineStage.Parse));
            return;
        }
        Assert.Equal((RunProgressState.Working, 3L, 5L, 1), Of(inSecond!, EngineStage.Parse));
        Assert.Equal((RunProgressState.Completed, 5L, 5L, 0), Of(end, EngineStage.Parse));
    }

    [Fact]
    public async Task A_pause_and_a_cancelled_run_are_shown()
    {
        var budget = new ResourceBudget();
        var connector = Connector(4);
        connector.BeforeRead = key => { if (key == "d1") { budget.Pause(WorkKind.Indexing); } };
        var pipeline = await PipelineAsync(new IndexPipelineOptions { Budget = budget });
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        ConnectorSource[] sources = [ConnectorSource.Create(SourceA, connector)];
        var run = pipeline.RunAsync(CollectionA, sources, Watched, cancellationToken: cancel.Token).AsTask();

        // The documents read before the pause are written while the run waits.
        var paused = await WhenAsync(snapshot => snapshot is { State: RunProgressState.Paused, Counts.Reindexed: 2 });
        Assert.Equal((RunProgressState.Paused, 2L, 4L, 0), Of(paused, EngineStage.Parse));

        // The monitor is in use: another run does not start, and this one is still shown.
        await Assert.ThrowsAsync<InvalidOperationException>(() => pipeline.RunAsync(CollectionB, sources, Watched, cancellationToken: Ct).AsTask());
        Assert.Equal(CollectionA, _monitor.GetSnapshot().CollectionId);

        await cancel.CancelAsync();
        Assert.Equal(IndexRunState.Cancelled, (await run.WaitAsync(Limit, Ct)).Run.State);
        Assert.Equal(RunProgressState.Cancelled, _monitor.GetSnapshot().State);
        Assert.Equal((RunProgressState.Cancelled, 2L, 4L, 0), Of(_monitor.GetSnapshot(), EngineStage.Parse));

        budget.Resume(WorkKind.Indexing);
        connector.BeforeRead = null;
        await pipeline.RunAsync(CollectionA, sources, Watched, cancellationToken: Ct);
        Assert.Equal((RunProgressState.Completed, 4L, 4L, 0), Of(_monitor.GetSnapshot(), EngineStage.Parse));
    }

    [Fact]
    public async Task The_embedding_after_a_run_belongs_to_what_the_monitor_shows()
    {
        var seen = new List<IndexRunSnapshot>();
        await using var engine = await EngineAsync(new WatchedProvider(_ => seen.Add(_monitor.GetSnapshot())), Connector(5));

        var result = await engine.SyncAsync(CollectionA, run: Watched, cancellationToken: Ct);

        Assert.Equal(5, result.Embeddings!.Embedded);
        Assert.Equal(3, seen.Count);
        for (var i = 0; i < seen.Count; i++)
        {
            Assert.Equal((result.Run.Id, RunProgressState.Working, EngineStage.Embed), (seen[i].RunId, seen[i].State, seen[i].Stage));
            Assert.Equal((RunProgressState.Completed, 5L, 5L, 0), Of(seen[i], EngineStage.Parse));
            Assert.Equal((RunProgressState.Working, i * 2L, 5L, 1), Of(seen[i], EngineStage.Embed));
            Assert.Equal(i == 0 ? [] : [new DeviceProgress("gpu", EmbeddingDeviceState.Active, i * 2, 0)], seen[i].Devices);
        }
        var end = _monitor.GetSnapshot();
        Assert.Equal((RunProgressState.Completed, RunProgressState.Completed, 5L), (end.State, Of(end, EngineStage.Embed).State, Of(end, EngineStage.Embed).Done));

        // Nothing is pending: the embedding is completed with nothing to do.
        await engine.SyncAsync(CollectionA, run: Watched, cancellationToken: Ct);
        Assert.Equal((RunProgressState.Completed, 0L, 0L, 0), Of(_monitor.GetSnapshot(), EngineStage.Embed));
        Assert.Equal(3, seen.Count);
    }

    [Fact]
    public async Task An_embedding_that_stops_fails_its_stage_and_frees_the_monitor()
    {
        await using var engine = await EngineAsync(
            new WatchedProvider(call => { if (call == 2) { throw new IOException("gone"); } }), Connector(5));
        var result = await engine.SyncAsync(CollectionA, run: Watched, cancellationToken: Ct);
        Assert.Equal(IndexRunState.Completed, result.Run.State);
        Assert.Single(result.Warnings);
        // As in the journal: the documents are in the index, so the run is completed.
        Assert.Equal(RunProgressState.Completed, _monitor.GetSnapshot().State);
        Assert.Equal((RunProgressState.Failed, 2L, 5L, 0), Of(_monitor.GetSnapshot(), EngineStage.Embed));

        await engine.SyncAsync(CollectionA, run: Watched, cancellationToken: Ct);
        Assert.Equal((RunProgressState.Completed, 3L, 3L, 0), Of(_monitor.GetSnapshot(), EngineStage.Embed));
    }

    [Fact]
    public async Task A_run_that_fails_before_the_embedding_frees_the_monitor()
    {
        var connector = Connector(2);
        connector.ScanFailure = new IOException("gone");
        await using var engine = await EngineAsync(new WatchedProvider(_ => { }), connector);
        await engine.SyncAsync(CollectionA, run: Watched, cancellationToken: Ct);
        Assert.Equal((RunProgressState.Failed, RunProgressState.Waiting), (_monitor.GetSnapshot().State, Of(_monitor.GetSnapshot(), EngineStage.Embed).State));
        connector.ScanFailure = null;
        await engine.SyncAsync(CollectionA, run: Watched, cancellationToken: Ct);
        Assert.Equal(RunProgressState.Completed, _monitor.GetSnapshot().State);
    }

    [Fact]
    public async Task Reused_and_failed_passages_are_done_too()
    {
        var store = new ReusingStore(CreateStore());
        await store.OpenAsync(StoreOpenMode.ReadWrite, StoreUpgradePolicy.AllowUpgrades, Ct);
        await WriteAsync(store, Doc("b", ["one", "bad", "two"]));

        var reporter = _monitor.Start(SourceA, CollectionA);
        var result = await new CollectionEmbedder(store, new WatchedProvider(_ => { }), new CollectionEmbedderOptions { Progress = reporter })
            .RunAsync(CollectionA, cancellationToken: Ct);

        Assert.Equal((1L, 1L, 1L), (result.Reused, result.Embedded, result.Failed));
        Assert.Equal((RunProgressState.Completed, 3L, 3L, 0), Of(_monitor.GetSnapshot(), EngineStage.Embed));
        Assert.Equal(1, Assert.Single(_monitor.GetSnapshot().Devices).Done);
        // The caller started the run, so the caller ends it.
        Assert.Equal(RunProgressState.Working, _monitor.GetSnapshot().State);
        reporter.End(RunProgressState.Completed);
    }

    [Fact]
    public async Task Every_device_of_a_pool_shows_its_batches_and_what_became_of_it()
    {
        var store = await OpenStoreAsync();
        await WriteAsync(store, Doc("a", [.. Enumerable.Range(0, 20).Select(i => "text " + i)]));
        using var both = new CountdownEvent(2);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task WaitFirst(EmbeddingCall call)
        {
            if (call.Number == 1)
            {
                both.Signal();
                await release.Task.WaitAsync(Limit, Ct);
            }
        }
        var good = new TestExecutor("a", WaitFirst) { Result = _ => EmbeddingResult.Success(new float[] { 1, 0 }, 1) };
        var lost = new TestExecutor("b", async call => { await WaitFirst(call); throw TestExecutor.Lost(); });
        var reporter = _monitor.Start(SourceA, CollectionA);
        var run = Task.Run(() => new CollectionEmbedder(
            store, new PoolProvider(good, lost), new CollectionEmbedderOptions { Progress = reporter, Scheduler = EmbeddingSchedulers.AllDevices })
            .RunAsync(CollectionA, cancellationToken: Ct), Ct);

        Assert.True(await Task.Run(() => both.Wait(Limit, Ct), Ct));
        var working = _monitor.GetSnapshot();
        Assert.Equal((RunProgressState.Working, 0L, 20L, 2), Of(working, EngineStage.Embed));
        Assert.Equal(["a", "b"], working.Devices.Select(device => device.DeviceId).Order());
        Assert.All(working.Devices, device => Assert.Equal((EmbeddingDeviceState.Active, 0L, 1), (device.State, device.Done, device.Workers)));

        release.SetResult();
        var result = await run.WaitAsync(Limit, Ct);
        Assert.Equal(20, result.Embedded);
        var end = _monitor.GetSnapshot();
        Assert.Equal((RunProgressState.Completed, 20L, 20L, 0), Of(end, EngineStage.Embed));
        Assert.Equal(new DeviceProgress("a", EmbeddingDeviceState.Active, 20, 0), end.Devices.Single(device => device.DeviceId == "a"));
        Assert.Equal(new DeviceProgress("b", EmbeddingDeviceState.Lost, 0, 0), end.Devices.Single(device => device.DeviceId == "b"));
        reporter.End(RunProgressState.Completed);
    }

    [Fact]
    public async Task A_paused_pool_is_shown_as_paused()
    {
        var store = await OpenStoreAsync();
        await WriteAsync(store, Doc("a", [.. Enumerable.Range(0, 10).Select(i => "text " + i)]));
        var budget = new ResourceBudget();
        var device = new TestExecutor("a", call =>
        {
            if (call.Number == 2)
            {
                budget.Pause(WorkKind.Embedding);
            }
            return Task.CompletedTask;
        }) { Result = _ => EmbeddingResult.Success(new float[] { 1, 0 }, 1) };
        var run = Task.Run(() => new CollectionEmbedder(store, new PoolProvider(device), new CollectionEmbedderOptions
        {
            Progress = _monitor.Start(SourceA, CollectionA), Scheduler = EmbeddingSchedulers.AllDevices, Budget = budget,
        }).RunAsync(CollectionA, cancellationToken: Ct), Ct);

        var paused = await WhenAsync(snapshot => snapshot.State == RunProgressState.Paused && Of(snapshot, EngineStage.Embed) is { Done: 4, Workers: 0 });
        Assert.Equal((RunProgressState.Paused, 4L, 10L, 0), Of(paused, EngineStage.Embed));
        budget.Resume(WorkKind.Embedding);
        await run.WaitAsync(Limit, Ct);
        Assert.Equal((RunProgressState.Completed, 10L, 10L, 0), Of(_monitor.GetSnapshot(), EngineStage.Embed));
    }

    [Fact]
    public async Task A_rebuild_shows_its_documents_and_its_embedding_as_one_run()
    {
        var seen = new List<IndexRunSnapshot>();
        await using var engine = await EngineAsync(new WatchedProvider(_ => seen.Add(_monitor.GetSnapshot())), Connector(3));

        var result = await engine.RebuildAsync(CollectionA, rebuild: new RebuildOptions { Monitor = _monitor }, cancellationToken: Ct);

        Assert.True(result.IsSwapped);
        Assert.Equal(2, seen.Count);
        Assert.Equal((RunProgressState.Working, 2L, 3L, 1), Of(seen[1], EngineStage.Embed));
        var end = _monitor.GetSnapshot();
        Assert.Equal((result.Run.Run.Id, CollectionA, RunProgressState.Completed), (end.RunId, end.CollectionId, end.State));
        Assert.Equal([EngineStage.Parse, EngineStage.Chunk, EngineStage.Embed, EngineStage.Write], end.Stages.Select(stage => stage.Stage));
        Assert.All(end.Stages, stage => Assert.Equal((RunProgressState.Completed, 3L, 0), (stage.State, stage.Done, stage.Workers)));
    }

    [Fact]
    public async Task An_index_loop_of_the_application_reports_itself()
    {
        var states = new ConcurrentQueue<IndexRunSnapshot>();
        var outcome = await new IndexRunner(new InMemoryRunJournal()).RunMonitoredAsync(CollectionA, SourceA, _monitor, (context, _) =>
        {
            context.Progress!.SetTotal(EngineStage.Parse, 2);
            using (var parse = context.Measure(EngineStage.Parse))
            {
                states.Enqueue(_monitor.GetSnapshot());
                parse.Count = 2;
            }
            states.Enqueue(_monitor.GetSnapshot());
            throw new IOException("gone");
        }, Ct);

        Assert.Equal(IndexRunState.Failed, outcome.Run.State);
        Assert.Equal([(RunProgressState.Working, 0L, 2L, 1), (RunProgressState.Working, 2L, 2L, 0)], states.Select(state => Of(state, EngineStage.Parse)));
        Assert.Equal((RunProgressState.Failed, 2L, 2L, 0), Of(_monitor.GetSnapshot(), EngineStage.Parse));
    }

    [Fact]
    public async Task Without_a_monitor_the_embedder_reads_the_pending_passages_once()
    {
        async Task<int> ReadsAsync(string storage, IndexRunReporter? progress)
        {
            var reads = 0;
            var store = new FaultyStore(CreateStore(storage))
            {
                Before = name =>
                {
                    reads += name.Contains("Pending", StringComparison.Ordinal) ? 1 : 0;
                    return Task.CompletedTask;
                },
            };
            await store.OpenAsync(StoreOpenMode.ReadWrite, StoreUpgradePolicy.AllowUpgrades, Ct);
            await WriteAsync(store, Doc("a", ["one", "two", "three"]));
            await new CollectionEmbedder(store, new WatchedProvider(_ => { }), new CollectionEmbedderOptions { Progress = progress })
                .RunAsync(CollectionA, cancellationToken: Ct);
            return reads;
        }

        var without = await ReadsAsync("without", null);
        Assert.Equal(without + 1, await ReadsAsync("with", _monitor.Start(SourceA, CollectionA)));
    }
}
