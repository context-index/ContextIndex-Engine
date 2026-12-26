// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0
using ContextIndex.Engine.Scheduling.Watching;

namespace ContextIndex.Engine.Scheduling;

// The watched folders. Everything here runs under the lock, except where noted.
public sealed partial class RunScheduler
{
    /// <summary>Watches the folders of the schedule instead of the earlier ones, then reads them once.</summary>
    private void WatchFolders(Slot slot)
    {
        StopWatching(slot);
        slot.Watches = [.. slot.Schedule.WatchedFolders.Select(folder => new WatchEntry(folder))];
        slot.Attaching = slot.Watches.Count;
        foreach (var entry in slot.Watches)
        {
            StartWatching(slot, entry, isFirst: true);
        }
    }

    private void StartWatching(Slot slot, WatchEntry entry, bool isFirst)
    {
        var attempt = new WatchAttempt();
        entry.RetryAt = null;
        entry.Current = attempt;
        StartWork(() =>
        {
            SetWatch(slot, entry, attempt, isFirst);
            return Task.CompletedTask;
        });
    }

    /// <summary>Runs without the lock: setting up a watch may take long on a slow drive.</summary>
    private void SetWatch(Slot slot, WatchEntry entry, WatchAttempt attempt, bool isFirst)
    {
        IChangeWatch? watch = null;
        try
        {
            watch = _options.Watcher.Watch(entry.Folder, signal => OnSignal(slot, entry, attempt, signal));
        }
        catch (Exception)
        {
            // The folder is rescanned meanwhile, and the status lists it.
        }
        Update(() =>
        {
            if (entry.Current != attempt)
            {
                // Replaced, removed or stopped meanwhile.
                Close(watch);
                return;
            }
            if (watch is not null && !attempt.HasStopped)
            {
                entry.Watch = watch;
                // Nobody saw what happened since the last watch ended.
                if (!isFirst && !(entry.IsRenewed && entry.Failures == 0))
                {
                    MarkChange(slot);
                }
                entry.Failures = 0;
                entry.IsRenewed = false;
            }
            else
            {
                Close(watch);
                WatchAgain(entry);
            }
            if (isFirst && --slot.Attaching == 0)
            {
                // With a probe, the folders are read only when it says that something changed.
                if (slot.Schedule.ChangeProbe is null)
                {
                    Want(slot, RunTrigger.Startup);
                }
                else
                {
                    StartProbe(slot, RunTrigger.Startup);
                }
            }
            ReportWatching(slot);
        });
    }

    /// <summary>Called by the watcher on any thread, thousands of times when many files change.</summary>
    private void OnSignal(Slot slot, WatchEntry entry, WatchAttempt attempt, ChangeSignal signal)
    {
        if (signal != ChangeSignal.Stopped)
        {
            lock (_gate)
            {
                if (entry.Current == attempt && _phase == Phase.Running)
                {
                    NoteChange(slot);
                }
            }
            return;
        }
        Update(() =>
        {
            attempt.HasStopped = true;
            if (entry.Current == attempt && entry.Watch is { } watch)
            {
                entry.Watch = null;
                Close(watch);
                WatchAgain(entry);
                ReportWatching(slot);
            }
        });
    }

    /// <summary>A change of the content: marks it and wakes the scheduler when its quiet period ends. Cheap, for many calls.</summary>
    private void NoteChange(Slot slot)
    {
        MarkChange(slot);
        if (_phase == Phase.Running && slot.IsReady && !(_timerDue <= ChangeDue(slot)))
        {
            SetTimer(ChangeDue(slot), Now);
        }
    }

    private void MarkChange(Slot slot)
    {
        slot.LastChange = Now;
        slot.FirstChange ??= slot.LastChange;
    }

    private void WatchAgain(WatchEntry entry)
    {
        entry.Current = null;
        entry.RetryAt = Now + _options.WatchRetry.After(++entry.Failures);
    }

    private void WatchAgainLater(Slot slot, TimeSpan at, bool isRenewal = false)
    {
        foreach (var entry in slot.Watches.Where(entry => entry.Watch is not null))
        {
            Close(entry.Watch);
            entry.Watch = null;
            entry.Current = null;
            entry.RetryAt = at;
            entry.IsRenewed = isRenewal;
        }
        // A renewal is reported when the new watches are set up.
        if (!isRenewal)
        {
            ReportWatching(slot);
        }
    }

    private void StopWatching(Slot slot)
    {
        foreach (var entry in slot.Watches)
        {
            entry.Current = null;
            Close(entry.Watch);
        }
        slot.Watches = [];
        slot.Attaching = 0;
    }

    private void Close(IChangeWatch? watch)
    {
        if (watch is not null)
        {
            CallHost(watch.Dispose);
        }
    }

    private void ReportWatching(Slot slot)
    {
        var unwatched = slot.Attaching > 0 ? slot.ReportedUnwatched : slot.Watches.Count(entry => !entry.IsReliable);
        if (unwatched != slot.ReportedUnwatched)
        {
            slot.ReportedUnwatched = unwatched;
            Publish(new WatchingChanged(slot.Collection, unwatched));
        }
    }
}
