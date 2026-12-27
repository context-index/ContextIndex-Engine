// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0
using ContextIndex.Engine.Indexing;
using ContextIndex.Engine.Scheduling.Watching;

namespace ContextIndex.Engine.Scheduling;

/// <summary>Everything the scheduler knows about one collection. Guarded by the lock of the scheduler.</summary>
internal sealed class Slot(CollectionSchedule schedule)
{
    public CollectionRef Collection { get; } = schedule.Collection;

    public CollectionSchedule Schedule { get; set; } = schedule;

    /// <summary>The journal and the saved state were read.</summary>
    public bool IsReady { get; set; }

    public bool IsRemoved { get; set; }

    /// <summary>Null: the host did not say, the saved state decides.</summary>
    public bool? IsPaused { get; set; }

    public bool IsBlocked { get; set; }

    /// <summary>The waiting run.</summary>
    public WorkItem? Pending { get; set; }

    /// <summary>The running run.</summary>
    public ActiveRun? Run { get; set; }

    /// <summary>Wanted while <see cref="Run"/> works; it gets a ticket when that run ends.</summary>
    public WorkItem? Next { get; set; }

    /// <summary>Order in which the collections were served last; 0: never.</summary>
    public long LastServed { get; set; }

    public int Failures { get; set; }

    public int BusyAttempts { get; set; }

    public string? LastErrorCode { get; set; }

    public DateTimeOffset? LastCompletedAt { get; set; }

    public DateTimeOffset? LastStartedAt { get; set; }

    /// <summary>The stamp of the last completed run.</summary>
    public ChangeStamp? Stamp { get; set; }

    /// <summary>The stamp the probe returned last; a poll compares with it, so one change is noted once.</summary>
    public ChangeStamp? SeenStamp { get; set; }

    /// <summary>The open call of the probe between runs.</summary>
    public CancellationTokenSource? Probe { get; set; }

    /// <summary>When the probe is polled next.</summary>
    public TimeSpan? ProbeDue { get; set; }

    /// <summary>The rescan interval counts from here; null: no run is known, a rescan is due.</summary>
    public TimeSpan? RescanBase { get; set; }

    public RunEstimate Estimate { get; set; } = new();

    /// <summary>The first and the last change since a run was queued for changes.</summary>
    public TimeSpan? FirstChange { get; set; }

    public TimeSpan LastChange { get; set; }

    public List<WatchEntry> Watches { get; set; } = [];

    /// <summary>Folders whose first attempt to watch is not over. The run that reads them waits for it, so no change is missed.</summary>
    public int Attaching { get; set; }

    public int ReportedUnwatched { get; set; }

    /// <summary>The state as it was saved last.</summary>
    public ScheduleState? Saved { get; set; }
}

/// <summary>A wanted run.</summary>
internal sealed class WorkItem(RunTrigger trigger)
{
    /// <summary>0 while it waits behind a running run.</summary>
    public long Ticket { get; set; }

    public RunTrigger Trigger { get; set; } = trigger;

    public bool Repair { get; set; }

    public bool IgnoreConditions { get; set; }

    /// <summary>Null: the priority of the schedule.</summary>
    public RunPriority? Priority { get; set; }

    public int Attempts { get; set; }

    /// <summary><see cref="RunProposal.DueSince"/>.</summary>
    public DateTimeOffset? DueSince { get; set; }

    /// <summary><see cref="RunProposal.LastDueAt"/>.</summary>
    public DateTimeOffset? LastDueAt { get; set; }

    /// <summary><see cref="RunProposal.DueStamp"/>.</summary>
    public ChangeStamp? DueStamp { get; set; }

    /// <summary>When it may start, and since when it waits.</summary>
    public TimeSpan Due { get; set; }

    /// <summary><see cref="Due"/> as a date while a delay runs.</summary>
    public DateTimeOffset? RetryAt { get; set; }

    public bool IsApproved { get; set; } = trigger == RunTrigger.Manual;

    /// <summary>The open question to the host.</summary>
    public CancellationTokenSource? Question { get; set; }

    public int FailedQuestions { get; set; }
}

/// <summary>Why a running run was told to stop. A higher value replaces a lower one.</summary>
internal enum StopReason
{
    None,
    Paused,
    Stopped,
    Cancelled,
}

internal sealed class ActiveRun(WorkItem item)
{
    public WorkItem Item => item;

    public CancellationTokenSource Cancellation { get; } = new();

    public TaskCompletionSource Ended { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public StopReason Stop { get; set; }

    public TimeSpan StartedAt { get; init; }

    public DateTimeOffset StartedDate { get; init; }

    /// <summary>Read by the probe before the run, or after it (<see cref="CollectionSchedule.ReadStampAfterRun"/>).</summary>
    public ChangeStamp? Stamp { get; set; }

    public IndexProgress? Progress { get; set; }
}

internal sealed class WatchEntry(WatchFolder folder)
{
    public WatchFolder Folder => folder;

    public IChangeWatch? Watch { get; set; }

    /// <summary>The attempt whose signals count.</summary>
    public WatchAttempt? Current { get; set; }

    public int Failures { get; set; }

    public TimeSpan? RetryAt { get; set; }

    /// <summary>The watch is set up anew without a reason to think that anything was missed: success at once is no change.</summary>
    public bool IsRenewed { get; set; }

    public bool IsReliable => Watch is { IsReliable: true };
}

internal sealed class WatchAttempt
{
    public bool HasStopped { get; set; }
}
