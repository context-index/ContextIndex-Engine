// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0
using ContextIndex.Engine.Indexing;

namespace ContextIndex.Engine.Scheduling;

/// <summary>One attempt the scheduler starts.</summary>
/// <param name="Collection">The collection.</param>
/// <param name="Trigger">Why it runs.</param>
/// <param name="Attempt">The number of the attempt, from 1.</param>
/// <param name="Options">Options for the engine.</param>
public sealed record ScheduledRun(CollectionRef Collection, RunTrigger Trigger, int Attempt, IndexRunOptions Options);

/// <summary>Does the runs. <see cref="EngineRunExecutor"/> calls the engine; a host may wrap it, for example to load a model first.</summary>
public interface IRunExecutor
{
    /// <summary>
    /// Does one run and returns how it ended. Called on a thread-pool thread, never twice at the same time for one scheduled collection.
    /// A cancelled run must end: removing a collection and stopping the scheduler wait for it. An exception counts as a failed run.
    /// </summary>
    ValueTask<IndexRunResult> RunAsync(ScheduledRun run, IProgress<IndexProgress> progress, CancellationToken cancellationToken = default);
}

/// <summary>Runs <see cref="IndexEngine.SyncAsync"/>. The engine takes the write lease of the collection for every run.</summary>
public sealed class EngineRunExecutor : IRunExecutor
{
    private readonly IndexEngine _engine;

    /// <summary>Creates an executor for an open engine. The host disposes the engine after the scheduler has stopped.</summary>
    public EngineRunExecutor(IndexEngine engine)
    {
        ArgumentNullException.ThrowIfNull(engine);
        _engine = engine;
    }

    /// <inheritdoc/>
    public ValueTask<IndexRunResult> RunAsync(
        ScheduledRun run, IProgress<IndexProgress> progress, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(run);
        return _engine.SyncAsync(run.Collection.CollectionId, run.Collection.StoreId, run.Options, progress, cancellationToken);
    }
}
