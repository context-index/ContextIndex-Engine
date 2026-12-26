// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Collections.Concurrent;
using ContextIndex.Engine.Events;

namespace ContextIndex.Engine.Runs;

/// <summary>Options of <see cref="IndexRunner"/>.</summary>
public sealed record IndexRunnerOptions
{
    /// <summary>Receives one <see cref="StageMeasured"/> per measured stage when a run ends, then one <see cref="IndexRunFinished"/>.</summary>
    public IEngineEventSink? Events { get; init; }

    /// <summary>The clock; replaced in tests.</summary>
    public TimeProvider TimeProvider { get; init; } = TimeProvider.System;

    /// <summary>How long each of the two attempts to write the end of a run may take.</summary>
    public TimeSpan JournalWriteTimeout { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Whether the process that owns a run (<see cref="IndexRun.Owner"/>) may still work. Null: the engine checks the process on this
    /// computer and treats owners on other computers as alive.
    /// </summary>
    public Func<string, bool>? IsOwnerAlive { get; init; }
}

/// <summary>
/// How a run ended. <see cref="Exception"/> is what stopped it, for the host's log. <see cref="JournalException"/> is set when the end
/// could not be written; the journal then shows the run as running until <see cref="IndexRunner.RecoverStaleRunsAsync"/>.
/// </summary>
/// <param name="Run">The run as the journal has it at its end.</param>
/// <param name="Exception">What stopped the run, or null.</param>
/// <param name="JournalException">Set when the end could not be written to the journal; otherwise null.</param>
public sealed record IndexRunOutcome(IndexRun Run, Exception? Exception, Exception? JournalException);

/// <summary>
/// Runs index work and records it in the journal. Every run ends <see cref="IndexRunState.Completed"/>,
/// <see cref="IndexRunState.Failed"/> or <see cref="IndexRunState.Cancelled"/>, whatever the work throws; the end is written without the
/// caller's cancellation token and tried twice.
/// </summary>
public sealed class IndexRunner
{
    /// <summary>The runs of this process that still work; a run of this process outside this set was left behind.</summary>
    private static readonly ConcurrentDictionary<Guid, byte> Active = new();

    private readonly IRunJournal _journal;
    private readonly IndexRunnerOptions _options;

    /// <summary>Creates a runner that records its runs in <paramref name="journal"/>.</summary>
    public IndexRunner(IRunJournal journal, IndexRunnerOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(journal);
        options ??= new IndexRunnerOptions();
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(options.JournalWriteTimeout, TimeSpan.Zero, nameof(options));
        _journal = journal;
        _options = options;
    }

    /// <summary>
    /// Runs <paramref name="work"/> as one run. Does not throw what the work or the journal throws: see the outcome. When the start
    /// cannot be written, the work does not run. The run is Cancelled when it stops because of
    /// <paramref name="cancellationToken"/>, and Failed for any other exception, also a timeout inside the work.
    /// </summary>
    public ValueTask<IndexRunOutcome> RunAsync(
        string collectionId,
        Guid? sourceId,
        Func<IndexRunContext, CancellationToken, ValueTask> work,
        CancellationToken cancellationToken = default) =>
        RunCoreAsync(collectionId, sourceId, null, work, null, cancellationToken);

    /// <summary>As <see cref="RunAsync"/>, and shows the run in <paramref name="monitor"/> while it works (<see cref="IndexRunContext.Progress"/>).</summary>
    /// <exception cref="InvalidOperationException">The monitor shows another run that has not ended. Nothing was started.</exception>
    public ValueTask<IndexRunOutcome> RunMonitoredAsync(
        string collectionId,
        Guid? sourceId,
        IndexRunMonitor monitor,
        Func<IndexRunContext, CancellationToken, ValueTask> work,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(monitor);
        return RunCoreAsync(collectionId, sourceId, monitor, work, null, cancellationToken);
    }

    /// <summary>With <paramref name="embedding"/>, the monitor shows the run until that is disposed.</summary>
    internal async ValueTask<IndexRunOutcome> RunCoreAsync(
        string collectionId,
        Guid? sourceId,
        IndexRunMonitor? monitor,
        Func<IndexRunContext, CancellationToken, ValueTask> work,
        EmbeddingAfterRun? embedding,
        CancellationToken cancellationToken)
    {
        CollectionId.ThrowIfInvalid(collectionId);
        ArgumentNullException.ThrowIfNull(work);
        var time = _options.TimeProvider;
        var run = new IndexRun
        {
            Id = Guid.NewGuid(),
            CollectionId = collectionId,
            SourceId = sourceId,
            Owner = RunOwner.Current,
            StartedAt = time.GetUtcNow(),
        };
        var started = time.GetTimestamp();
        var progress = monitor?.Start(run.Id, collectionId);
        embedding?.Begin(progress);
        var context = new IndexRunContext(run.Id, time, progress);
        var state = IndexRunState.Failed;
        Exception? failure = null;
        Exception? journalFailure = null;
        Active[run.Id] = 0;
        try
        {
            await _journal.StartAsync(run, cancellationToken);
            await work(context, cancellationToken);
            state = IndexRunState.Completed;
        }
        catch (OperationCanceledException exception) when (cancellationToken.IsCancellationRequested)
        {
            state = IndexRunState.Cancelled;
            failure = exception;
        }
        catch (WriteLeaseBusyException exception)
        {
            state = IndexRunState.Cancelled;
            failure = exception;
        }
        catch (Exception exception)
        {
            failure = exception;
        }
        finally
        {
            run = run with
            {
                State = state,
                FinishedAt = time.GetUtcNow(),
                Duration = time.GetElapsedTime(started),
                ReasonCode = state == IndexRunState.Failed || failure is WriteLeaseBusyException ? ReasonOf(failure) : null,
                Counts = context.Counts,
                Stages = context.Summarize(),
            };
            journalFailure = await WriteEndAsync(run);
            Active.TryRemove(run.Id, out _);
            // For somebody who watches, a run that found another one writing is not a cancelled one.
            var ended = failure is WriteLeaseBusyException ? RunProgressState.Skipped : ProgressOf(state);
            if (embedding is null)
            {
                progress?.End(ended);
            }
            else
            {
                embedding.State = ended;
            }
        }
        foreach (var stage in run.Stages)
        {
            _options.Events?.Publish(new StageMeasured(stage.Stage, stage.Duration, stage.Count, stage.Unit) { RunId = run.Id });
        }
        _options.Events?.Publish(new IndexRunFinished(run.Id, run.State, run.Duration ?? TimeSpan.Zero)
        {
            Counts = run.Counts,
            ReasonCode = run.ReasonCode,
        });
        return new IndexRunOutcome(run, failure, journalFailure);
    }

    /// <summary>
    /// Marks the runs left <see cref="IndexRunState.Running"/> by a process that ended as <see cref="IndexRunState.Interrupted"/>. Call it
    /// when the engine opens. Runs of other live processes stay untouched. Returns the runs it marked.
    /// </summary>
    public async ValueTask<IReadOnlyList<IndexRun>> RecoverStaleRunsAsync(CancellationToken cancellationToken = default)
    {
        var running = await _journal.ListAsync(
            new RunListQuery { State = IndexRunState.Running, Limit = RunListQuery.MaxLimit }, cancellationToken);
        var recovered = new List<IndexRun>();
        foreach (var run in running)
        {
            if (MayStillWork(run))
            {
                continue;
            }
            var interrupted = run with { State = IndexRunState.Interrupted, FinishedAt = _options.TimeProvider.GetUtcNow() };
            if (await _journal.FinishAsync(interrupted, cancellationToken))
            {
                recovered.Add(interrupted);
            }
        }
        return recovered;
    }

    private static RunProgressState ProgressOf(IndexRunState state) => state switch
    {
        IndexRunState.Completed => RunProgressState.Completed,
        IndexRunState.Cancelled => RunProgressState.Cancelled,
        _ => RunProgressState.Failed,
    };

    private bool MayStillWork(IndexRun run) => run.Owner switch
    {
        null => false,
        var owner when owner == RunOwner.Current => Active.ContainsKey(run.Id),
        var owner => (_options.IsOwnerAlive ?? RunOwner.IsAlive)(owner),
    };

    /// <summary>Returns the last exception when both attempts failed.</summary>
    private async ValueTask<Exception?> WriteEndAsync(IndexRun run)
    {
        Exception? failure = null;
        for (var attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                // On the thread pool, so that the timeout also ends the wait for a journal that blocks.
                await Task.Run(async () => await _journal.FinishAsync(run, CancellationToken.None))
                    .WaitAsync(_options.JournalWriteTimeout);
                return null;
            }
            catch (Exception exception)
            {
                failure = exception;
            }
        }
        return failure;
    }

    private static string? ReasonOf(Exception? exception) => exception switch
    {
        null => null,
        IEngineMessageException engine => engine.EngineMessage.Code,
        _ => exception.GetType().Name,
    };
}
