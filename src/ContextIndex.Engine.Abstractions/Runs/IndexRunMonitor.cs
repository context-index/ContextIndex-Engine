// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Embeddings;
using ContextIndex.Engine.Events;

namespace ContextIndex.Engine.Runs;

/// <summary>What a run, or a stage of it, is doing now.</summary>
public enum RunProgressState
{
    /// <summary>It has not started.</summary>
    Waiting,

    /// <summary>It works.</summary>
    Working,

    /// <summary>The resource budget makes it wait. Batches that had started are still finished.</summary>
    Paused,

    /// <summary>It ended.</summary>
    Completed,

    /// <summary>It ended with an error.</summary>
    Failed,

    /// <summary>It was cancelled.</summary>
    Cancelled,

    /// <summary>
    /// The run did nothing, because another run was writing to the collection. The journal has it as <see cref="IndexRunState.Cancelled"/> with
    /// <see cref="EngineMessageCodes.IndexingElsewhere"/>. A stage is never skipped on its own.
    /// </summary>
    Skipped,
}

/// <summary>
/// How far a run is at one moment (<see cref="IndexRunMonitor.GetSnapshot"/>). It never changes, and all its values are of the same moment.
/// It has the ids the application chose for the collection and the devices, and no document key, path or text.
/// </summary>
public sealed record IndexRunSnapshot
{
    /// <summary>The snapshot of a monitor that has not seen a run.</summary>
    public static IndexRunSnapshot None { get; } = new();

    /// <summary>The run in the journal (<see cref="IndexRun.Id"/>); null before the first run.</summary>
    public Guid? RunId { get; init; }

    /// <summary>The collection; null before the first run.</summary>
    public string? CollectionId { get; init; }

    /// <summary>What the run is doing.</summary>
    public RunProgressState State { get; init; }

    /// <summary>
    /// The stage that started work last. Documents are read, cut and written in turn, so it changes often between these stages; null before the first one.
    /// </summary>
    public EngineStage? Stage { get; init; }

    /// <summary>The source the run works on, or worked on last; null when it has not started one.</summary>
    public Guid? SourceId { get; init; }

    /// <summary>The number of <see cref="SourceId"/> in the run, from 1; 0 when it has not started one.</summary>
    public int SourceNumber { get; init; }

    /// <summary>How many sources the run has; 0 when it has not started one.</summary>
    public int SourceCount { get; init; }

    /// <summary>What was committed so far, over all sources.</summary>
    public RunCounts Counts { get; init; } = RunCounts.Empty;

    /// <summary>The stages of this run, in the order of <see cref="EngineStage"/>, also those that have not started.</summary>
    public IReadOnlyList<StageProgress> Stages { get; init; } = [];

    /// <summary>
    /// The devices that computed vectors in this run, in the order in which they joined. Empty before the embedding, and when the provider does not
    /// say which device it used (<see cref="EmbeddingResult.DeviceId"/>).
    /// </summary>
    public IReadOnlyList<DeviceProgress> Devices { get; init; } = [];

    /// <summary>The progress of one stage; null when it is not part of this run.</summary>
    public StageProgress? Find(EngineStage stage) => Stages.FirstOrDefault(progress => progress.Stage == stage);
}

/// <summary>How far a stage is.</summary>
/// <param name="Stage">The stage.</param>
/// <param name="State">What it is doing.</param>
/// <param name="Done">
/// The units that are done (<see cref="Unit"/>): for <see cref="EngineStage.Parse"/> every document the run is finished with, also a skipped or refused
/// one; for <see cref="EngineStage.Embed"/> every passage that has a stored vector or failed.
/// </param>
/// <param name="Total">The units there are, never less than <paramref name="Done"/>; null when nobody can know it before the end.</param>
/// <param name="IsTotalFinal">False while <paramref name="Total"/> is null or can still grow, because a source has not been listed yet.</param>
/// <param name="Workers">Pieces of work that run at this moment, for example batches on all devices together.</param>
public sealed record StageProgress(EngineStage Stage, RunProgressState State, long Done, long? Total, bool IsTotalFinal, int Workers)
{
    /// <summary>
    /// <see cref="Unit"/>s per second since the stage began, without the time the run was paused, as of the last unit that was done. It is an
    /// average: documents that had not changed are done much faster than others. Null before there is anything to measure.
    /// </summary>
    public double? UnitsPerSecond { get; init; }

    /// <summary>
    /// An estimate of the time until the stage is done, from <see cref="UnitsPerSecond"/>. Null unless the stage works and
    /// <see cref="IsTotalFinal"/>.
    /// </summary>
    public TimeSpan? TimeLeft { get; init; }

    /// <summary>What <see cref="Done"/> and <see cref="Total"/> count.</summary>
    public MeasuredUnit Unit => UnitOf(Stage);

    /// <summary>What is counted in a stage.</summary>
    public static MeasuredUnit UnitOf(EngineStage stage) => stage switch
    {
        EngineStage.Parse or EngineStage.Write or EngineStage.Facts => MeasuredUnit.Documents,
        EngineStage.Search => MeasuredUnit.Results,
        _ => MeasuredUnit.Chunks,
    };
}

/// <summary>What a device has done in a run so far.</summary>
/// <param name="DeviceId">The device: an id of the application.</param>
/// <param name="State">What became of the device.</param>
/// <param name="Done">Passages that got their vector from it.</param>
/// <param name="Workers">Batches it computes at this moment; 0 when the provider spreads the work itself.</param>
public sealed record DeviceProgress(string DeviceId, EmbeddingDeviceState State, long Done, int Workers);

/// <summary>
/// Shows how far a run is while it works. The application creates one, gives it to a run and asks for a snapshot whenever it wants to, for example
/// from a timer of its window. Thread-safe; it calls nobody, so a slow window cannot slow a run down.
/// <para>One run at a time: for runs side by side use one monitor each. After a run it shows how the run ended, until the next one starts.</para>
/// </summary>
public sealed class IndexRunMonitor
{
    private readonly Lock _gate = new();
    private IndexRunReporter? _current;

    /// <summary>The clock of the rates; replaced in tests.</summary>
    public TimeProvider TimeProvider { get; init; } = TimeProvider.System;

    /// <summary>
    /// The state now. Returns the same object as long as nothing has changed, and takes the time of a few copies: it never waits for the work of the run.
    /// </summary>
    public IndexRunSnapshot GetSnapshot() => Volatile.Read(ref _current)?.GetSnapshot() ?? IndexRunSnapshot.None;

    /// <summary>Starts to show a run. The engine calls it for its runs; an application calls it for an index loop of its own.</summary>
    /// <param name="runId">The id of the run.</param>
    /// <param name="collectionId">The collection.</param>
    /// <returns>Receives the progress of this run, until <see cref="IndexRunReporter.End"/>.</returns>
    /// <exception cref="InvalidOperationException">The run before it has not ended.</exception>
    public IndexRunReporter Start(Guid runId, string collectionId)
    {
        CollectionId.ThrowIfInvalid(collectionId);
        lock (_gate)
        {
            if (_current is { IsEnded: false })
            {
                throw new InvalidOperationException("The monitor shows another run that has not ended. Use one monitor for each run.");
            }
            var reporter = new IndexRunReporter(runId, collectionId, TimeProvider);
            Volatile.Write(ref _current, reporter);
            return reporter;
        }
    }
}
