// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0
using ContextIndex.Engine.Embeddings;
using ContextIndex.Engine.Events;
using ContextIndex.Engine.Runs;
using ContextIndex.Engine.Scheduling;
using ContextIndex.Engine.Storage;
using ContextIndex.Engine.Store.Sqlite;
using ContextIndex.Engine.Stores;
using ContextIndex.Engine.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ContextIndex.Engine.Hosting.Tests;

/// <summary>The engine in a real generic host: starting, stopping, disposing and health.</summary>
public sealed class EngineHostTests
{
    private static readonly SearchQuery Alpha = new("alpha", ["notes"]);

    // ---- Starting ----

    [Fact]
    public async Task The_host_opens_the_engine_runs_the_scheduler_and_closes_everything()
    {
        await using var fixture = new HostFixture().AddEngine();
        Assert.Equal(new EngineHostStatus(EngineHostState.NotStarted, EngineHealth.Unhealthy), Plain(fixture.Engine.GetStatus()));
        await fixture.StartAsync();
        Assert.Equal((EngineHostState.Running, EngineHealth.Healthy), StateOf(fixture));

        fixture.Scheduler.RequestRun(HostFixture.NotesRef);
        Assert.Equal(RunOutcome.Completed, (await fixture.Events.NextAsync()).Outcome);
        var engine = fixture.Host.Services.GetRequiredService<IndexEngine>();
        Assert.Same(engine, fixture.Engine.Engine);
        Assert.Single((await engine.SearchAsync(Alpha)).Hits);

        await fixture.StopAsync();
        Assert.Equal((EngineHostState.Stopped, EngineHealth.Unhealthy), StateOf(fixture));
        Assert.Equal(["store"], fixture.Disposed);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => engine.SearchAsync(Alpha).AsTask());
        await fixture.DisposeHostAsync();
        Assert.Equal(["store"], fixture.Disposed);
        Assert.Empty(fixture.Log.Entries);
    }

    [Fact]
    public async Task The_engine_works_in_a_host_of_the_older_host_builder_too()
    {
        using var host = new HostBuilder().ConfigureServices(services =>
        {
            services.AddSingleton<IndexStoreBase>(_ => new InMemoryIndexStore());
            services.AddContextIndexEngine();
        }).Build();
        await host.StartAsync();
        Assert.Equal(EngineHealth.Healthy, host.Services.GetRequiredService<EngineHost>().GetStatus().Health);
        await host.StopAsync();
    }

    [Fact]
    public async Task Other_hosted_services_can_use_the_engine_from_their_start_to_their_end_whatever_the_order()
    {
        await using var fixture = new HostFixture();
        fixture.Services.AddHostedService<FirstUser>();
        fixture.AddEngine();
        fixture.Services.AddHostedService<LastUser>();
        await fixture.StartAsync();
        await fixture.StopAsync();
        Assert.All(fixture.Host.Services.GetServices<IHostedService>().OfType<User>(), user => Assert.Equal(2, user.Searches));
        Assert.Equal(2, fixture.Host.Services.GetServices<IHostedService>().OfType<User>().Count());
    }

    [Fact]
    public async Task Before_the_start_the_engine_cannot_be_taken_and_that_is_not_remembered()
    {
        await using var fixture = new HostFixture().AddEngine();
        Assert.Throws<InvalidOperationException>(() => fixture.Host.Services.GetRequiredService<IndexEngine>());
        await fixture.StartAsync();
        Assert.NotNull(fixture.Host.Services.GetRequiredService<IndexEngine>());
    }

    [Fact]
    public async Task A_store_that_does_not_open_fails_the_start_and_is_disposed()
    {
        await using var fixture = new HostFixture();
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".db");
        fixture.Services.AddSingleton<IndexStoreBase>(_ => new SqliteIndexStore(path));
        fixture.Services.AddContextIndexEngine(options => options.StoreMode = StoreOpenMode.ReadOnly);
        var failure = await Assert.ThrowsAnyAsync<Exception>(fixture.StartAsync);
        var status = fixture.Engine.GetStatus();
        Assert.Equal((EngineHostState.Failed, EngineHealth.Unhealthy), (status.State, status.Health));
        Assert.Equal(Assert.IsAssignableFrom<IEngineMessageException>(failure).ErrorCode, status.ErrorCode);
        Assert.Equal(LogLevel.Error, Assert.Single(fixture.Log.Entries).Level);
        Assert.Throws<InvalidOperationException>(() => fixture.Engine.Engine);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public async Task A_failing_set_up_fails_the_start_and_the_store_is_closed_with_the_host()
    {
        await using var fixture = new HostFixture().AddEngine(
            options => options.OnOpened = (_, _, _) => throw new FormatException("not shown"));
        await Assert.ThrowsAsync<FormatException>(fixture.StartAsync);
        Assert.Equal(nameof(FormatException), fixture.Engine.GetStatus().ErrorCode);
        var engine = fixture.Engine;
        Assert.Equal(EngineHostState.Failed, engine.GetStatus().State);
        await fixture.DisposeHostAsync();
        Assert.Equal(["store"], fixture.Disposed);
        Assert.Equal(EngineHostState.Failed, engine.GetStatus().State);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Exactly_one_kind_of_store_is_needed(bool both)
    {
        await using var fixture = new HostFixture();
        if (both)
        {
            fixture.Services.AddSingleton<IndexStoreBase>(_ => new InMemoryIndexStore());
            fixture.Services.AddSingleton(_ => new StoreSet());
        }
        fixture.Services.AddContextIndexEngine();
        Assert.Contains("StoreSet", (await Assert.ThrowsAsync<InvalidOperationException>(fixture.StartAsync)).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_container_has_one_engine()
    {
        var services = new ServiceCollection().AddContextIndexEngine();
        Assert.Throws<InvalidOperationException>(() => services.AddContextIndexEngine());
    }

    [Fact]
    public async Task Several_stores_are_used_and_closed()
    {
        await using var fixture = new HostFixture();
        fixture.Services.AddSingleton(_ =>
        {
            var stores = new StoreSet();
            stores.Register(new StoreRegistration("one", _ => new TrackedStore(fixture.Disposed)));
            return stores;
        });
        fixture.Services.AddContextIndexEngine(options => options.OnOpened = (services, engine, _) =>
        {
            engine.SetCollection(fixture.Notes with { StoreId = "one" });
            services.GetRequiredService<RunScheduler>().SetSchedule(new CollectionSchedule(new CollectionRef("notes", "one")));
            return ValueTask.CompletedTask;
        });
        await fixture.StartAsync();
        fixture.Scheduler.RequestRun(new CollectionRef("notes", "one"));
        Assert.Equal(RunOutcome.Completed, (await fixture.Events.NextAsync()).Outcome);
        Assert.Single((await fixture.Engine.Engine.SearchStoresAsync(Alpha)).Hits);
        Assert.Equal(EngineHealth.Healthy, fixture.Engine.GetStatus().Health);
        await fixture.StopAsync();
        Assert.Equal(["store"], fixture.Disposed);
    }

    [Fact]
    public async Task Without_the_scheduler_the_application_synchronises_itself()
    {
        await using var fixture = new HostFixture().AddEngine(options => options.UseScheduler = false);
        await fixture.StartAsync();
        Assert.Null(fixture.Host.Services.GetService<RunScheduler>());
        Assert.Equal(IndexRunState.Completed, (await fixture.Engine.Engine.SyncAsync("notes")).Run.State);
        Assert.Equal(EngineHealth.Healthy, fixture.Engine.GetStatus().Health);
        await fixture.StopAsync();
        Assert.Equal(EngineHostState.Stopped, fixture.Engine.GetStatus().State);
    }

    // ---- Search by meaning ----

    private static async Task<int> PendingAsync(HostFixture fixture) =>
        (await fixture.Engine.Engine.Store!.GetPendingEmbeddingsPageAsync("notes", "any model", null, 10)).Items.Count;

    [Fact]
    public async Task With_a_registered_provider_a_scheduled_run_embeds_and_the_search_uses_the_vectors()
    {
        await using var fixture = new HostFixture().AddEngine();
        fixture.Services.AddSingleton<IEmbeddingProvider>(_ => new FakeEmbeddings(fixture.Disposed));
        await fixture.StartAsync();
        fixture.Scheduler.RequestRun(HostFixture.NotesRef);
        Assert.Equal(RunOutcome.Completed, (await fixture.Events.NextAsync()).Outcome);
        Assert.Equal(1, await fixture.Events.EmbeddedAsync());
        var provider = (FakeEmbeddings)fixture.Host.Services.GetRequiredService<IEmbeddingProvider>();
        Assert.Empty((await fixture.Engine.Engine.Store!.GetPendingEmbeddingsPageAsync("notes", provider.Space.Id, null, 10)).Items);
        var result = await fixture.Engine.Engine.SearchAsync(new SearchQuery("something else", ["notes"], SearchMode.Semantic));
        Assert.Equal("a.md", Assert.Single(result.Hits).Citation.Passage.DocumentKey);
        Assert.Equal([EmbeddingPurpose.Passage, EmbeddingPurpose.Query], provider.Calls);
        await fixture.StopAsync();
        await fixture.DisposeHostAsync();
        Assert.Equal(["store", "embeddings"], fixture.Disposed);
    }

    [Fact]
    public async Task Without_a_provider_the_passages_stay_pending_and_the_search_is_by_words()
    {
        await using var fixture = new HostFixture().AddEngine(options => options.UseScheduler = false);
        await fixture.StartAsync();
        var run = await fixture.Engine.Engine.SyncAsync("notes");
        Assert.Equal(IndexRunState.Completed, run.Run.State);
        Assert.Null(run.Embeddings);
        Assert.Empty(run.Warnings);
        Assert.Equal(1, await PendingAsync(fixture));
        Assert.Single((await fixture.Engine.Engine.SearchAsync(Alpha)).Hits);
        Assert.Empty((await fixture.Engine.Engine.SearchAsync(new SearchQuery("something else", ["notes"], SearchMode.Semantic))).Hits);
        Assert.DoesNotContain(fixture.Events.All, item => item is StageMeasured { Stage: EngineStage.Embed });
    }

    // ---- Stopping ----

    [Fact]
    public async Task Stopping_cancels_the_run_and_the_next_host_continues_it()
    {
        var saved = new InMemoryScheduleStore();
        await using (var first = new HostFixture())
        {
            var executor = AddGatedExecutor(first, ignoresCancellation: false);
            first.Services.AddSingleton<IScheduleStore>(saved);
            first.AddEngine();
            await first.StartAsync();
            first.Scheduler.RequestRun(HostFixture.NotesRef);
            await executor().Started.Task.WaitAsync(HostFixture.Limit);
            Assert.Equal(1, first.Engine.GetStatus().RunningRuns);
            await first.StopAsync();
            Assert.Equal(RunOutcome.Stopped, (await first.Events.NextAsync()).Outcome);
            Assert.Equal(EngineHostState.Stopped, first.Engine.GetStatus().State);
        }
        var state = Assert.Single(await saved.LoadAsync());
        Assert.Equal((RunTrigger.Manual, 0), (state.PendingTrigger, state.ConsecutiveFailures));

        await using var second = new HostFixture();
        second.Services.AddSingleton<IScheduleStore>(saved);
        second.AddEngine();
        await second.StartAsync();
        Assert.Equal(RunOutcome.Completed, (await second.Events.NextAsync()).Outcome);
    }

    [Fact]
    public async Task A_run_that_does_not_stop_holds_up_neither_the_stop_nor_the_disposal()
    {
        var saved = new InMemoryScheduleStore();
        await using var fixture = new HostFixture();
        var executor = AddGatedExecutor(fixture, ignoresCancellation: true);
        var limit = TimeSpan.FromMilliseconds(200);
        var clock = new RecordingClock();
        fixture.Services.AddSingleton<IScheduleStore>(saved).AddSingleton<TimeProvider>(clock);
        fixture.AddEngine(options => options.StopTimeout = limit);
        await fixture.StartAsync();
        var gate = executor();
        fixture.Scheduler.RequestRun(HostFixture.NotesRef);
        await gate.Started.Task.WaitAsync(HostFixture.Limit);

        await fixture.StopAsync();
        Assert.Contains((LogLevel.Warning, "Index runs did not stop in time."), fixture.Log.Entries);
        Assert.Equal(RunTrigger.Manual, Assert.Single(await saved.LoadAsync()).PendingTrigger);
        await fixture.DisposeHostAsync();
        gate.Gate.SetResult();
        Assert.Single(clock.Delays, limit);
    }

    [Fact]
    public async Task Engine_work_that_does_not_stop_holds_up_neither_the_stop_nor_the_disposal()
    {
        var lease = new StuckLease();
        await using var fixture = new HostFixture();
        fixture.Services.AddSingleton<IWriteLease>(lease);
        fixture.AddEngine(options => options.StopTimeout = TimeSpan.FromMilliseconds(200));
        await fixture.StartAsync();
        var engine = fixture.Engine;
        var run = engine.Engine.SyncAsync("notes").AsTask();
        await lease.Entered.Task.WaitAsync(HostFixture.Limit);

        await fixture.StopAsync();
        Assert.Equal(EngineHostState.Stopping, engine.GetStatus().State);
        Assert.Contains((LogLevel.Warning, "The engine did not close in time."), fixture.Log.Entries);
        await fixture.DisposeHostAsync();
        Assert.False(run.IsCompleted);
        lease.Release.SetResult();
        Assert.NotEqual(IndexRunState.Completed, (await run.WaitAsync(HostFixture.Limit)).Run.State);
    }

    [Fact]
    public async Task Disposing_without_a_stop_stops_the_runs_before_the_engine_and_the_journal_last()
    {
        var saved = new InMemoryScheduleStore();
        await using var fixture = new HostFixture();
        var executor = AddGatedExecutor(fixture, ignoresCancellation: false);
        fixture.Services.AddSingleton<IRunJournal>(_ => new TrackedJournal(fixture.Disposed));
        fixture.Services.AddSingleton<IScheduleStore>(saved);
        fixture.AddEngine();
        await fixture.StartAsync();
        var engine = fixture.Engine;
        fixture.Scheduler.RequestRun(HostFixture.NotesRef);
        await executor().Started.Task.WaitAsync(HostFixture.Limit);

        await fixture.DisposeHostAsync();
        Assert.Equal(RunOutcome.Stopped, (await fixture.Events.NextAsync()).Outcome);
        Assert.Equal(0, Assert.Single(await saved.LoadAsync()).ConsecutiveFailures);
        Assert.Equal(["store", "journal"], fixture.Disposed);
        Assert.Equal(EngineHostState.Stopped, engine.GetStatus().State);
    }

    [Fact]
    public async Task When_the_host_gives_up_waiting_the_disposal_still_closes_everything()
    {
        await using var fixture = new HostFixture();
        var executor = AddGatedExecutor(fixture, ignoresCancellation: true);
        fixture.AddEngine();
        await fixture.StartAsync();
        var engine = fixture.Engine;
        var gate = executor();
        fixture.Scheduler.RequestRun(HostFixture.NotesRef);
        await gate.Started.Task.WaitAsync(HostFixture.Limit);

        _ = await Record.ExceptionAsync(() => fixture.Host.StopAsync(new CancellationToken(canceled: true)).WaitAsync(HostFixture.Limit));
        Assert.Equal(1, engine.GetStatus().RunningRuns);
        var disposal = fixture.DisposeHostAsync();
        gate.Gate.SetResult();
        await disposal;
        Assert.Equal(["store"], fixture.Disposed);
        Assert.Equal((0, EngineHostState.Stopped), (engine.GetStatus().RunningRuns, engine.GetStatus().State));
    }

    [Fact]
    public async Task An_index_in_files_survives_a_restart_and_the_files_are_free_afterwards()
    {
        var folder = Directory.CreateTempSubdirectory("engine-hosting-db-");
        await using var fixture = new HostFixture();
        for (var start = 0; start < 2; start++)
        {
            await using var current = new HostFixture();
            current.Services.AddSingleton<IndexStoreBase>(_ => new SqliteIndexStore(Path.Combine(folder.FullName, "index.db")));
            current.Services.AddSingleton<IRunJournal>(_ => new SqliteRunJournal(Path.Combine(folder.FullName, "runs.db")));
            current.Services.AddContextIndexEngine(options => options.OnOpened = (services, engine, _) =>
            {
                engine.SetCollection(fixture.Notes);
                services.GetRequiredService<RunScheduler>().SetSchedule(new CollectionSchedule(HostFixture.NotesRef));
                return ValueTask.CompletedTask;
            });
            await current.StartAsync();
            Assert.Equal(start, (await current.Engine.Engine.SearchAsync(Alpha)).Hits.Count);
            current.Scheduler.RequestRun(HostFixture.NotesRef);
            Assert.Equal(RunOutcome.Completed, (await current.Events.NextAsync()).Outcome);
            var runs = await current.Host.Services.GetRequiredService<IRunJournal>().ListAsync(new RunListQuery { CollectionId = "notes" });
            Assert.Equal(start + 1, runs.Count);
            await current.StopAsync();
        }
        folder.Delete(recursive: true);
    }

    // ---- Health ----

    [Fact]
    public async Task A_scheduler_that_cannot_start_degrades_the_engine_but_searches_work()
    {
        await using var fixture = new HostFixture();
        fixture.Services.AddSingleton<IScheduleStore, BrokenScheduleStore>();
        fixture.AddEngine();
        await fixture.StartAsync();
        await UntilAsync(() => fixture.Engine.GetStatus().ErrorCode is not null);
        var status = fixture.Engine.GetStatus();
        Assert.Equal((EngineHostState.Running, EngineHealth.Degraded), (status.State, status.Health));
        Assert.Equal(nameof(IOException), status.ErrorCode);
        Assert.Empty((await fixture.Engine.Engine.SearchAsync(Alpha)).Hits);
        await fixture.StopAsync();
        Assert.Equal(EngineHostState.Stopped, fixture.Engine.GetStatus().State);
    }

    [Fact]
    public async Task The_status_counts_what_the_collections_do()
    {
        await using var fixture = new HostFixture();
        var battery = new RunSwitch("OnBattery");
        fixture.Services.AddSingleton<IRunCondition>(battery);
        fixture.Services.AddSingleton<IRunExecutor>(new FailingExecutor());
        fixture.AddEngine(options => options.ConfigureScheduler = (_, scheduler) =>
            scheduler with { PermanentFailures = new HashSet<string> { "Blocks" } });
        await fixture.StartAsync();
        foreach (var id in new[] { "Blocks", "Retries", "waits", "paused" })
        {
            fixture.Scheduler.SetSchedule(new CollectionSchedule(new CollectionRef(id)));
        }
        fixture.Scheduler.RequestRun(new CollectionRef("Blocks"));
        fixture.Scheduler.RequestRun(new CollectionRef("Retries"));
        await fixture.Events.NextAsync();
        await fixture.Events.NextAsync();
        battery.Set(allowsRuns: false);
        fixture.Scheduler.RequestRun(new CollectionRef("waits"));
        fixture.Scheduler.Pause(new CollectionRef("paused"));

        var status = fixture.Engine.GetStatus();
        Assert.Equal(EngineHealth.Degraded, status.Health);
        Assert.Equal((0, 2, 1), (status.RunningRuns, status.WaitingRuns, status.PausedCollections));
        Assert.Equal((2, 1, 0), (status.FailingCollections, status.BlockedCollections, status.UnwatchedFolders));
        Assert.Equal(["OnBattery"], status.BlockingConditions);
        Assert.Null(status.ErrorCode);
    }

    [Fact]
    public async Task An_index_of_another_format_degrades_the_engine_and_a_missing_folder_is_only_counted()
    {
        var storage = new InMemoryStorage();
        await using (var old = new InMemoryIndexStore(storage))
        {
            await EngineStoreOpener.OpenAsync(old, new EngineStoreOpenOptions { EngineFormat = "format-0" });
        }
        await using var fixture = new HostFixture();
        fixture.Services.AddSingleton<IndexStoreBase>(_ => new InMemoryIndexStore(storage));
        fixture.Services.AddContextIndexEngine();
        await fixture.StartAsync();
        Assert.Equal((true, EngineHealth.Degraded), (fixture.Engine.GetStatus().RebuildRequired, fixture.Engine.GetStatus().Health));

        await using var several = new HostFixture();
        several.Services.AddSingleton(_ =>
        {
            var stores = new StoreSet();
            stores.Register(new StoreRegistration("one", _ => new InMemoryIndexStore(storage)));
            return stores;
        });
        several.Services.AddContextIndexEngine();
        await several.StartAsync();
        Assert.Equal(EngineHealth.Healthy, several.Engine.GetStatus().Health);
        _ = await several.Engine.Engine.SearchStoresAsync(Alpha);
        Assert.Equal((true, EngineHealth.Degraded), (several.Engine.GetStatus().RebuildRequired, several.Engine.GetStatus().Health));

        await using var other = new HostFixture().AddEngine();
        await other.StartAsync();
        var missing = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        other.Scheduler.SetSchedule(new CollectionSchedule(HostFixture.NotesRef) { WatchedFolders = [new(missing)] });
        await UntilAsync(() => other.Engine.GetStatus().UnwatchedFolders == 1);
        Assert.Equal((false, EngineHealth.Healthy), (other.Engine.GetStatus().RebuildRequired, other.Engine.GetStatus().Health));
    }

    private static (EngineHostState State, EngineHealth Health) StateOf(HostFixture fixture) =>
        fixture.Engine.GetStatus() is var status ? (status.State, status.Health) : default;

    /// <summary>The records compare lists by reference.</summary>
    private static EngineHostStatus Plain(EngineHostStatus status) =>
        status with { BlockingConditions = new EngineHostStatus(status.State, status.Health).BlockingConditions };

    private static async Task UntilAsync(Func<bool> condition)
    {
        using var limit = new CancellationTokenSource(HostFixture.Limit);
        while (!condition())
        {
            await Task.Delay(5, limit.Token);
        }
    }

    private static Func<GatedExecutor> AddGatedExecutor(HostFixture fixture, bool ignoresCancellation)
    {
        fixture.Services.AddSingleton<IRunExecutor>(
            services => new GatedExecutor(services.GetRequiredService<IndexEngine>(), ignoresCancellation));
        return () => (GatedExecutor)fixture.Host.Services.GetRequiredService<IRunExecutor>();
    }

    /// <summary>The system clock, with the delays somebody waited for.</summary>
    private sealed class RecordingClock : TimeProvider
    {
        public System.Collections.Concurrent.ConcurrentQueue<TimeSpan> Delays { get; } = [];

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Delays.Enqueue(dueTime);
            return base.CreateTimer(callback, state, dueTime, period);
        }
    }

    private abstract class User(EngineHost host) : IHostedService
    {
        public int Searches { get; private set; }

        public Task StartAsync(CancellationToken cancellationToken) => SearchAsync();

        public Task StopAsync(CancellationToken cancellationToken) => SearchAsync();

        private async Task SearchAsync()
        {
            await host.Engine.SearchAsync(Alpha);
            Searches++;
        }
    }

    private sealed class FirstUser(EngineHost host) : User(host);

    private sealed class LastUser(EngineHost host) : User(host);

    private sealed class BrokenScheduleStore : IScheduleStore
    {
        public ValueTask<IReadOnlyList<ScheduleState>> LoadAsync(CancellationToken cancellationToken = default) => throw new IOException();

        public ValueTask SaveAsync(ScheduleState state, CancellationToken cancellationToken = default) => ValueTask.CompletedTask;

        public ValueTask RemoveAsync(CollectionRef collection, CancellationToken cancellationToken = default) => ValueTask.CompletedTask;
    }

    /// <summary>Every run fails with the id of its collection as the code.</summary>
    private sealed class FailingExecutor : IRunExecutor
    {
        public ValueTask<Indexing.IndexRunResult> RunAsync(
            ScheduledRun run, IProgress<Indexing.IndexProgress> progress, CancellationToken cancellationToken = default) =>
            new(new Indexing.IndexRunResult(
                new IndexRun
                {
                    Id = Guid.NewGuid(),
                    CollectionId = run.Collection.CollectionId,
                    State = IndexRunState.Failed,
                    ReasonCode = run.Collection.CollectionId,
                    StartedAt = DateTimeOffset.UnixEpoch,
                },
                [], null, null));
    }

    /// <summary>A lease that does not listen to cancellation, like a blocked network drive.</summary>
    private sealed class StuckLease : IWriteLease
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async ValueTask<WriteLeaseResult> TryAcquireAsync(
            string storeId, string collectionId, CancellationToken cancellationToken = default)
        {
            Entered.TrySetResult();
            await Release.Task;
            return await InProcessWriteLease.Instance.TryAcquireAsync(storeId, collectionId, cancellationToken);
        }
    }
}
