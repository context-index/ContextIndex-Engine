// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Embeddings;
using ContextIndex.Engine.Runs;
using ContextIndex.Engine.Sources;

namespace ContextIndex.Engine.Indexing;

/// <summary>Options of <see cref="IndexPipeline"/>.</summary>
public sealed record IndexPipelineOptions
{
    /// <summary>Documents per store write.</summary>
    public int BatchSize { get; init; } = 64;

    /// <summary>
    /// A document of at most this many bytes is read into memory. A larger one is streamed: it is read once for its content hash and
    /// once more while it is written.
    /// </summary>
    public int MaxBufferedBytes { get; init; } = 1024 * 1024;

    /// <summary>Keeps a second run away from a collection. Default: inside this process.</summary>
    public IWriteLease WriteLease { get; init; } = InProcessWriteLease.Instance;

    /// <summary>Events, clock and journal timeout of the runs.</summary>
    public IndexRunnerOptions Runner { get; init; } = new();
}

/// <summary>Options of one run.</summary>
public sealed record IndexRunOptions
{
    /// <summary>Repair run: read and hash every document, also when its change token is unchanged.</summary>
    public bool IgnoreChangeTokens { get; init; }
}

/// <summary>How far a run is. Reported after every commit.</summary>
/// <param name="RunId">The run (<see cref="IndexRun.Id"/>).</param>
/// <param name="SourceId">The source it works on.</param>
/// <param name="Processed">Documents of this source that are done.</param>
/// <param name="Total">Documents the source offers.</param>
/// <param name="Counts">What the run did so far, over all its sources.</param>
public sealed record IndexProgress(Guid RunId, Guid SourceId, int Processed, int Total, RunCounts Counts);

/// <summary>What a run did with one source. It contains document keys: not for logs that leave the computer.</summary>
public sealed record SourceRunReport(Guid SourceId, SyncResult Documents)
{
    /// <summary>
    /// False when a part of the source could not be listed (<see cref="Problems"/>). Nothing was removed then, because a missing
    /// document may still exist.
    /// </summary>
    public bool IsComplete => Problems.Count == 0;

    /// <summary>See <see cref="SourceScan.Problems"/>.</summary>
    public IReadOnlyList<SourceProblem> Problems { get; init; } = [];

    /// <summary>See <see cref="SourceScan.Notices"/>.</summary>
    public IReadOnlyList<SourceProblem> Notices { get; init; } = [];

    /// <summary>See <see cref="SourceScan.Skipped"/>.</summary>
    public IReadOnlyList<SkippedSourceEntry> Skipped { get; init; } = [];

    /// <summary>See <see cref="SourceScan.IsCloudBacked"/>.</summary>
    public bool IsCloudBacked { get; init; }
}

/// <summary>
/// How a run ended: <see cref="IndexRun.State"/> is Completed, Failed or Cancelled. <see cref="Sources"/> has a report for every source
/// that was finished. <see cref="Exception"/> and <see cref="JournalException"/> as in <see cref="IndexRunOutcome"/>.
/// </summary>
public sealed record IndexRunResult(
    IndexRun Run, IReadOnlyList<SourceRunReport> Sources, Exception? Exception, Exception? JournalException)
{
    /// <summary>
    /// What the embedding after the run did (<see cref="EngineBuilder.UseEmbeddings"/>). Null without it, when the run did not complete,
    /// or when the embedding stopped early (<see cref="Warnings"/>).
    /// </summary>
    public CollectionEmbeddingResult? Embeddings { get; init; }

    /// <summary>
    /// Problems that do not change how the run ended, for example <see cref="EngineMessageCodes.EmbeddingIncomplete"/>. They contain no
    /// document text and no exception text.
    /// </summary>
    public IReadOnlyList<EngineMessage> Warnings { get; init; } = [];
}
