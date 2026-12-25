// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0
using ContextIndex.Engine.Runs;

namespace ContextIndex.Engine.Scheduling;

// What an earlier process left behind, and what this one saves. Everything here runs under the lock, except where noted.
public sealed partial class RunScheduler
{
    /// <summary>The saved states of collections that have no schedule yet.</summary>
    private readonly Dictionary<CollectionRef, ScheduleState> _loaded = [];

    /// <summary>States to save; null: to remove. Only the newest one of a collection counts.</summary>
    private readonly Dictionary<CollectionRef, ScheduleState?> _unsaved = [];
    private bool _isSaving;

    private void Initialize(Slot slot) => StartWork(() => InitializeAsync(slot));

    /// <summary>Runs without the lock.</summary>
    private async Task InitializeAsync(Slot slot)
    {
        IndexRun? latest = null;
        IndexRun? completed = null;
        Exception? failure = null;
        if (_options.Journal is { } journal)
        {
            try
            {
                var id = slot.Collection.CollectionId;
                latest = (await journal.ListAsync(new RunListQuery { CollectionId = id, Limit = 1 }).ConfigureAwait(false)).FirstOrDefault();
                completed = (await journal.ListAsync(
                    new RunListQuery { CollectionId = id, State = IndexRunState.Completed, Limit = 1 }).ConfigureAwait(false)).FirstOrDefault();
            }
            catch (Exception exception)
            {
                failure = exception;
            }
        }
        Update(() =>
        {
            if (slot.IsRemoved || _phase != Phase.Running)
            {
                return;
            }
            if (failure is not null)
            {
                Publish(new SchedulerPortFailed(slot.Collection, nameof(IRunJournal), CodeOf(failure)));
            }
            _loaded.Remove(slot.Collection, out var state);
            slot.Saved = state;
            slot.LastCompletedAt = state?.LastCompletedAt ?? completed?.FinishedAt;
            if (completed is not null)
            {
                slot.Estimate = EstimateOf(completed);
            }
            slot.LastStartedAt = state?.LastStartedAt ?? completed?.StartedAt;
            slot.Stamp = slot.SeenStamp = state?.ChangeStamp;
            if (slot.LastCompletedAt is { } finished)
            {
                var last = slot.Schedule.RescanFromRunStart && slot.LastStartedAt is { } started && started < finished ? started : finished;
                // A date in the future means that the clock was set back: count from now.
                var age = _time.GetUtcNow() - last;
                slot.RescanBase = Now - (age > TimeSpan.Zero ? age : TimeSpan.Zero);
            }
            if (latest?.State == IndexRunState.Interrupted)
            {
                Want(slot, RunTrigger.Resume);
            }
            if (state is not null)
            {
                Restore(slot, state);
            }
            if (slot.Schedule.RunAtStart)
            {
                Want(slot, RunTrigger.Startup);
            }
            slot.IsReady = true;
            WatchFolders(slot);
            if (slot.Attaching == 0)
            {
                // With folders, the probe is asked once they are watched, so no change falls between.
                StartProbe(slot, RunTrigger.Startup);
            }
            Save(slot);
        });
    }

    private void Restore(Slot slot, ScheduleState state)
    {
        slot.IsPaused ??= state.IsPaused;
        slot.Failures = state.ConsecutiveFailures;
        if (state.PendingTrigger is not { } trigger)
        {
            return;
        }
        var isRequested = slot.Pending is { Trigger: RunTrigger.Manual };
        Want(slot, trigger);
        var item = slot.Pending!;
        item.Repair |= state.PendingRepair;
        if (trigger == RunTrigger.Manual)
        {
            item.Trigger = trigger;
            item.IsApproved = true;
        }
        var delay = state.RetryAt - _time.GetUtcNow();
        if (!isRequested && delay > TimeSpan.Zero)
        {
            // With a clock that was set back, not longer than any delay the options allow.
            var longest = _options.FailureRetry.Maximum;
            Delay(item, state.ConsecutiveFailures > 0 && delay > longest ? longest : delay.Value);
        }
    }

    private static RunEstimate EstimateOf(IndexRun run) => new()
    {
        Documents = run.Counts.Unchanged + run.Counts.Reindexed + run.Counts.Rejected,
        Duration = run.Duration,
    };

    private void Save(Slot slot)
    {
        // Before the saved state is read, there is nothing to replace it with.
        if (slot.IsRemoved || !slot.IsReady)
        {
            return;
        }
        var item = slot.Run?.Item ?? slot.Pending;
        var state = new ScheduleState(slot.Collection)
        {
            LastCompletedAt = slot.LastCompletedAt,
            LastStartedAt = slot.LastStartedAt,
            ChangeStamp = slot.Stamp,
            PendingTrigger = item?.Trigger ?? (slot.FirstChange is null ? null : RunTrigger.Change),
            PendingRepair = item is { Repair: true } || slot.Next is { Repair: true },
            RetryAt = item?.RetryAt,
            ConsecutiveFailures = slot.Failures,
            IsPaused = slot.IsPaused ?? false,
        };
        if (state == slot.Saved)
        {
            return;
        }
        slot.Saved = state;
        _unsaved[slot.Collection] = state;
        StartSaving();
    }

    private void StartSaving()
    {
        if (_isSaving || _unsaved.Count == 0 || _phase is Phase.Created or Phase.Starting)
        {
            return;
        }
        _isSaving = true;
        StartWork(SaveAllAsync);
    }

    /// <summary>Runs without the lock, once at a time.</summary>
    private async Task SaveAllAsync()
    {
        while (true)
        {
            CollectionRef collection;
            ScheduleState? state;
            lock (_gate)
            {
                if (_unsaved.Count == 0)
                {
                    _isSaving = false;
                    return;
                }
                (collection, state) = _unsaved.First();
                _unsaved.Remove(collection);
            }
            try
            {
                await (state is null ? _options.Store.RemoveAsync(collection) : _options.Store.SaveAsync(state)).ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                Update(() => Publish(new SchedulerPortFailed(collection, nameof(IScheduleStore), CodeOf(exception))));
            }
        }
    }
}
