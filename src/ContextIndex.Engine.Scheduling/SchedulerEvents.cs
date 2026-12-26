// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0
using ContextIndex.Engine.Events;
using ContextIndex.Engine.Indexing;

namespace ContextIndex.Engine.Scheduling;

/// <summary>
/// Base type of the events of a <see cref="RunScheduler"/>. The events of one run come in this order: <see cref="RunQueued"/>, then for
/// every attempt <see cref="RunStarted"/>, any number of <see cref="RunProgressed"/> and <see cref="RunEnded"/>. A run that is given up
/// or declined while it waits has a <see cref="RunEnded"/> without a <see cref="RunStarted"/>. They carry no document key, path or text.
/// </summary>
public abstract record SchedulerEvent : EngineEvent;

/// <summary>A run waits for its start. Further reasons for a run of the collection join it without another event.</summary>
/// <param name="Collection">The collection.</param>
/// <param name="Ticket">The number of the run in this scheduler; it stays the same over all attempts.</param>
/// <param name="Trigger">Why it is wanted.</param>
public sealed record RunQueued(CollectionRef Collection, long Ticket, RunTrigger Trigger) : SchedulerEvent;

/// <summary>
/// A rescan or a start found the stamp of <see cref="CollectionSchedule.ChangeProbe"/> unchanged since the last completed run, so no run
/// is wanted. Not published by the polls of <see cref="CollectionSchedule.ProbeInterval"/>, nor while a run of the collection waits or
/// works.
/// </summary>
/// <param name="Collection">The collection.</param>
/// <param name="Trigger">What was due: <see cref="RunTrigger.Rescan"/> or <see cref="RunTrigger.Startup"/>.</param>
public sealed record RunSkippedUnchanged(CollectionRef Collection, RunTrigger Trigger) : SchedulerEvent;

/// <summary>An attempt starts.</summary>
/// <param name="Collection">The collection.</param>
/// <param name="Ticket">See <see cref="RunQueued"/>.</param>
/// <param name="Trigger">Why it is wanted.</param>
/// <param name="Attempt">The number of the attempt, from 1.</param>
public sealed record RunStarted(CollectionRef Collection, long Ticket, RunTrigger Trigger, int Attempt) : SchedulerEvent;

/// <summary>A run committed documents.</summary>
/// <param name="Collection">The collection.</param>
/// <param name="Ticket">See <see cref="RunQueued"/>.</param>
/// <param name="Progress">How far it is.</param>
public sealed record RunProgressed(CollectionRef Collection, long Ticket, IndexProgress Progress) : SchedulerEvent;

/// <summary>An attempt ended, or a waiting run was declined or given up.</summary>
/// <param name="Collection">The collection.</param>
/// <param name="Ticket">See <see cref="RunQueued"/>.</param>
/// <param name="Attempt">The number of attempts so far; 0 when none started.</param>
/// <param name="Outcome">How it ended.</param>
/// <param name="ReasonCode">
/// The error code of a failed attempt, as in <see cref="Runs.IndexRun.ReasonCode"/>; also of a completed one that was accepted
/// (<see cref="CollectionSchedule.AcceptPartialResult"/>).
/// </param>
public sealed record RunEnded(CollectionRef Collection, long Ticket, int Attempt, RunOutcome Outcome, string? ReasonCode) : SchedulerEvent
{
    /// <summary>The run in the journal; null when none was recorded.</summary>
    public Guid? RunId { get; init; }

    /// <summary>When the run may start again; null when it is over or waits for something other than time.</summary>
    public DateTimeOffset? NextAttemptAt { get; init; }
}

/// <summary>The conditions that hold runs back changed.</summary>
/// <param name="Blocking">Names of the conditions that do not allow runs now; empty: runs may start.</param>
public sealed record RunConditionsChanged(IReadOnlyList<string> Blocking) : SchedulerEvent;

/// <summary>The number of folders of a collection that are not watched reliably changed (<see cref="CollectionStatus.UnwatchedFolders"/>).</summary>
/// <param name="Collection">The collection.</param>
/// <param name="UnwatchedFolders">How many are not watched reliably now.</param>
public sealed record WatchingChanged(CollectionRef Collection, int UnwatchedFolders) : SchedulerEvent;

/// <summary>
/// A host port threw (schedule store, run journal or consent). The scheduler goes on: what could not be saved may be lost at a restart,
/// and a run without an answer is declined and proposed again later.
/// </summary>
/// <param name="Collection">The collection; null when the port was asked about all of them.</param>
/// <param name="Port">Name of the port interface.</param>
/// <param name="ErrorCode">The stable code of the exception, or its type name.</param>
public sealed record SchedulerPortFailed(CollectionRef? Collection, string Port, string ErrorCode) : SchedulerEvent;
