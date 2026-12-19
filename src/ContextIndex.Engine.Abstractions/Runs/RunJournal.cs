// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Events;

namespace ContextIndex.Engine.Runs;

/// <summary>State of an index run (design 3.8, E7). Every state except <see cref="Running"/> is terminal and never changes again.</summary>
public enum IndexRunState
{
    Running,
    Completed,
    Failed,
    Cancelled,

    /// <summary>The process ended while the run was working; set by the recovery of a later process.</summary>
    Interrupted,
}

/// <summary>What a run did with the documents of its source.</summary>
public sealed record RunCounts
{
    public static RunCounts Empty { get; } = new();

    public long Skipped { get; init; }

    public long Unchanged { get; init; }

    public long Reindexed { get; init; }

    public long Removed { get; init; }

    /// <summary>Documents that could not be indexed; a run with rejected documents still completes.</summary>
    public long Rejected { get; init; }
}

/// <summary>The busy time and count of one stage of a run (<see cref="StageMeasured"/>).</summary>
public sealed record RunStage(EngineStage Stage, TimeSpan Duration, long Count, MeasuredUnit Unit);

/// <summary>One index run as the journal keeps it. Contains no document key, path, text or exception message.</summary>
public sealed record IndexRun
{
    public required Guid Id { get; init; }

    public required string CollectionId { get; init; }

    /// <summary>The source the run indexes; null: every source of the collection.</summary>
    public Guid? SourceId { get; init; }

    public IndexRunState State { get; init; } = IndexRunState.Running;

    /// <summary>Opaque id of the process that runs it; recovery uses it to tell a dead process from a working one.</summary>
    public string? Owner { get; init; }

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

    public RunCounts Counts { get; init; } = RunCounts.Empty;

    public IReadOnlyList<RunStage> Stages { get; init; } = [];
}

/// <summary>Filter of <see cref="IRunJournal.ListAsync"/>.</summary>
public sealed record RunListQuery
{
    public const int MaxLimit = 10_000;

    public string? CollectionId { get; init; }

    public IndexRunState? State { get; init; }

    public int Limit { get; init; } = 100;
}

/// <summary>
/// Host port that keeps the index runs (design 3.8). Implementations are safe for concurrent use, also by several processes when the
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

    ValueTask<IndexRun?> GetAsync(Guid runId, CancellationToken cancellationToken = default);

    /// <summary>The newest runs first (by start time, then by the id's text).</summary>
    ValueTask<IReadOnlyList<IndexRun>> ListAsync(RunListQuery query, CancellationToken cancellationToken = default);
}
