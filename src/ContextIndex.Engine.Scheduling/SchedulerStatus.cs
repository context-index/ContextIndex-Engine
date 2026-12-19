// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0
using ContextIndex.Engine.Indexing;

namespace ContextIndex.Engine.Scheduling;

/// <summary>What a collection does now.</summary>
public enum CollectionActivity
{
    /// <summary>Nothing is waiting.</summary>
    Idle,

    /// <summary>A run waits for a free place, or for the start of the scheduler.</summary>
    Queued,

    /// <summary>A run waits for the end of a delay after a failure, a busy collection or a refusal.</summary>
    WaitingForRetry,

    /// <summary>A run waits for the answer of <see cref="IRunConsent"/>.</summary>
    AwaitingConsent,

    /// <summary>A run waits until the conditions allow it.</summary>
    WaitingForConditions,

    /// <summary>A run is working.</summary>
    Running,

    /// <summary>The host paused the collection.</summary>
    Paused,

    /// <summary>The last run failed in a way that another attempt does not repair (<see cref="SchedulerOptions.PermanentFailures"/>).</summary>
    Blocked,
}

/// <summary>The state of one collection.</summary>
/// <param name="Collection">The collection.</param>
/// <param name="Activity">What it does now.</param>
public sealed record CollectionStatus(CollectionRef Collection, CollectionActivity Activity)
{
    /// <summary>The running or waiting run (<see cref="RunQueued"/>).</summary>
    public long? Ticket { get; init; }

    /// <summary>Why that run is wanted.</summary>
    public RunTrigger? Trigger { get; init; }

    /// <summary>The last progress of the running run.</summary>
    public IndexProgress? Progress { get; init; }

    /// <summary>When the next retry or rescan is due; null when no time is set.</summary>
    public DateTimeOffset? NextRunAt { get; init; }

    /// <summary>Failed attempts since the last success.</summary>
    public int ConsecutiveFailures { get; init; }

    /// <summary>Error code of the last attempt, when it failed.</summary>
    public string? LastErrorCode { get; init; }

    /// <summary>When a run last completed, also in an earlier process if the host keeps the schedule state or the journal.</summary>
    public DateTimeOffset? LastCompletedAt { get; init; }

    /// <summary>Folders whose changes may be missed; they are rescanned instead. Contains paths: not for logs that leave the computer.</summary>
    public IReadOnlyList<string> UnwatchedFolders { get; init; } = [];
}

/// <summary>The state of a <see cref="RunScheduler"/> at one moment.</summary>
/// <param name="Collections">The collections with a schedule, ordered by store id and collection id.</param>
/// <param name="Running">Number of running runs.</param>
/// <param name="BlockingConditions">Names of the conditions that do not allow runs now.</param>
public sealed record SchedulerStatus(
    IReadOnlyList<CollectionStatus> Collections, int Running, IReadOnlyList<string> BlockingConditions);
