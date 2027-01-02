// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Events;

namespace ContextIndex.Engine.Runs;

/// <summary>State of an index run. Every state except <see cref="Running"/> is terminal and never changes again.</summary>
public enum IndexRunState
{
    /// <summary>The run is working.</summary>
    Running,

    /// <summary>The run finished; single documents may have been rejected.</summary>
    Completed,

    /// <summary>The run ended with an error.</summary>
    Failed,

    /// <summary>The run was cancelled, or another run was writing to the collection.</summary>
    Cancelled,

    /// <summary>The process ended while the run was working; set by the recovery of a later process.</summary>
    Interrupted,
}

/// <summary>What a run did with the documents of its source.</summary>
public sealed record RunCounts
{
    /// <summary>All counts zero.</summary>
    public static RunCounts Empty { get; } = new();

    /// <summary>Documents left out on purpose, for example because of the size limit.</summary>
    public long Skipped { get; init; }

    /// <summary>Documents that had not changed.</summary>
    public long Unchanged { get; init; }

    /// <summary>Documents that were written to the index: <see cref="Added"/> plus <see cref="Changed"/>.</summary>
    public long Reindexed { get; init; }

    /// <summary>Of <see cref="Reindexed"/>: documents the source did not have before.</summary>
    public long Added { get; init; }

    /// <summary>Of <see cref="Reindexed"/>: documents that replaced an earlier version.</summary>
    public long Changed { get; init; }

    /// <summary>Documents removed because they are gone from the source.</summary>
    public long Removed { get; init; }

    /// <summary>Documents that could not be indexed; a run with rejected documents still completes.</summary>
    public long Rejected { get; init; }

    /// <summary>Passages written for the documents of <see cref="Reindexed"/>; a renewal that only writes facts and the token writes none.</summary>
    public long PassagesWritten { get; init; }
}

/// <summary>The busy time and count of one stage of a run (<see cref="StageMeasured"/>).</summary>
/// <param name="Stage">The stage.</param>
/// <param name="Duration">The busy time of the stage.</param>
/// <param name="Count">How many units the stage handled.</param>
/// <param name="Unit">What <paramref name="Count"/> counts.</param>
public sealed record RunStage(EngineStage Stage, TimeSpan Duration, long Count, MeasuredUnit Unit);

/// <summary>One index run as the journal keeps it. Contains no document key, path, text or exception message.</summary>
public sealed record IndexRun
{
    /// <summary>Id of the run.</summary>
    public required Guid Id { get; init; }

    /// <summary>The collection the run indexes.</summary>
    public required string CollectionId { get; init; }

    /// <summary>The source the run indexes; null: every source of the collection.</summary>
    public Guid? SourceId { get; init; }

    /// <summary>State of the run.</summary>
    public IndexRunState State { get; init; } = IndexRunState.Running;

    /// <summary>Opaque id of the process that runs it; recovery uses it to tell a dead process from a working one.</summary>
    public string? Owner { get; init; }

    /// <summary>When the run started.</summary>
    public required DateTimeOffset StartedAt { get; init; }

    /// <summary>When the run ended; for <see cref="IndexRunState.Interrupted"/> when that was noticed.</summary>
    public DateTimeOffset? FinishedAt { get; init; }

    /// <summary>Measured wall time; null while running and for <see cref="IndexRunState.Interrupted"/>.</summary>
    public TimeSpan? Duration { get; init; }

    /// <summary>
    /// Why the run failed: the <see cref="EngineMessage.Code"/> of the exception, or its type name. A run that was cancelled because
    /// another one writes to the collection has <see cref="EngineMessageCodes.IndexingElsewhere"/>. Null otherwise.
    /// </summary>
    public string? ReasonCode { get; init; }

    /// <summary>What the run did with the documents.</summary>
    public RunCounts Counts { get; init; } = RunCounts.Empty;

    /// <summary>Time and count of each measured stage.</summary>
    public IReadOnlyList<RunStage> Stages { get; init; } = [];
}

/// <summary>Filter of <see cref="IRunJournal.ListAsync"/>.</summary>
public sealed record RunListQuery
{
    /// <summary>Largest allowed <see cref="Limit"/>.</summary>
    public const int MaxLimit = 10_000;

    /// <summary>Only runs of this collection; null: every collection.</summary>
    public string? CollectionId { get; init; }

    /// <summary>Only runs in this state; null: every state.</summary>
    public IndexRunState? State { get; init; }

    /// <summary>Largest number of runs to return.</summary>
    public int Limit { get; init; } = 100;
}

/// <summary>
/// Host port that keeps the index runs. Implementations are safe for concurrent use, also by several processes when the
/// storage is shared, and pass the run-journal contract tests of the Testing package.
/// </summary>
public interface IRunJournal
{
    /// <summary>
    /// Records a run in state <see cref="IndexRunState.Running"/>. Throws <see cref="ArgumentException"/> for another state and
    /// <see cref="InvalidOperationException"/> when the id exists.
    /// </summary>
    ValueTask StartAsync(IndexRun run, CancellationToken cancellationToken = default);

    /// <summary>
    /// Records the end of a run. Atomic, and the first terminal state wins: returns false and changes nothing when the run already
    /// ended. A run the journal does not know (its start could not be written) is added. Throws <see cref="ArgumentException"/> for
    /// state <see cref="IndexRunState.Running"/>.
    /// </summary>
    ValueTask<bool> FinishAsync(IndexRun run, CancellationToken cancellationToken = default);

    /// <summary>The run with this id, or null.</summary>
    ValueTask<IndexRun?> GetAsync(Guid runId, CancellationToken cancellationToken = default);

    /// <summary>The newest runs first (by start time, then by the id's text).</summary>
    ValueTask<IReadOnlyList<IndexRun>> ListAsync(RunListQuery query, CancellationToken cancellationToken = default);
}
