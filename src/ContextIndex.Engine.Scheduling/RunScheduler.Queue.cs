// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0
using ContextIndex.Engine.Indexing;
using ContextIndex.Engine.Runs;

namespace ContextIndex.Engine.Scheduling;

// What is wanted, what starts next, and what happens after a run. Everything here runs under the lock, except where noted.
public sealed partial class RunScheduler
{
    /// <summary>Adds a reason for a run. It joins the waiting run, or follows the running one.</summary>
    private void Want(Slot slot, RunTrigger trigger, RunRequestOptions? request = null, DateTimeOffset? since = null)
    {
        var wantedAt = since ?? _time.GetUtcNow();
        WorkItem item;
        if (slot.Run is not null)
        {
            item = slot.Next ??= new WorkItem(trigger) { WantedAt = wantedAt };
        }
        else
        {
            item = slot.Pending ?? Enqueue(slot, new WorkItem(trigger) { WantedAt = wantedAt });
        }
        if (request is null)
        {
            return;
        }
        item.Trigger = RunTrigger.Manual;
        item.Repair |= request.Repair;
        item.IgnoreConditions |= request.IgnoreConditions;
        item.Priority = item.Priority is { } priority && priority > request.Priority ? priority : request.Priority;
        Approve(slot, item);
    }

    /// <summary>A request of the host: nothing holds the run back any more.</summary>
    private void Approve(Slot slot, WorkItem item)
    {
        CloseQuestion(item);
        item.IsApproved = true;
        item.RetryAt = null;
        item.Due = Now;
        slot.IsBlocked = false;
    }

    private WorkItem Enqueue(Slot slot, WorkItem item)
    {
        item.Ticket = ++_lastTicket;
        item.Due = Now;
        slot.Pending = item;
        Publish(new RunQueued(slot.Collection, item.Ticket, item.Trigger));
        Save(slot);
        return item;
    }

    /// <summary>Queues what is due, starts what can start and sets the timer for the next time something is due.</summary>
    private void Pump()
    {
        if (_phase != Phase.Running)
        {
            return;
        }
        var now = Now;
        foreach (var slot in _slots.Values)
        {
            if (!slot.IsReady)
            {
                continue;
            }
            if (ChangeDue(slot) <= now)
            {
                slot.FirstChange = null;
                Want(slot, RunTrigger.Change);
            }
            if (RescanDue(slot) <= now)
            {
                if (slot.Schedule.ChangeProbe is null)
                {
                    slot.IsBlocked = false;
                    Want(slot, RunTrigger.Rescan);
                }
                else
                {
                    StartProbe(slot, RunTrigger.Rescan);
                }
            }
            else if (slot is { Run: null, Probe: null } && slot.ProbeDue <= now)
            {
                StartProbe(slot, null);
            }
            foreach (var entry in slot.Watches)
            {
                if (entry.RetryAt <= now)
                {
                    StartWatching(slot, entry, isFirst: false);
                }
            }
        }
        StartRuns(now);
        SetTimer(NextDue(now), now);
    }

    private TimeSpan? ChangeDue(Slot slot)
    {
        if (slot.FirstChange is not { } first)
        {
            return null;
        }
        var quiet = slot.LastChange + _options.ChangeQuietPeriod;
        var latest = first + _options.ChangeMaxDelay;
        return quiet < latest ? quiet : latest;
    }

    /// <summary>When the next rescan is due; null: never, or a run is already wanted.</summary>
    private TimeSpan? RescanDue(Slot slot)
    {
        if (!slot.IsReady || slot.Run is not null || slot.Attaching > 0 || slot.Probe is not null
            || (slot.Pending is not null && !slot.IsBlocked))
        {
            return null;
        }
        var interval = slot.Schedule.RescanInterval;
        if (slot.Watches.Any(entry => !entry.IsReliable) && !(interval <= _options.UnwatchedRescanInterval))
        {
            interval = _options.UnwatchedRescanInterval;
        }
        return interval is null ? null : (slot.RescanBase + interval) ?? TimeSpan.Zero;
    }

    private TimeSpan? NextDue(TimeSpan now)
    {
        TimeSpan? next = null;
        void Consider(TimeSpan? due)
        {
            if (due > now && !(due >= next))
            {
                next = due;
            }
        }
        foreach (var slot in _slots.Values)
        {
            Consider(ChangeDue(slot));
            Consider(RescanDue(slot));
            if (slot is { Run: null, Probe: null })
            {
                Consider(slot.ProbeDue);
            }
            if (slot is { Pending: { } pending, IsPaused: not true, IsBlocked: false })
            {
                Consider(pending.Due);
            }
            foreach (var entry in slot.Watches)
            {
                Consider(entry.RetryAt);
            }
        }
        return next;
    }

    private void SetTimer(TimeSpan? due, TimeSpan now)
    {
        if (due == _timerDue)
        {
            return;
        }
        _timerDue = due;
        _timer!.Change(due is { } value ? TimerDelay.RoundUp(value - now) : Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    private void StartRuns(TimeSpan now)
    {
        var ready = _slots.Values.Where(slot => MayStart(slot, now))
            .OrderByDescending(slot => EffectivePriority(slot, now))
            .ThenBy(slot => slot.LastServed)
            .ThenBy(slot => slot.Pending!.Ticket)
            .ToList();
        foreach (var slot in ready)
        {
            var item = slot.Pending!;
            if (!item.IsApproved)
            {
                // Not more open questions than places, so the user does not see one for every collection at once.
                if (item.Question is null && _questionCount < _options.MaxConcurrentRuns)
                {
                    Ask(slot, item);
                }
            }
            else if (_runningCount < _options.MaxConcurrentRuns && HasPlaceInLane(slot))
            {
                StartRun(slot, item, now);
            }
        }
    }

    private bool MayStart(Slot slot, TimeSpan now) =>
        slot is { IsReady: true, Pending: { } item, Run: null, IsBlocked: false, IsPaused: not true }
        && item.Due <= now
        && (item.IgnoreConditions || _blocking.Length == 0);

    private long EffectivePriority(Slot slot, TimeSpan now)
    {
        var item = slot.Pending!;
        var steps = (now - item.Due).Ticks / _options.AgingInterval.Ticks;
        return Math.Min((long)RunPriority.High, (long)(item.Priority ?? slot.Schedule.Priority) + steps);
    }

    private bool HasPlaceInLane(Slot slot) =>
        slot.Schedule.Lane is not { } lane
        || _slots.Values.Count(other => other.Run is not null && string.Equals(other.Schedule.Lane, lane, StringComparison.Ordinal))
            < _options.Lanes[lane];

    // ---- Change probe ----

    /// <summary>Asks the probe: for a run that is due (<paramref name="due"/>), or between runs (null).</summary>
    private void StartProbe(Slot slot, RunTrigger? due)
    {
        CloseProbe(slot);
        slot.ProbeDue = null;
        if (slot.Schedule.ChangeProbe is not { } probe)
        {
            return;
        }
        var call = new CancellationTokenSource();
        slot.Probe = call;
        var asked = _time.GetUtcNow();
        StartWork(() => ProbeAsync(slot, probe, due, asked, call));
    }

    /// <summary>Runs without the lock.</summary>
    private async Task ProbeAsync(Slot slot, IChangeProbe probe, RunTrigger? due, DateTimeOffset asked, CancellationTokenSource call)
    {
        ChangeStamp? stamp = null;
        Exception? failure = null;
        try
        {
            stamp = await ReadStampAsync(probe, slot.Collection, call.Token).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            failure = exception;
        }
        Update(() =>
        {
            if (slot.Probe != call)
            {
                // Replaced, removed or stopped meanwhile.
                return;
            }
            slot.Probe = null;
            slot.ProbeDue = NextProbe(slot);
            if (failure is not null)
            {
                Publish(new SchedulerPortFailed(slot.Collection, nameof(IChangeProbe), CodeOf(failure)));
            }
            if (due is not { } trigger)
            {
                if (stamp is not null && stamp != slot.SeenStamp)
                {
                    slot.SeenStamp = stamp;
                    MarkChange(slot);
                }
                return;
            }
            slot.SeenStamp = stamp ?? slot.SeenStamp;
            if (stamp is not null && stamp == slot.Stamp)
            {
                // Nothing changed since the last completed run, so there is nothing to propose.
                slot.RescanBase = Now;
                if (slot is { Run: null, Pending: null, FirstChange: null })
                {
                    Publish(new RunSkippedUnchanged(slot.Collection, trigger));
                }
                return;
            }
            if (trigger == RunTrigger.Rescan)
            {
                slot.IsBlocked = false;
            }
            Want(slot, trigger, since: asked);
        });
    }

    private static async Task<ChangeStamp> ReadStampAsync(IChangeProbe probe, CollectionRef collection, CancellationToken token) =>
        await probe.ReadAsync(collection, token).AsTask().WaitAsync(token).ConfigureAwait(false)
        ?? throw new InvalidOperationException("The probe returned no stamp.");

    private TimeSpan? NextProbe(Slot slot) =>
        slot.Schedule.ChangeProbe is null ? null : Now + slot.Schedule.ProbeInterval;

    private void CloseProbe(Slot slot)
    {
        if (slot.Probe is { } call)
        {
            slot.Probe = null;
            CallHost(call.Cancel);
        }
    }

    // ---- Consent ----

    private void Ask(Slot slot, WorkItem item)
    {
        var question = new CancellationTokenSource();
        item.Question = question;
        _questionCount++;
        var isProbed = slot.Schedule.ChangeProbe is not null;
        var proposal = new RunProposal(slot.Collection, item.Ticket, item.Trigger, slot.Estimate)
        {
            WantedAt = item.WantedAt,
            LastCompletedAt = slot.LastCompletedAt,
            CompletedStamp = isProbed ? slot.Stamp : null,
            LatestStamp = isProbed ? slot.SeenStamp : null,
        };
        StartWork(() => AskAsync(slot, item, proposal, question));
    }

    /// <summary>Runs without the lock.</summary>
    private async Task AskAsync(Slot slot, WorkItem item, RunProposal proposal, CancellationTokenSource question)
    {
        ConsentDecision? decision = null;
        Exception? failure = null;
        try
        {
            decision = await _options.Consent.RequestAsync(proposal, question.Token).AsTask().WaitAsync(question.Token).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            failure = exception;
        }
        Update(() =>
        {
            _questionCount--;
            if (item.Question != question)
            {
                // Answered by a request, given up, or the scheduler stops.
                return;
            }
            item.Question = null;
            if (decision is { IsApproved: true })
            {
                item.IsApproved = true;
                return;
            }
            var askAgainAfter = decision?.AskAgainAfter;
            if (decision is null)
            {
                Publish(new SchedulerPortFailed(slot.Collection, nameof(IRunConsent), failure is null ? "NoAnswer" : CodeOf(failure)));
                askAgainAfter = _options.FailureRetry.After(++item.FailedQuestions);
            }
            if (askAgainAfter is { } delay)
            {
                Delay(item, delay);
            }
            else
            {
                slot.Pending = null;
                slot.RescanBase = Now;
            }
            Publish(new RunEnded(slot.Collection, item.Ticket, item.Attempts, RunOutcome.Declined, null) { NextAttemptAt = item.RetryAt });
            Save(slot);
        });
    }

    private void CloseQuestion(WorkItem? item)
    {
        if (item?.Question is { } question)
        {
            item.Question = null;
            CallHost(question.Cancel);
        }
    }

    // ---- Runs ----

    private void StartRun(Slot slot, WorkItem item, TimeSpan now)
    {
        var run = new ActiveRun(item) { StartedAt = now, StartedDate = _time.GetUtcNow() };
        slot.Pending = null;
        slot.Run = run;
        slot.LastServed = ++_served;
        _runningCount++;
        item.Attempts++;
        item.RetryAt = null;
        Publish(new RunStarted(slot.Collection, item.Ticket, item.Trigger, item.Attempts));
        var request = new ScheduledRun(
            slot.Collection, item.Trigger, item.Attempts, new IndexRunOptions { IgnoreChangeTokens = item.Repair });
        var schedule = slot.Schedule;
        if (schedule.ReadStampAfterRun && slot.Probe is not null)
        {
            // Its answer may be older than what the run writes; it would look like a change afterwards.
            CloseProbe(slot);
            slot.ProbeDue = NextProbe(slot);
        }
        StartWork(() => ExecuteAsync(slot, run, request, schedule));
    }

    /// <summary>Runs without the lock.</summary>
    private async Task ExecuteAsync(Slot slot, ActiveRun run, ScheduledRun request, CollectionSchedule schedule)
    {
        var probe = schedule.ChangeProbe;
        if (probe is not null)
        {
            // Read before the run, so what changes while it works counts as a change again.
            await ReadRunStampAsync(slot, run, probe).ConfigureAwait(false);
        }
        IndexRunResult? result = null;
        Exception? failure = null;
        try
        {
            result = await _executor.RunAsync(request, new ProgressReceiver(this, slot, run), run.Cancellation.Token).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            failure = exception;
        }
        var isAccepted = IsAccepted(slot, run, schedule, result, failure);
        if (schedule.ReadStampAfterRun && probe is not null && (isAccepted || OutcomeOf(result, failure).Outcome == RunOutcome.Completed))
        {
            await ReadRunStampAsync(slot, run, probe).ConfigureAwait(false);
        }
        Update(() => EndRun(slot, run, result, failure, isAccepted));
        run.Ended.SetResult();
    }

    /// <summary>Runs without the lock: whether the host counts a failed result as completed.</summary>
    private bool IsAccepted(Slot slot, ActiveRun run, CollectionSchedule schedule, IndexRunResult? result, Exception? failure)
    {
        if (schedule.AcceptPartialResult is not { } accept || result is null || failure is not null
            || run.Cancellation.IsCancellationRequested || OutcomeOf(result, failure).Outcome != RunOutcome.Failed)
        {
            return false;
        }
        try
        {
            return accept(result);
        }
        catch (Exception exception)
        {
            Update(() => Publish(
                new SchedulerPortFailed(slot.Collection, nameof(CollectionSchedule.AcceptPartialResult), CodeOf(exception))));
            return false;
        }
    }

    /// <summary>Runs without the lock. A failure does not stop the run.</summary>
    private async Task ReadRunStampAsync(Slot slot, ActiveRun run, IChangeProbe probe)
    {
        try
        {
            var stamp = await ReadStampAsync(probe, slot.Collection, run.Cancellation.Token).ConfigureAwait(false);
            lock (_gate)
            {
                run.Stamp = slot.SeenStamp = stamp;
            }
        }
        catch (Exception exception)
        {
            if (!run.Cancellation.IsCancellationRequested)
            {
                Update(() => Publish(new SchedulerPortFailed(slot.Collection, nameof(IChangeProbe), CodeOf(exception))));
            }
        }
    }

    private void EndRun(Slot slot, ActiveRun run, IndexRunResult? result, Exception? failure, bool isAccepted)
    {
        var item = run.Item;
        slot.Run = null;
        _runningCount--;
        slot.RescanBase = slot.Schedule.RescanFromRunStart ? run.StartedAt : Now;
        var (outcome, code) = OutcomeOf(result, failure);
        if (isAccepted)
        {
            outcome = RunOutcome.Completed;
        }
        if (outcome != RunOutcome.Completed && run.Stop != StopReason.None)
        {
            (outcome, code) = (run.Stop switch
            {
                StopReason.Paused => RunOutcome.Paused,
                StopReason.Stopped => RunOutcome.Stopped,
                _ => RunOutcome.Cancelled,
            }, null);
        }
        var continues = true;
        item.Due = Now;
        slot.BusyAttempts = outcome == RunOutcome.Busy ? slot.BusyAttempts + 1 : 0;
        switch (outcome)
        {
            case RunOutcome.Completed:
                slot.Failures = 0;
                slot.LastErrorCode = null;
                slot.LastCompletedAt = _time.GetUtcNow();
                slot.LastStartedAt = run.StartedDate;
                slot.Stamp = run.Stamp ?? slot.Stamp;
                slot.Estimate = EstimateOf(result!.Run);
                continues = false;
                if (isAccepted && IsSourceGone(result))
                {
                    // As after a failure: the watch of a folder that went away never reports again.
                    WatchAgainLater(slot, Now, isRenewal: true);
                }
                break;
            case RunOutcome.Busy:
                Delay(item, _options.BusyRetry.After(slot.BusyAttempts));
                break;
            case RunOutcome.Failed:
                slot.Failures++;
                slot.LastErrorCode = code;
                if (_options.PermanentFailures.Contains(code!))
                {
                    slot.IsBlocked = true;
                    continues = false;
                    break;
                }
                Delay(item, _options.FailureRetry.After(slot.Failures));
                // Also when another source of the collection failed first and gave the run its code.
                if (code == EngineMessageCodes.SourceUnavailable || IsSourceGone(result))
                {
                    // The watch of a folder that went away never reports again, also when the folder comes back.
                    WatchAgainLater(slot, item.Due);
                }
                break;
            case RunOutcome.Cancelled:
                continues = false;
                break;
        }
        Publish(new RunEnded(slot.Collection, item.Ticket, item.Attempts, outcome, code)
        {
            RunId = result?.Run.Id,
            NextAttemptAt = continues ? item.RetryAt : null,
        });
        ContinueWith(slot, continues ? item : null);
        Save(slot);
    }

    /// <summary>After a run: the same one again, joined by what was wanted meanwhile, or only that.</summary>
    private void ContinueWith(Slot slot, WorkItem? again)
    {
        var next = slot.Next;
        slot.Next = null;
        if (slot.IsRemoved)
        {
            return;
        }
        if (again is null)
        {
            if (next is not null)
            {
                Enqueue(slot, next);
                if (next.Trigger == RunTrigger.Manual)
                {
                    slot.IsBlocked = false;
                }
            }
            return;
        }
        slot.Pending = again;
        if (next is { Trigger: RunTrigger.Manual })
        {
            Want(slot, RunTrigger.Manual, new RunRequestOptions
            {
                Priority = next.Priority ?? RunPriority.High,
                Repair = next.Repair,
                IgnoreConditions = next.IgnoreConditions,
            });
        }
    }

    private static (RunOutcome Outcome, string? Code) OutcomeOf(IndexRunResult? result, Exception? failure)
    {
        if (failure is not null || result is null)
        {
            return (RunOutcome.Failed, failure is null ? "NoResult" : CodeOf(failure));
        }
        return result.Run switch
        {
            // The engine completes a run whose source is gone and removes nothing; for the schedule it is not done.
            { State: IndexRunState.Completed } => IsSourceGone(result)
                ? (RunOutcome.Failed, EngineMessageCodes.SourceUnavailable)
                : (RunOutcome.Completed, null),
            { State: IndexRunState.Cancelled, ReasonCode: EngineMessageCodes.IndexingElsewhere } => (RunOutcome.Busy, null),
            { State: IndexRunState.Cancelled } => (RunOutcome.Cancelled, null),
            var run => (RunOutcome.Failed, run.ReasonCode ?? run.State.ToString()),
        };
    }

    /// <summary>Whether a source could not be reached: reported as a problem of its scan, or it failed as a whole.</summary>
    private static bool IsSourceGone(IndexRunResult? result) =>
        result is not null
        && (result.Sources.Any(source => source.Problems.Any(problem => problem.Message.Code == EngineMessageCodes.SourceUnavailable))
            || result.FailedSources.Any(source => CodeOf(source.Exception) == EngineMessageCodes.SourceUnavailable));

    private void Delay(WorkItem item, TimeSpan delay)
    {
        item.Due = Now + delay;
        item.RetryAt = DateAfter(delay);
    }

    private void StopRun(ActiveRun run, StopReason reason)
    {
        if (run.Stop >= reason)
        {
            return;
        }
        run.Stop = reason;
        CallHost(run.Cancellation.Cancel);
    }

    /// <summary>Ends everything that is wanted now.</summary>
    private bool GiveUp(Slot slot)
    {
        var found = slot.Next is not null || slot.FirstChange is not null;
        slot.Next = null;
        slot.FirstChange = null;
        if (slot.Run is { } run)
        {
            found |= run.Stop != StopReason.Cancelled;
            StopRun(run, StopReason.Cancelled);
        }
        if (slot.Pending is { } item)
        {
            found = true;
            CloseQuestion(item);
            slot.Pending = null;
            slot.RescanBase = Now;
            Publish(new RunEnded(slot.Collection, item.Ticket, item.Attempts, RunOutcome.Cancelled, null));
        }
        Save(slot);
        return found;
    }

    private sealed class ProgressReceiver(RunScheduler scheduler, Slot slot, ActiveRun run) : IProgress<IndexProgress>
    {
        public void Report(IndexProgress value)
        {
            lock (scheduler._gate)
            {
                if (slot.Run != run)
                {
                    return;
                }
                run.Progress = value;
                scheduler.Publish(new RunProgressed(slot.Collection, run.Item.Ticket, value));
            }
            scheduler.Drain();
        }
    }
}
