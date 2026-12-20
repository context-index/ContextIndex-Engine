// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0
using System.Collections.Concurrent;
using ContextIndex.Engine.Events;
using ContextIndex.Engine.Files;
using ContextIndex.Engine.Indexing;
using ContextIndex.Engine.Runs;
using ContextIndex.Engine.Testing;

namespace ContextIndex.Engine.Scheduling.Tests;

/// <summary>The scheduler with the real engine, real threads and the real clock. Waiting is for events, never for a time.</summary>
public sealed class EngineAndStressTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromMinutes(2);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_file_change_is_found_by_a_search()
    {
        using var folder = new TemporaryFolder();
        await File.WriteAllTextAsync(Path.Combine(folder.Path, "a.md"), "alpha", Ct);
        await using var engine = await EngineBuilder.Create().UseStore(new InMemoryIndexStore()).OpenAsync(Ct);
        var collection = new CollectionSpec("notes", [FileSource.Create(Guid.NewGuid(), folder.Path, ScanPolicy.Documents)]);
        engine.SetCollection(collection);
        var ended = new EndedSink();
        var scheduler = new RunScheduler(new EngineRunExecutor(engine), new SchedulerOptions
        {
            Consent = RunConsent.Approve,
            Events = ended,
            ChangeQuietPeriod = TimeSpan.FromMilliseconds(50),
        });
        scheduler.SetSchedule(CollectionSchedule.Watch(collection));
        using var stop = new CancellationTokenSource();
        var running = scheduler.RunAsync(stop.Token);
        Assert.Equal(RunOutcome.Completed, (await ended.NextAsync()).Outcome);
        Assert.Single((await engine.SearchAsync(new SearchQuery("alpha", ["notes"]), Ct)).Hits);

        await File.WriteAllTextAsync(Path.Combine(folder.Path, "b.md"), "beta", Ct);
        do
        {
            Assert.Equal(RunOutcome.Completed, (await ended.NextAsync()).Outcome);
        }
        while ((await engine.SearchAsync(new SearchQuery("beta", ["notes"]), Ct)).Hits.Count == 0);
        await stop.CancelAsync();
        await running.WaitAsync(Limit, Ct);
    }

    [Fact]
    public async Task A_collection_whose_write_lease_is_held_runs_when_it_is_free()
    {
        var lease = new HeldLease();
        var journal = new InMemoryRunJournal();
        await using var engine = await EngineBuilder.Create()
            .UseStore(new InMemoryIndexStore()).UseRunJournal(journal).UseWriteLease(lease).OpenAsync(Ct);
        using var folder = new TemporaryFolder();
        engine.SetCollection(new CollectionSpec("notes", [FileSource.Create(Guid.NewGuid(), folder.Path, ScanPolicy.Documents)]));
        var ended = new EndedSink();
        var scheduler = new RunScheduler(new EngineRunExecutor(engine), new SchedulerOptions
        {
            Events = ended,
            BusyRetry = new RetryDelays(TimeSpan.FromMilliseconds(1), TimeSpan.FromMilliseconds(5)),
        });
        scheduler.SetSchedule(new CollectionSchedule(new CollectionRef("notes")));
        using var stop = new CancellationTokenSource();
        var running = scheduler.RunAsync(stop.Token);
        scheduler.RequestRun(new CollectionRef("notes"));
        Assert.Equal(RunOutcome.Busy, (await ended.NextAsync()).Outcome);
        lease.IsFree = true;
        RunEnded last;
        do
        {
            last = await ended.NextAsync();
        }
        while (last.Outcome == RunOutcome.Busy);
        Assert.Equal(RunOutcome.Completed, last.Outcome);
        Assert.Equal(IndexRunState.Completed, (await journal.GetAsync(last.RunId!.Value, Ct))!.State);
        await stop.CancelAsync();
        await running.WaitAsync(Limit, Ct);
    }

    [Fact]
    public async Task Many_collections_under_load_keep_every_rule()
    {
        const int Collections = 200;
        const int Threads = 8;
        const int RequestsPerThread = 2_000;
        var executor = new CheckingExecutor(maxConcurrent: 6, laneOf: id => id.StartsWith("slow", StringComparison.Ordinal), laneLimit: 2);
        var events = new RecordingEventSink();
        var power = new RunSwitch("OnBattery");
        var scheduler = new RunScheduler(executor, new SchedulerOptions
        {
            MaxConcurrentRuns = 6,
            Lanes = new Dictionary<string, int> { ["slow"] = 2 },
            Consent = RunConsent.Approve,
            Conditions = [power],
            Events = events,
            FailureRetry = new RetryDelays(TimeSpan.FromMilliseconds(1), TimeSpan.FromMilliseconds(4)),
        });
        var ids = Enumerable.Range(0, Collections).Select(i => new CollectionRef((i % 10 == 0 ? "slow" : "c") + i)).ToArray();
        foreach (var id in ids)
        {
            scheduler.SetSchedule(new CollectionSchedule(id) { Lane = id.CollectionId.StartsWith("slow", StringComparison.Ordinal) ? "slow" : null });
        }
        using var stop = new CancellationTokenSource();
        var running = scheduler.RunAsync(stop.Token);
        await Task.WhenAll(Enumerable.Range(0, Threads).Select(thread => Task.Run(() =>
        {
            var random = new Random(thread);
            for (var i = 0; i < RequestsPerThread; i++)
            {
                var id = ids[random.Next(ids.Length)];
                switch (random.Next(20))
                {
                    case 0:
                        scheduler.Cancel(id);
                        break;
                    case 1:
                        scheduler.Pause(id);
                        break;
                    case 2:
                        scheduler.Resume(id);
                        break;
                    case 3:
                        power.Set(random.Next(2) == 0);
                        break;
                    case 4:
                        scheduler.GetStatus();
                        break;
                    default:
                        scheduler.RequestRun(id, new RunRequestOptions { Priority = (RunPriority)random.Next(3) });
                        break;
                }
            }
        }, Ct))).WaitAsync(Limit, Ct);

        // One last request each: after it every collection must run once more and come to rest. The runs are so short that they may never
        // overlap on a busy computer, so from here on they wait for each other until all places were in use once.
        power.Set(true);
        executor.HoldRunsUntilFull();
        var before = ids.ToDictionary(id => id, id => executor.Started(id));
        foreach (var id in ids)
        {
            scheduler.RequestRun(id);
        }
        await executor.Full.WaitAsync(Limit, Ct);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        limit.CancelAfter(Limit);
        while (scheduler.GetStatus().Collections.Any(status => status.Activity != CollectionActivity.Idle))
        {
            await Task.Delay(5, limit.Token);
        }
        Assert.All(ids, id => Assert.True(executor.Started(id) > before[id]));
        await stop.CancelAsync();
        await running.WaitAsync(Limit, Ct);

        Assert.Empty(executor.Violations);
        Assert.Equal(6, executor.Peak);
        foreach (var ticket in events.Events.Where(e => e is RunQueued or RunStarted or RunProgressed or RunEnded).GroupBy(TicketOf))
        {
            AssertOrder([.. ticket]);
        }
    }

    private static long TicketOf(EngineEvent engineEvent) => engineEvent switch
    {
        RunQueued e => e.Ticket,
        RunStarted e => e.Ticket,
        RunProgressed e => e.Ticket,
        RunEnded e => e.Ticket,
        _ => 0,
    };

    private static void AssertOrder(EngineEvent[] events)
    {
        Assert.IsType<RunQueued>(events[0]);
        var works = false;
        var attempt = 0;
        foreach (var engineEvent in events.Skip(1))
        {
            switch (engineEvent)
            {
                case RunStarted started:
                    Assert.False(works);
                    Assert.Equal(++attempt, started.Attempt);
                    works = true;
                    break;
                case RunProgressed:
                    Assert.True(works);
                    break;
                case RunEnded ended:
                    Assert.True(works || ended.Outcome == RunOutcome.Cancelled);
                    works = false;
                    break;
                default:
                    Assert.Fail("A ticket is queued once.");
                    break;
            }
        }
        Assert.True(Assert.IsType<RunEnded>(events[^1]).Outcome is RunOutcome.Completed or RunOutcome.Cancelled);
    }

    private sealed class EndedSink : IEngineEventSink
    {
        private readonly System.Threading.Channels.Channel<RunEnded> _ended = System.Threading.Channels.Channel.CreateUnbounded<RunEnded>();

        public void Publish(EngineEvent engineEvent)
        {
            if (engineEvent is RunEnded ended)
            {
                _ended.Writer.TryWrite(ended);
            }
        }

        public Task<RunEnded> NextAsync() => _ended.Reader.ReadAsync(Ct).AsTask().WaitAsync(Limit, Ct);
    }

    private sealed class HeldLease : IWriteLease
    {
        public volatile bool IsFree;

        public ValueTask<WriteLeaseResult> TryAcquireAsync(string storeId, string collectionId, CancellationToken cancellationToken = default) =>
            IsFree ? InProcessWriteLease.Instance.TryAcquireAsync(storeId, collectionId, cancellationToken) : new(WriteLeaseResult.Busy("another process"));
    }

    private sealed class CheckingExecutor(int maxConcurrent, Func<string, bool> laneOf, int laneLimit) : IRunExecutor
    {
        private readonly ConcurrentDictionary<CollectionRef, int> _active = new();
        private readonly ConcurrentDictionary<CollectionRef, int> _started = new();
        private readonly TaskCompletionSource _full = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private volatile bool _holdsRuns;
        private int _running;
        private int _inLane;
        private int _peak;

        public ConcurrentQueue<string> Violations { get; } = new();

        public int Peak => _peak;

        /// <summary>Ends when as many runs as allowed worked at the same time.</summary>
        public Task Full => _full.Task;

        /// <summary>Runs that start from now on keep their place until <see cref="Full"/> ends.</summary>
        public void HoldRunsUntilFull() => _holdsRuns = true;

        public int Started(CollectionRef collection) => _started.GetValueOrDefault(collection);

        public async ValueTask<IndexRunResult> RunAsync(
            ScheduledRun run, IProgress<IndexProgress> progress, CancellationToken cancellationToken = default)
        {
            var isInLane = laneOf(run.Collection.CollectionId);
            var number = _started.AddOrUpdate(run.Collection, 1, (_, count) => count + 1);
            if (_active.AddOrUpdate(run.Collection, 1, (_, count) => count + 1) != 1)
            {
                Violations.Enqueue("A collection runs twice.");
            }
            var running = Interlocked.Increment(ref _running);
            if (running > maxConcurrent)
            {
                Violations.Enqueue("Too many runs.");
            }
            InterlockedMax(ref _peak, running);
            if (running == maxConcurrent)
            {
                _full.TrySetResult();
            }
            if (isInLane && Interlocked.Increment(ref _inLane) > laneLimit)
            {
                Violations.Enqueue("Too many runs in the lane.");
            }
            var state = IndexRunState.Completed;
            var id = Guid.NewGuid();
            try
            {
                if (_holdsRuns)
                {
                    await _full.Task.WaitAsync(cancellationToken);
                }
                for (var step = 0; step < 3; step++)
                {
                    await Task.Yield();
                    cancellationToken.ThrowIfCancellationRequested();
                    progress.Report(new IndexProgress(id, Guid.Empty, step, 3, RunCounts.Empty));
                }
                if (number % 7 == 0)
                {
                    state = IndexRunState.Failed;
                }
            }
            catch (OperationCanceledException)
            {
                state = IndexRunState.Cancelled;
            }
            if (isInLane)
            {
                Interlocked.Decrement(ref _inLane);
            }
            Interlocked.Decrement(ref _running);
            _active.AddOrUpdate(run.Collection, 0, (_, count) => count - 1);
            return new IndexRunResult(
                new IndexRun { Id = id, CollectionId = run.Collection.CollectionId, State = state, StartedAt = DateTimeOffset.UtcNow }, [], null, null);
        }

        private static void InterlockedMax(ref int target, int value)
        {
            int seen;
            while (value > (seen = Volatile.Read(ref target)) && Interlocked.CompareExchange(ref target, value, seen) != seen)
            {
            }
        }
    }
}
