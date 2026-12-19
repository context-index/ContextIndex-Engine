// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0
using ContextIndex.Engine.Events;
using ContextIndex.Engine.Indexing;
using ContextIndex.Engine.Runs;
using ContextIndex.Engine.Scheduling.Watching;
using ContextIndex.Engine.Sources;
using ContextIndex.Engine.Testing;

namespace ContextIndex.Engine.Scheduling.Tests;

/// <summary>
/// A scheduler on a virtual clock whose background work runs on the calling thread: after every call everything that can happen has
/// happened, so the tests neither wait nor poll.
/// </summary>
internal sealed class SchedulerHarness
{
    private readonly CancellationTokenSource _stop = new();
    private Task? _running;

    public SchedulerHarness(Func<SchedulerOptions, SchedulerOptions>? configure = null, VirtualTimeProvider? clock = null)
    {
        // A synchronization context would move continuations to another thread.
        SynchronizationContext.SetSynchronizationContext(null);
        Clock = clock ?? new VirtualTimeProvider();
        var options = new SchedulerOptions
        {
            TimeProvider = Clock,
            Events = Events,
            Watcher = Watcher,
            Consent = RunConsent.Approve,
            Launch = work => _ = work(),
        };
        Scheduler = new RunScheduler(Executor, configure?.Invoke(options) ?? options);
    }

    public VirtualTimeProvider Clock { get; }

    public RecordingEventSink Events { get; } = new();

    public FakeExecutor Executor { get; } = new();

    public FakeWatcher Watcher { get; } = new();

    public RunScheduler Scheduler { get; }

    public static CollectionRef Ref(string id) => new(id);

    /// <summary>A collection that runs only on request.</summary>
    public static CollectionSchedule Plain(string id) => new(Ref(id));

    public static CollectionSchedule Watched(string id, params string[] folders) =>
        new(Ref(id)) { WatchedFolders = [.. (folders.Length == 0 ? [id] : folders).Select(name => new WatchFolder(FolderPath(name)))] };

    public static string FolderPath(string name) => Path.Combine(Path.GetTempPath(), name);

    public SchedulerHarness Start(params CollectionSchedule[] schedules)
    {
        foreach (var schedule in schedules)
        {
            Scheduler.SetSchedule(schedule);
        }
        _running = Scheduler.RunAsync(_stop.Token);
        return this;
    }

    public async Task StopAsync()
    {
        await _stop.CancelAsync();
        await _running!.WaitAsync(TimeSpan.FromSeconds(30));
    }

    public void Request(string id, RunRequestOptions? options = null) => Scheduler.RequestRun(Ref(id), options);

    public void Seconds(double seconds) => Clock.Advance(TimeSpan.FromSeconds(seconds));

    public CollectionStatus Status(string id) => Scheduler.GetStatus().Collections.Single(status => status.Collection == Ref(id));

    /// <summary>The events of every collection in short form, for example "queued 1 Change", "ended 1 Failed".</summary>
    public string[] Story() => Story(_ => true);

    public string[] StoryOf(string id) => Story(collection => collection == Ref(id));

    private string[] Story(Func<CollectionRef, bool> isWanted) =>
    [
        .. Events.Events.Select(engineEvent => engineEvent switch
        {
            RunQueued e when isWanted(e.Collection) => $"queued {e.Ticket} {e.Trigger}",
            RunStarted e when isWanted(e.Collection) => $"started {e.Ticket} #{e.Attempt}",
            RunProgressed e when isWanted(e.Collection) => $"progress {e.Ticket} {e.Progress.Processed}",
            RunEnded e when isWanted(e.Collection) => $"ended {e.Ticket} {e.Outcome}",
            _ => null,
        }).OfType<string>(),
    ];
}

/// <summary>Records the runs; the test ends them. A cancelled run ends Cancelled, as in the engine.</summary>
internal sealed class FakeExecutor : IRunExecutor
{
    private readonly Lock _gate = new();
    private readonly List<FakeRun> _runs = [];

    public IReadOnlyList<FakeRun> Runs
    {
        get
        {
            lock (_gate)
            {
                return [.. _runs];
            }
        }
    }

    public FakeRun Last => Runs[^1];

    public string[] Order => [.. Runs.Select(run => run.Run.Collection.CollectionId)];

    /// <summary>False: a cancelled run works on until the test ends it.</summary>
    public bool EndsOnCancel { get; set; } = true;

    /// <summary>When set, a run ends at once this way.</summary>
    public Func<FakeRun, IndexRunResult>? Answer { get; set; }

    public ValueTask<IndexRunResult> RunAsync(
        ScheduledRun run, IProgress<IndexProgress> progress, CancellationToken cancellationToken = default)
    {
        var fake = new FakeRun(run, progress, cancellationToken);
        lock (_gate)
        {
            _runs.Add(fake);
        }
        if (Answer is not null)
        {
            return new(Answer(fake));
        }
        if (EndsOnCancel)
        {
            cancellationToken.Register(() => fake.End(IndexRunState.Cancelled));
        }
        return new(fake.Result);
    }
}

internal sealed class FakeRun(ScheduledRun run, IProgress<IndexProgress> progress, CancellationToken token)
{
    private readonly TaskCompletionSource<IndexRunResult> _result = new();

    public Guid Id { get; } = Guid.NewGuid();

    public ScheduledRun Run => run;

    public CancellationToken Token => token;

    public Task<IndexRunResult> Result => _result.Task;

    public void Complete() => End(IndexRunState.Completed);

    public void Fail(string code = EngineMessageCodes.StoreBusy) => End(IndexRunState.Failed, code);

    public void Busy() => End(IndexRunState.Cancelled, EngineMessageCodes.IndexingElsewhere);

    public void Throw(Exception exception) => _result.TrySetException(exception);

    public void SourceUnavailable() => _result.TrySetResult(Make(IndexRunState.Completed) with
    {
        Sources = [new SourceRunReport(Guid.NewGuid(), new SyncResult(0, 0, 0, 0, 0, 0, []))
        {
            Problems = [new SourceProblem(null, new EngineMessage(EngineMessageCodes.SourceUnavailable))],
        }],
    });

    /// <summary>One source failed as a whole and gave the run its code; the folder of another one is gone.</summary>
    public void FailWithSourceUnavailable(string code, bool asFailure)
    {
        var gone = new EngineMessage(EngineMessageCodes.SourceUnavailable);
        var result = Make(IndexRunState.Failed, code) with { FailedSources = [new SourceFailure(Guid.NewGuid(), new IOException())] };
        _result.TrySetResult(asFailure
            ? result with { FailedSources = [.. result.FailedSources, new SourceFailure(Guid.NewGuid(), new SourceReadException(gone))] }
            : result with
            {
                Sources = [new SourceRunReport(Guid.NewGuid(), new SyncResult(0, 0, 0, 0, 0, 0, [])) { Problems = [new SourceProblem(null, gone)] }],
            });
    }

    public void End(IndexRunState state, string? code = null) => _result.TrySetResult(Make(state, code));

    public void Progress(int processed) =>
        progress.Report(new IndexProgress(Id, Guid.Empty, processed, 10, new RunCounts { Reindexed = processed }));

    public IndexRunResult Make(IndexRunState state, string? code = null) => new(
        new IndexRun
        {
            Id = Id,
            CollectionId = run.Collection.CollectionId,
            State = state,
            ReasonCode = code,
            StartedAt = DateTimeOffset.UnixEpoch,
        },
        [],
        null,
        null);
}

internal sealed class FakeWatcher : IChangeWatcher
{
    private readonly List<FakeWatch> _watches = [];

    /// <summary>Folder names that cannot be watched.</summary>
    public HashSet<string> Broken { get; } = [];

    public HashSet<string> Unreliable { get; } = [];

    public int Attempts { get; private set; }

    public IReadOnlyList<FakeWatch> Open => [.. _watches.Where(watch => !watch.IsDisposed)];

    public IChangeWatch Watch(WatchFolder folder, Action<ChangeSignal> onSignal)
    {
        Attempts++;
        var name = Path.GetFileName(folder.Path);
        if (Broken.Contains(name))
        {
            throw new IOException("The folder cannot be watched.");
        }
        var watch = new FakeWatch(name, onSignal, !Unreliable.Contains(name));
        _watches.Add(watch);
        return watch;
    }

    public void Signal(string name, ChangeSignal signal = ChangeSignal.Changed) => Open.Single(watch => watch.Name == name).Signal(signal);
}

internal sealed class FakeWatch(string name, Action<ChangeSignal> onSignal, bool isReliable) : IChangeWatch
{
    public string Name => name;

    public bool IsReliable => isReliable;

    public bool IsDisposed { get; private set; }

    public void Signal(ChangeSignal signal) => onSignal(signal);

    public void Dispose() => IsDisposed = true;
}

/// <summary>Answers when the test says so.</summary>
internal sealed class FakeConsent : IRunConsent
{
    public List<(RunProposal Proposal, TaskCompletionSource<ConsentDecision> Answer, CancellationToken Token)> Questions { get; } = [];

    public ValueTask<ConsentDecision> RequestAsync(RunProposal proposal, CancellationToken cancellationToken = default)
    {
        var answer = new TaskCompletionSource<ConsentDecision>();
        Questions.Add((proposal, answer, cancellationToken));
        return new(answer.Task);
    }
}
