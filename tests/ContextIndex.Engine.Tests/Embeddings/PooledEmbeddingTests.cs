// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Embeddings;
using ContextIndex.Engine.Events;
using ContextIndex.Engine.Indexing;
using ContextIndex.Engine.Rebuilding;
using ContextIndex.Engine.Resources;
using ContextIndex.Engine.Runs;
using ContextIndex.Engine.Storage;
using ContextIndex.Engine.Testing;

namespace ContextIndex.Engine.Tests.Embeddings;

/// <summary>Index runs with a scheduler: when a pool is opened, what is stored, and what the run reports.</summary>
public sealed class PooledEmbeddingTests : StoreTestBase<InMemoryStoreFactory>
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(60);

    private static readonly VectorSpace Space = new("m", "1", 2, EmbeddingPooling.Mean, EmbeddingNormalization.L2);

    private static EmbeddingResult ResultOf(string text) => text.Contains("bad", StringComparison.Ordinal)
        ? EmbeddingResult.Failure(new EngineMessage(EngineMessageCodes.EmbeddingTextFailed))
        : EmbeddingResult.Success(new float[] { 1, text.Length }, 3);

    private static TestExecutor Executor(string id, Func<EmbeddingCall, Task>? before = null) => new(id, before) { Result = ResultOf };

    /// <summary>A provider without a pool.</summary>
    private class AloneProvider : IEmbeddingProvider
    {
        public VectorSpace Space => PooledEmbeddingTests.Space;

        public int MaxInputTokens => 512;

        public int PreferredBatchSize => 2;

        /// <summary>The texts of the calls that did not go through a pool.</summary>
        public List<string[]> Calls { get; } = [];

        public ValueTask<IReadOnlyList<EmbeddingResult>> EmbedAsync(
            IReadOnlyList<string> inputs, EmbeddingPurpose purpose, CancellationToken cancellationToken)
        {
            Calls.Add([.. inputs]);
            return new([.. inputs.Select(ResultOf)]);
        }
    }

    /// <summary>A provider whose pool is given.</summary>
    private sealed class PoolProvider(params TestExecutor[] executors) : AloneProvider, IEmbeddingPoolSource
    {
        public List<TestPool> Pools { get; } = [];

        public List<IReadOnlyList<EmbeddingPoolDeviceUse>> Opened { get; } = [];

        public Exception? OpenFailure { get; init; }

        public Func<TestPool> Create { get; init; } = () => new TestPool(executors);

        public ValueTask<IReadOnlyList<EmbeddingPoolDevice>> ListPoolDevicesAsync(CancellationToken cancellationToken = default) =>
            new([.. executors.Select(executor => new EmbeddingPoolDevice(executor.DeviceId, executor.Info))]);

        public ValueTask<IEmbeddingPool> OpenPoolAsync(IReadOnlyList<EmbeddingPoolDeviceUse> devices, CancellationToken cancellationToken = default)
        {
            Opened.Add(devices);
            if (OpenFailure is not null)
            {
                throw OpenFailure;
            }
            Pools.Add(Create());
            return new(Pools[^1]);
        }
    }

    /// <summary>Counts the calls that run at the same time, and lets each one take a moment.</summary>
    private sealed class CountingStore(IndexStoreBase inner) : DelegatingIndexStore(inner)
    {
        private int _running;

        public int Most { get; private set; }

        public int Stored { get; private set; }

        private async ValueTask<T> CountAsync<T>(Func<ValueTask<T>> call)
        {
            Most = Math.Max(Most, Interlocked.Increment(ref _running));
            try
            {
                await Task.Delay(1);
                return await call();
            }
            finally
            {
                Interlocked.Decrement(ref _running);
            }
        }

        protected override ValueTask<PendingChunkPage> GetPendingEmbeddingsPageCoreAsync(
            string collectionId, string model, long? afterChunkId, int limit, CancellationToken cancellationToken) =>
            CountAsync(() => base.GetPendingEmbeddingsPageCoreAsync(collectionId, model, afterChunkId, limit, cancellationToken));

        protected override async ValueTask StoreEmbeddingsCoreAsync(
            string collectionId, string model, IReadOnlyList<ChunkEmbedding> embeddings, CancellationToken cancellationToken)
        {
            Stored++;
            await CountAsync(async () =>
            {
                await base.StoreEmbeddingsCoreAsync(collectionId, model, embeddings, cancellationToken);
                return true;
            });
        }
    }

    private static async Task<int> PendingAsync(IndexStoreBase store) =>
        (await store.GetPendingEmbeddingsPageAsync(CollectionA, Space.Id, null, 1_000, Ct)).Items.Count;

    /// <summary>Its timers never fire, so only full batches start, however slow the computer is.</summary>
    private sealed class StillTime : TimeProvider
    {
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
            base.CreateTimer(callback, state, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    private static Task<CollectionEmbeddingResult> RunAsync(IndexStoreBase store, IEmbeddingProvider provider, CollectionEmbedderOptions options, CancellationToken? token = null) =>
        new CollectionEmbedder(store, provider, options with { TimeProvider = new StillTime() }).RunAsync(CollectionA, SourceA, token ?? Ct).WaitAsync(Limit, Ct);

    private static string[] Texts(int count) => [.. Enumerable.Range(0, count).Select(i => new string('x', i + 1))];

    [Fact]
    public async Task Every_pending_passage_gets_its_vector_from_one_of_the_devices()
    {
        var store = await OpenStoreAsync();
        var texts = Texts(300);
        await WriteAsync(store, Doc("a", texts), Doc("b", ["other"], CollectionB));
        var events = new RecordingEventSink();
        var both = new CountdownEvent(2);
        // Neither ends its first call before the other one has begun, so both have work.
        Func<EmbeddingCall, Task> meet = call => call.Number == 1 ? Task.Run(() => both.Signal() || both.Wait(Limit, Ct), Ct) : Task.CompletedTask;
        var provider = new PoolProvider(Executor("a", meet), Executor("b", meet));

        var run = await RunAsync(store, provider, new CollectionEmbedderOptions { Events = events, Scheduler = EmbeddingSchedulers.AllDevices });

        Assert.Equal((300L, 0L, 900L), (run.Embedded, run.Failed, run.Tokens));
        Assert.Equal(0, await PendingAsync(store));
        var vectors = (await store.ReadVectorsAsync(CollectionA, Space.Id, null, 1_000, Ct)).Items;
        var chunks = (await store.GetChunksAsync([.. vectors.Select(vector => vector.ChunkId)], Ct)).ToDictionary(chunk => chunk.Id, chunk => chunk.Text);
        Assert.Equal(300, vectors.Count);
        Assert.All(vectors, vector => Assert.Equal(chunks[vector.ChunkId].Length, vector.Vector.Span[1]));

        Assert.Equal(["a", "b"], run.Devices.Select(device => device.DeviceId));
        Assert.All(run.Devices, device => Assert.True(device is { Passages: > 0, State: EmbeddingDeviceState.Active } && device.Tokens == device.Passages * 3));
        Assert.Equal(300, run.Devices.Sum(device => device.Passages));
        Assert.Equal(run.Devices.Select(device => (device.DeviceId, device.Passages)), events.OfType<EmbeddingDeviceMeasured>().Select(device => (device.DeviceId, device.Passages)));
        var stage = Assert.Single(events.OfType<StageMeasured>());
        Assert.Equal((EngineStage.Embed, 300L, (Guid?)SourceA), (stage.Stage, stage.Count, stage.RunId));
        Assert.Empty(provider.Calls);
        Assert.True(Assert.Single(provider.Pools).IsDisposed);
    }

    [Fact]
    public async Task The_scheduler_knows_what_is_to_be_done_and_its_plan_is_opened()
    {
        var store = await OpenStoreAsync();
        await WriteAsync(store, Doc("a", Texts(1_200)));
        EmbeddingPoolRequest? asked = null;
        var scheduler = new TestScheduler
        {
            Plan = request =>
            {
                asked = request;
                return new EmbeddingPoolPlan([new EmbeddingPoolDeviceUse("b") { ParallelBatches = 3 }]) { BatchTexts = 100 };
            },
        };
        var (a, b) = (Executor("a"), Executor("b"));
        var provider = new PoolProvider(a, b);

        await RunAsync(store, provider, new CollectionEmbedderOptions { Scheduler = scheduler });

        Assert.Equal(("m", 1_200L), (asked!.ModelId, asked.PendingPassages));
        Assert.Equal(["a", "b"], asked.Devices.Select(device => device.DeviceId));
        Assert.Equal(new EmbeddingPoolDeviceUse("b") { ParallelBatches = 3 }, Assert.Single(Assert.Single(provider.Opened)));
        Assert.Empty(a.Calls);
        Assert.Equal(12, b.Calls.Count);
        // Every batch is stored on its own, and the scheduler hears of it.
        Assert.Equal(12, scheduler.Completions.Count);
    }

    [Theory]
    [InlineData(null, 2)]
    [InlineData(5, 5)]
    public async Task The_provider_chooses_the_size_of_the_batches_unless_the_plan_does(int? planned, int expected)
    {
        var store = await OpenStoreAsync();
        await WriteAsync(store, Doc("a", Texts(20)));
        var device = Executor("a");
        var scheduler = new TestScheduler { Plan = _ => new EmbeddingPoolPlan([new EmbeddingPoolDeviceUse("a")]) { BatchTexts = planned } };
        await RunAsync(store, new PoolProvider(device), new CollectionEmbedderOptions { Scheduler = scheduler });
        Assert.All(device.Calls, call => Assert.Equal(expected, call.Texts.Count));
    }

    [Theory]
    [InlineData("no scheduler")]
    [InlineData("no plan")]
    [InlineData("empty plan")]
    [InlineData("throws")]
    [InlineData("no pool source")]
    public async Task Without_a_plan_the_run_works_as_without_a_scheduler(string why)
    {
        var store = await OpenStoreAsync();
        await WriteAsync(store, Doc("a", [.. Texts(5), "bad"]));
        var events = new RecordingEventSink();
        var pooled = new PoolProvider(Executor("a"));
        var provider = why == "no pool source" ? new AloneProvider() : pooled;
        var scheduler = why switch
        {
            "no scheduler" => null,
            "no plan" => new TestScheduler(),
            "empty plan" => new TestScheduler { Plan = _ => new EmbeddingPoolPlan([]) },
            "throws" => new TestScheduler { Plan = _ => throw new InvalidDataException("secret path") },
            _ => EmbeddingSchedulers.AllDevices,
        };

        var run = await RunAsync(store, provider, new CollectionEmbedderOptions { Events = events, Scheduler = scheduler });

        Assert.Equal((5L, 1L), (run.Embedded, run.Failed));
        Assert.Empty(run.Devices);
        Assert.Equal([2, 2, 2], provider.Calls.Select(call => call.Length));
        Assert.Empty(pooled.Opened);
        Assert.Single(events.OfType<StageMeasured>());
        var issues = events.OfType<EmbeddingSchedulerIssue>().ToArray();
        Assert.Equal(why == "throws" ? [new EmbeddingSchedulerIssue(EmbeddingSchedulerProblem.PlanFailed, nameof(InvalidDataException))] : [], issues.Select(issue => new EmbeddingSchedulerIssue(issue.Problem, issue.ErrorCode)));
    }

    [Fact]
    public async Task Without_pending_passages_nobody_is_asked()
    {
        var store = await OpenStoreAsync();
        await WriteAsync(store, Doc("a", "one"));
        var provider = new PoolProvider(Executor("a"));
        await RunAsync(store, provider, new CollectionEmbedderOptions { Scheduler = EmbeddingSchedulers.AllDevices });
        var events = new RecordingEventSink();
        var run = await RunAsync(store, provider, new CollectionEmbedderOptions
        {
            Events = events, Scheduler = new TestScheduler { Plan = _ => throw new InvalidOperationException("Not to be asked.") },
        });
        Assert.Equal((0L, 0), (run.Embedded, run.Devices.Count));
        Assert.Empty(events.Events);
        Assert.Single(provider.Opened);
    }

    [Fact]
    public async Task A_cancelled_plan_cancels_the_run()
    {
        var store = await OpenStoreAsync();
        await WriteAsync(store, Doc("a", "one"));
        using var cancel = new CancellationTokenSource();
        var scheduler = new TestScheduler
        {
            Plan = _ =>
            {
                cancel.Cancel();
                throw new OperationCanceledException(cancel.Token);
            },
        };
        var provider = new PoolProvider(Executor("a"));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => RunAsync(store, provider, new CollectionEmbedderOptions { Scheduler = scheduler }, cancel.Token));
        Assert.Empty(provider.Calls);
    }

    [Fact]
    public async Task A_failed_passage_stays_pending()
    {
        var store = await OpenStoreAsync();
        await WriteAsync(store, Doc("a", ["one", "bad", "bad", "two"]));
        var run = await RunAsync(store, new PoolProvider(Executor("a")), new CollectionEmbedderOptions { Scheduler = EmbeddingSchedulers.AllDevices });
        Assert.Equal((2L, 2L, EngineMessageCodes.EmbeddingTextFailed), (run.Embedded, run.Failed, run.FirstError?.Code));
        Assert.Equal(2, await PendingAsync(store));
    }

    [Fact]
    public async Task A_cancelled_run_keeps_what_was_stored_and_the_next_one_continues()
    {
        var store = await OpenStoreAsync();
        await WriteAsync(store, Doc("a", Texts(100)));
        using var cancel = new CancellationTokenSource();
        var events = new RecordingEventSink();
        var provider = new PoolProvider(Executor("a"));
        var options = new CollectionEmbedderOptions
        {
            Events = events, Scheduler = new TestScheduler { Plan = _ => new EmbeddingPoolPlan([new EmbeddingPoolDeviceUse("a")]) { BatchTexts = 5 } },
        };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => RunAsync(store, provider, options with
        {
            PageStored = result =>
            {
                if (result.Embedded == 15)
                {
                    cancel.Cancel();
                }
            },
        }, cancel.Token));

        Assert.True(provider.Pools[0].IsDisposed);
        Assert.Equal(85, await PendingAsync(store));
        Assert.Equal(15, Assert.Single(events.OfType<StageMeasured>()).Count);
        Assert.Equal(85, (await RunAsync(store, provider, options)).Embedded);
        Assert.Equal(0, await PendingAsync(store));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_passages_of_a_lost_device_go_to_another_one_or_the_run_fails(bool hasOther)
    {
        var store = await OpenStoreAsync();
        await WriteAsync(store, Doc("a", Texts(60)));
        var isLost = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var lost = Executor("a", call =>
        {
            if (call.Number < 3)
            {
                return Task.CompletedTask;
            }
            isLost.TrySetResult();
            throw TestExecutor.Lost();
        });
        // The other device computes nothing before that, so the first one always gets its three batches.
        var provider = hasOther ? new PoolProvider(lost, Executor("b", _ => isLost.Task.WaitAsync(Limit, Ct))) : new PoolProvider(lost);
        var events = new RecordingEventSink();
        var options = new CollectionEmbedderOptions
        {
            Events = events,
            Scheduler = new TestScheduler { Plan = request => new EmbeddingPoolPlan([.. request.Devices.Select(device => new EmbeddingPoolDeviceUse(device.DeviceId))]) { BatchTexts = 4 } },
        };
        if (hasOther)
        {
            var run = await RunAsync(store, provider, options);
            Assert.Equal((60L, 0L), (run.Embedded, run.Failed));
            Assert.Equal([EmbeddingDeviceState.Lost, EmbeddingDeviceState.Active], run.Devices.Select(device => device.State));
            Assert.Equal((8L, 52L), (run.Devices[0].Passages, run.Devices[1].Passages));
        }
        else
        {
            var failure = await Assert.ThrowsAsync<EmbeddingException>(() => RunAsync(store, provider, options));
            Assert.Equal(EngineMessageCodes.EmbeddingDeviceLost, failure.ErrorCode);
            Assert.Equal(52, await PendingAsync(store));
        }
        Assert.Single(events.OfType<StageMeasured>());
        Assert.True(provider.Pools[0].IsDisposed);
    }

    [Fact]
    public async Task A_pool_that_does_not_open_fails_the_run()
    {
        var store = await OpenStoreAsync();
        await WriteAsync(store, Doc("a", "one"));
        var provider = new PoolProvider(Executor("a")) { OpenFailure = TestExecutor.Lost() };
        await Assert.ThrowsAsync<EmbeddingException>(() => RunAsync(store, provider, new CollectionEmbedderOptions { Scheduler = EmbeddingSchedulers.AllDevices }));
        Assert.Empty(provider.Calls);
        Assert.Equal(1, await PendingAsync(store));
    }

    [Fact]
    public async Task A_vector_of_another_length_is_not_stored()
    {
        var store = await OpenStoreAsync();
        await WriteAsync(store, Doc("a", "one"));
        var provider = new PoolProvider(new TestExecutor("a"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => RunAsync(store, provider, new CollectionEmbedderOptions { Scheduler = EmbeddingSchedulers.AllDevices }));
        Assert.Equal(1, await PendingAsync(store));
        Assert.True(provider.Pools[0].IsDisposed);
    }

    [Fact]
    public async Task The_store_has_one_caller_at_a_time()
    {
        await using var store = new CountingStore(Factory.Create("main"));
        await store.OpenAsync(StoreOpenMode.ReadWrite, StoreUpgradePolicy.AllowUpgrades, Ct);
        await WriteAsync(store, Doc("a", Texts(400)));
        var provider = new PoolProvider(Executor("a"), Executor("b"), Executor("c"));
        var scheduler = new TestScheduler { Plan = request => new EmbeddingPoolPlan([.. request.Devices.Select(device => new EmbeddingPoolDeviceUse(device.DeviceId))]) { BatchTexts = 5 } };
        Assert.Equal(400, (await RunAsync(store, provider, new CollectionEmbedderOptions { Scheduler = scheduler })).Embedded);
        Assert.Equal((1, 80), (store.Most, store.Stored));
    }

    /// <summary>Embedding is paused until the test ends the pause.</summary>
    private sealed class PausedBudget : IResourceBudget
    {
        public TaskCompletionSource Pause { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Asked { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public ResourceLimits GetLimits(WorkKind kind) => ResourceLimits.None;

        public ValueTask WaitAsync(WorkKind kind, CancellationToken cancellationToken = default)
        {
            Asked.TrySetResult();
            return new(Pause.Task.WaitAsync(cancellationToken));
        }
    }

    [Fact]
    public async Task While_embedding_is_paused_no_pool_is_opened()
    {
        var store = await OpenStoreAsync();
        await WriteAsync(store, Doc("a", "one"));
        var budget = new PausedBudget();
        var openedInPause = false;
        var device = Executor("a");
        var provider = new PoolProvider(device)
        {
            Create = () =>
            {
                openedInPause = !budget.Pause.Task.IsCompleted;
                return new TestPool([device]);
            },
        };
        var run = RunAsync(store, provider, new CollectionEmbedderOptions { Budget = budget, Scheduler = EmbeddingSchedulers.AllDevices });
        await budget.Asked.Task.WaitAsync(Limit, Ct);
        Assert.Empty(provider.Opened);
        budget.Pause.SetResult();
        Assert.Equal(1, (await run).Embedded);
        Assert.Single(provider.Opened);
        Assert.False(openedInPause);
    }

    [Fact]
    public async Task The_engine_uses_the_scheduler_in_a_synchronisation_and_in_a_rebuild()
    {
        Assert.Throws<ArgumentNullException>(() => EngineBuilder.Create().UseEmbeddingScheduler(null!));
        var connector = new ScriptedConnector();
        connector.Set("a", "the cat sleeps");
        connector.Set("b", "an invoice");
        var events = new RecordingEventSink();
        var provider = new PoolProvider(Executor("a"));
        await using var engine = await EngineBuilder.Create(new EngineOptions { Rebuild = new RebuildOptions { Embeddings = provider } })
            .UseStore(Factory.Create("main")).UseEvents(events).UseEmbeddings(provider).UseEmbeddingScheduler(EmbeddingSchedulers.AllDevices).OpenAsync(Ct);
        engine.SetCollection(new CollectionSpec(CollectionA, [ConnectorSource.Create(SourceA, connector)]));

        var sync = await engine.SyncAsync(CollectionA, cancellationToken: Ct);

        Assert.Equal(IndexRunState.Completed, sync.Run.State);
        Assert.Equal(2, sync.Embeddings!.Embedded);
        Assert.Equal("a", Assert.Single(sync.Embeddings.Devices).DeviceId);
        Assert.Single(events.OfType<StageMeasured>(), stage => stage.Stage == EngineStage.Embed);
        Assert.Single(events.OfType<EmbeddingDeviceMeasured>());

        // A rebuild measures the stage itself, and the events of the pool are still there.
        connector.Set("c", "new text");
        var before = events.Events.Count;
        var rebuilt = await engine.RebuildAsync(CollectionA, cancellationToken: Ct);
        Assert.True(rebuilt.IsSwapped);
        var later = events.Events.Skip(before).ToArray();
        Assert.Equal(rebuilt.Embeddings!.Embedded, Assert.Single(rebuilt.Embeddings.Devices).Passages);
        Assert.True(rebuilt.Embeddings.Embedded > 0);
        Assert.Equal(rebuilt.Embeddings.Embedded, Assert.Single(later.OfType<StageMeasured>(), stage => stage.Stage == EngineStage.Embed).Count);
        Assert.Single(later.OfType<EmbeddingDeviceMeasured>());
        Assert.Empty(provider.Calls);
        Assert.Equal(2, provider.Opened.Count);
    }
}
