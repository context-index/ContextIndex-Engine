// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0
using ContextIndex.Engine.Events;
using ContextIndex.Engine.Runs;
using ContextIndex.Engine.Scheduling.Watching;

namespace ContextIndex.Engine.Scheduling;

/// <summary>
/// Decides when the collections of an index are synchronised: on request, after changes in watched folders, periodically, and again
/// after failures and crashes. Set the schedules, then call <see cref="RunAsync"/>. A collection has at most one running and one waiting
/// run; further reasons join the waiting one. Nothing starts without the host: it asks for a run or approves it
/// (<see cref="SchedulerOptions.Consent"/>). Thread-safe.
/// </summary>
public sealed partial class RunScheduler
{
    private enum Phase
    {
        Created,
        Starting,
        Running,
        Stopping,
        Stopped,
    }

    private readonly IRunExecutor _executor;
    private readonly SchedulerOptions _options;
    private readonly TimeProvider _time;
    private readonly long _origin;
    private int _conditionReads;

    // Guards the fields below and every slot. No host code runs under it: calls out go through the outbox.
    private readonly Lock _gate = new();
    private readonly Dictionary<CollectionRef, Slot> _slots = [];
    private readonly Queue<Action> _outbox = new();
    private bool _isDraining;
    private Phase _phase;
    private ITimer? _timer;
    private TimeSpan? _timerDue;
    private string[] _blocking = [];
    private long _lastTicket;
    private long _served;
    private int _runningCount;
    private int _questionCount;
    private int _background;
    private TaskCompletionSource? _idle;

    /// <summary>Creates a scheduler.</summary>
    /// <param name="executor">Does the runs, normally an <see cref="EngineRunExecutor"/>.</param>
    /// <param name="options">Options and host ports; null: the defaults, which start only requested runs.</param>
    public RunScheduler(IRunExecutor executor, SchedulerOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(executor);
        options ??= new SchedulerOptions();
        options.Validate();
        _executor = executor;
        _options = options;
        _time = options.TimeProvider;
        _origin = _time.GetTimestamp();
    }

    /// <summary>
    /// Time since the scheduler was created. Every delay is measured with it, so a changed date or time of day has no effect.
    /// </summary>
    private TimeSpan Now => _time.GetElapsedTime(_origin);

    /// <summary>
    /// Works until <paramref name="cancellationToken"/> is cancelled, then stops the runs, waits for them, saves what is still wanted and
    /// returns without an exception. Call it once. Throws when the <see cref="IScheduleStore"/> cannot be read.
    /// </summary>
    public async Task RunAsync(CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (_phase != Phase.Created)
            {
                throw new InvalidOperationException("A scheduler runs once.");
            }
            _phase = Phase.Starting;
            _timer = _time.CreateTimer(_ => OnTimer(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }
        foreach (var condition in _options.Conditions)
        {
            condition.Changed += OnConditionChanged;
        }
        var stop = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var registration = cancellationToken.Register(stop.SetResult);
        try
        {
            var states = await _options.Store.LoadAsync(cancellationToken).ConfigureAwait(false);
            await RecoverRunsAsync(cancellationToken).ConfigureAwait(false);
            ReadConditions();
            Update(() => Begin(states));
            await stop.Task.ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Stopped while it started.
        }
        finally
        {
            foreach (var condition in _options.Conditions)
            {
                condition.Changed -= OnConditionChanged;
            }
            await StopAsync().ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Sets or replaces the schedule of a collection. The engine must know the collection (<see cref="IndexEngine.SetCollection"/>) before
    /// a run starts. New folders are watched and read at once; a run that waits or works stays.
    /// </summary>
    public void SetSchedule(CollectionSchedule schedule)
    {
        Validate(schedule);
        Update(() =>
        {
            ThrowIfStopped();
            if (!_slots.TryGetValue(schedule.Collection, out var slot))
            {
                slot = new Slot(schedule);
                _slots.Add(schedule.Collection, slot);
                if (_phase == Phase.Running)
                {
                    Initialize(slot);
                }
                return;
            }
            var before = slot.Schedule;
            slot.Schedule = schedule;
            slot.IsBlocked = false;
            var isProbeNew = !ReferenceEquals(before.ChangeProbe, schedule.ChangeProbe);
            var wasAsking = slot.Probe is not null;
            if (isProbeNew)
            {
                CloseProbe(slot);
                slot.ProbeDue = null;
            }
            else if (before.ProbeInterval != schedule.ProbeInterval && slot.Probe is null)
            {
                slot.ProbeDue = NextProbe(slot);
            }
            if (slot.IsReady && !SameFolders(before.WatchedFolders, schedule.WatchedFolders))
            {
                WatchFolders(slot);
            }
            if (isProbeNew && slot.IsReady && slot.Attaching == 0)
            {
                if (schedule.ChangeProbe is not null)
                {
                    StartProbe(slot, RunTrigger.Startup);
                }
                else if (wasAsking && schedule.WatchedFolders.Count > 0)
                {
                    // The open question stood for the read of the folders.
                    Want(slot, RunTrigger.Startup);
                }
            }
        });
    }

    /// <summary>
    /// Forgets a collection: ends its run, waits for that end, and deletes its saved state. Call it before the documents of the collection
    /// are deleted. False when it has no schedule.
    /// </summary>
    public async Task<bool> RemoveScheduleAsync(CollectionRef collection, CancellationToken cancellationToken = default)
    {
        Slot? slot = null;
        Update(() =>
        {
            _loaded.Remove(collection);
            if (!_slots.Remove(collection, out slot))
            {
                return;
            }
            GiveUp(slot);
            StopWatching(slot);
            CloseProbe(slot);
            slot.IsRemoved = true;
            _unsaved[collection] = null;
            StartSaving();
        });
        if (slot is null)
        {
            return false;
        }
        if (slot.Run is { } run)
        {
            await run.Ended.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        return true;
    }

    /// <summary>
    /// Asks for a run as soon as there is a place. It needs no approval, ends a pause, a block or a delay of the collection, and joins a run
    /// that waits. While a run works, another one follows it.
    /// </summary>
    public void RequestRun(CollectionRef collection, RunRequestOptions? options = null) => Update(() =>
    {
        ThrowIfStopped();
        var slot = SlotOf(collection);
        slot.IsPaused = false;
        Want(slot, RunTrigger.Manual, options ?? new RunRequestOptions());
        Save(slot);
    });

    /// <summary>
    /// Says that the content of a collection changed, for a source the scheduler cannot watch. It counts like a change in a watched
    /// folder: the run waits for <see cref="SchedulerOptions.ChangeQuietPeriod"/> (at most <see cref="SchedulerOptions.ChangeMaxDelay"/>)
    /// and needs the approval of <see cref="SchedulerOptions.Consent"/>. Calls in quick succession lead to one run. Before the scheduler
    /// starts, the change is kept.
    /// </summary>
    public void NotifyChanged(CollectionRef collection)
    {
        lock (_gate)
        {
            ThrowIfStopped();
            NoteChange(SlotOf(collection));
        }
    }

    /// <summary>Gives up the waiting and the running run. Documents that are already committed stay. False when there was none.</summary>
    public bool Cancel(CollectionRef collection)
    {
        var found = false;
        Update(() => found = GiveUp(SlotOf(collection)));
        return found;
    }

    /// <summary>
    /// Holds back the runs of a collection until <see cref="Resume"/> or <see cref="RequestRun"/>. A running run stops and continues later.
    /// Changes are still noticed. The pause is saved.
    /// </summary>
    public void Pause(CollectionRef collection) => Update(() =>
    {
        ThrowIfStopped();
        var slot = SlotOf(collection);
        slot.IsPaused = true;
        if (slot.Run is { } run)
        {
            StopRun(run, StopReason.Paused);
        }
        Save(slot);
    });

    /// <summary>Ends <see cref="Pause"/>.</summary>
    public void Resume(CollectionRef collection) => Update(() =>
    {
        ThrowIfStopped();
        var slot = SlotOf(collection);
        slot.IsPaused = false;
        Save(slot);
    });

    /// <summary>The state of every collection now.</summary>
    public SchedulerStatus GetStatus()
    {
        lock (_gate)
        {
            var now = Now;
            return new SchedulerStatus(
                [
                    .. _slots.Values.OrderBy(slot => slot.Collection.StoreId, StringComparer.Ordinal)
                        .ThenBy(slot => slot.Collection.CollectionId, StringComparer.Ordinal)
                        .Select(slot => StatusOf(slot, now)),
                ],
                _runningCount,
                _blocking);
        }
    }

    private static void Validate(CollectionSchedule schedule, IReadOnlyDictionary<string, int> lanes)
    {
        ArgumentNullException.ThrowIfNull(schedule);
        CollectionId.ThrowIfInvalid(schedule.Collection.CollectionId);
        ArgumentNullException.ThrowIfNull(schedule.WatchedFolders, nameof(schedule));
        if (schedule.RescanInterval is { } interval)
        {
            ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(interval, TimeSpan.Zero, nameof(schedule));
        }
        if (schedule.ProbeInterval is { } probeInterval)
        {
            ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(probeInterval, TimeSpan.Zero, nameof(schedule));
        }
        if (schedule.WatchedFolders.Any(folder => !folder.FileNames.All(ChangeFilter.IsFileName)))
        {
            throw new ArgumentException("A watched file is a name in the folder, without a path.", nameof(schedule));
        }
        if (schedule.WatchedFolders.Any(folder => !Path.IsPathFullyQualified(folder.Path)))
        {
            throw new ArgumentException("A watched folder must be a full path.", nameof(schedule));
        }
        if (schedule.Lane is { } lane && !lanes.ContainsKey(lane))
        {
            throw new ArgumentException("The lane is not one of the options.", nameof(schedule));
        }
    }

    private void Validate(CollectionSchedule schedule) => Validate(schedule, _options.Lanes);

    private void ThrowIfStopped()
    {
        if (_phase >= Phase.Stopping)
        {
            throw new InvalidOperationException("The scheduler has stopped.");
        }
    }

    private Slot SlotOf(CollectionRef collection) =>
        _slots.GetValueOrDefault(collection) ?? throw new ArgumentException("The collection has no schedule.", nameof(collection));

    private async Task RecoverRunsAsync(CancellationToken cancellationToken)
    {
        if (_options.Journal is not { } journal)
        {
            return;
        }
        try
        {
            var runner = new IndexRunner(journal, new IndexRunnerOptions { TimeProvider = _time, IsOwnerAlive = _options.IsOwnerAlive });
            await runner.RecoverStaleRunsAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            Update(() => Publish(new SchedulerPortFailed(null, nameof(IRunJournal), CodeOf(exception))));
        }
    }

    private void Begin(IReadOnlyList<ScheduleState> states)
    {
        foreach (var state in states)
        {
            // A collection that was removed before the start stays removed.
            if (!_unsaved.ContainsKey(state.Collection) || _unsaved[state.Collection] is not null)
            {
                _loaded[state.Collection] = state;
            }
        }
        _phase = Phase.Running;
        foreach (var slot in _slots.Values)
        {
            Initialize(slot);
        }
        StartSaving();
    }

    private async Task StopAsync()
    {
        Task idle = Task.CompletedTask;
        Update(() =>
        {
            _phase = Phase.Stopping;
            _timer?.Dispose();
            foreach (var slot in _slots.Values)
            {
                StopWatching(slot);
                CloseProbe(slot);
                CloseQuestion(slot.Pending);
                if (slot.Run is { } run)
                {
                    StopRun(run, StopReason.Stopped);
                }
                Save(slot);
            }
            if (_background > 0)
            {
                _idle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                idle = _idle.Task;
            }
        });
        await idle.ConfigureAwait(false);

        // The last events may still be on their way on another thread.
        var published = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Update(() =>
        {
            _phase = Phase.Stopped;
            _outbox.Enqueue(published.SetResult);
        });
        await published.Task.ConfigureAwait(false);
    }

    // ---- Lock, outbox, background work ----

    /// <summary>Changes the state under the lock, starts what can start, then publishes events and calls the host without the lock.</summary>
    private void Update(Action change)
    {
        try
        {
            lock (_gate)
            {
                change();
                Pump();
            }
        }
        finally
        {
            Drain();
        }
    }

    /// <summary>One thread at a time empties the outbox, so events and starts keep their order.</summary>
    private void Drain()
    {
        var isMine = false;
        while (true)
        {
            Action? next;
            lock (_gate)
            {
                if (_isDraining && !isMine)
                {
                    return;
                }
                isMine = _isDraining = _outbox.TryDequeue(out next);
            }
            if (next is null)
            {
                return;
            }
            next();
        }
    }

    private void Publish(SchedulerEvent schedulerEvent)
    {
        if (_options.Events is { } sink)
        {
            CallHost(() => sink.Publish(schedulerEvent));
        }
    }

    /// <summary>Calls host code after the lock is released. What it throws must not stop the scheduler.</summary>
    private void CallHost(Action call) => _outbox.Enqueue(() =>
    {
        try
        {
            call();
        }
        catch (Exception)
        {
            // Sinks must not throw; cancellation callbacks and Dispose of a host may.
        }
    });

    /// <summary>Starts work that stopping waits for. The work handles its own exceptions.</summary>
    private void StartWork(Func<Task> work)
    {
        _background++;
        _outbox.Enqueue(() => _options.Launch(async () =>
        {
            try
            {
                await work().ConfigureAwait(false);
            }
            finally
            {
                lock (_gate)
                {
                    if (--_background == 0)
                    {
                        _idle?.TrySetResult();
                    }
                }
            }
        }));
    }

    private void OnTimer() => Update(() => _timerDue = null);

    private static string CodeOf(Exception exception) =>
        exception is IEngineMessageException engine ? engine.ErrorCode : exception.GetType().Name;

    // ---- Conditions ----

    private void OnConditionChanged(object? sender, EventArgs e) => ReadConditions();

    /// <summary>
    /// Asks every condition. One thread asks at a time and asks again when another change came meanwhile, so the last answer counts; the
    /// conditions are called without any lock.
    /// </summary>
    private void ReadConditions()
    {
        if (Interlocked.Increment(ref _conditionReads) != 1)
        {
            return;
        }
        int seen;
        do
        {
            seen = Volatile.Read(ref _conditionReads);
            string[] blocking = [.. _options.Conditions.Where(condition => !Allows(condition)).Select(condition => condition.Name)];
            Update(() => SetBlocking(blocking));
        }
        while (Interlocked.Add(ref _conditionReads, -seen) != 0);
    }

    private static bool Allows(IRunCondition condition)
    {
        try
        {
            return condition.AllowsRuns;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private void SetBlocking(string[] blocking)
    {
        if (blocking.SequenceEqual(_blocking, StringComparer.Ordinal))
        {
            return;
        }
        _blocking = blocking;
        Publish(new RunConditionsChanged(blocking));
        if (blocking.Length == 0 || !_options.StopRunsOnCondition)
        {
            return;
        }
        foreach (var slot in _slots.Values)
        {
            if (slot.Run is { Item.IgnoreConditions: false } run)
            {
                StopRun(run, StopReason.Paused);
            }
        }
    }

    // ---- Status ----

    private CollectionStatus StatusOf(Slot slot, TimeSpan now)
    {
        var item = slot.Run?.Item ?? slot.Pending;
        return new CollectionStatus(slot.Collection, ActivityOf(slot, now))
        {
            Ticket = item?.Ticket,
            Trigger = item?.Trigger,
            Progress = slot.Run?.Progress,
            NextRunAt = slot.Run is not null ? null : slot.Pending is { } pending ? pending.RetryAt : ToDate(RescanDue(slot), now),
            ConsecutiveFailures = slot.Failures,
            LastErrorCode = slot.LastErrorCode,
            LastCompletedAt = slot.LastCompletedAt,
            UnwatchedFolders = [.. slot.Watches.Where(entry => !entry.IsReliable).Select(entry => entry.Folder.Path)],
        };
    }

    private CollectionActivity ActivityOf(Slot slot, TimeSpan now) => slot switch
    {
        { IsPaused: true } => CollectionActivity.Paused,
        { Run: not null } => CollectionActivity.Running,
        { IsBlocked: true } => CollectionActivity.Blocked,
        { Pending: null } => CollectionActivity.Idle,
        { Pending: var item } when item.Due > now => CollectionActivity.WaitingForRetry,
        { Pending.Question: not null } => CollectionActivity.AwaitingConsent,
        { Pending.IgnoreConditions: false } when _blocking.Length > 0 => CollectionActivity.WaitingForConditions,
        _ => CollectionActivity.Queued,
    };

    private DateTimeOffset? ToDate(TimeSpan? due, TimeSpan now) => due is { } value ? DateAfter(value - now) : null;

    private DateTimeOffset DateAfter(TimeSpan delay)
    {
        var now = _time.GetUtcNow();
        return delay < DateTimeOffset.MaxValue - now ? now + delay : DateTimeOffset.MaxValue;
    }

    private static bool SameFolders(IReadOnlyList<WatchFolder> left, IReadOnlyList<WatchFolder> right) =>
        left.Count == right.Count && left.Zip(right).All(pair =>
            string.Equals(pair.First.Path, pair.Second.Path, StringComparison.Ordinal)
            && pair.First.FileNames.SequenceEqual(pair.Second.FileNames, StringComparer.Ordinal)
            && pair.First.Extensions.SequenceEqual(pair.Second.Extensions, StringComparer.Ordinal)
            && pair.First.IgnoredFolderNames.SequenceEqual(pair.Second.IgnoredFolderNames, StringComparer.Ordinal));
}
