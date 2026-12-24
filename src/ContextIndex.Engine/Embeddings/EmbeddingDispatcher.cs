// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Runtime.CompilerServices;
using ContextIndex.Engine.Events;
using ContextIndex.Engine.Resources;
using ContextIndex.Engine.Runs;

namespace ContextIndex.Engine.Embeddings;

/// <summary>A passage to embed.</summary>
/// <param name="Id">Any number of the caller; it comes back with the result.</param>
/// <param name="Text">The text, as the model gets it (<see cref="EmbeddingText.Compose"/>).</param>
public sealed record EmbeddingWork(long Id, string Text);

/// <summary>The result of an <see cref="EmbeddingWork"/>.</summary>
/// <param name="Id">The number of the work item.</param>
/// <param name="Result">The vector, or why there is none. <see cref="EmbeddingResult.DeviceId"/> names the device.</param>
public sealed record EmbeddedWork(long Id, EmbeddingResult Result);

/// <summary>Options of an <see cref="EmbeddingDispatcher"/>.</summary>
public sealed record EmbeddingDispatcherOptions
{
    /// <summary>
    /// Batches that are read ahead or finished but not yet taken by the caller; at least 1. Together with the running batches they are all the
    /// texts and vectors a run holds. Default: 4.
    /// </summary>
    public int MaxWaitingBatches { get; init; } = 4;

    /// <summary>
    /// Pauses the run (<see cref="WorkKind.Embedding"/>): it waits before every batch while embedding is paused.
    /// <see cref="ResourceLimits.MaxThreads"/> limits the batches that run at the same time on all devices together. The other limits are the
    /// pool's business: give it the same budget. Default: nothing is limited.
    /// </summary>
    public IResourceBudget Budget { get; init; } = UnlimitedResourceBudget.Instance;

    /// <summary>Receives an <see cref="EmbeddingDeviceMeasured"/> per device and run, and the <see cref="EmbeddingSchedulerIssue"/> events.</summary>
    public IEngineEventSink? Events { get; init; }

    /// <summary>
    /// Shows the running batches, the devices and the pauses while the run works (<see cref="EngineStage.Embed"/>). What the stage has done and its
    /// total are the caller's to report, because only the caller knows when a vector is stored. Null: nobody watches.
    /// </summary>
    public IndexRunReporter? Progress { get; init; }

    /// <summary>
    /// When a device fails with a batch, it tries the batch once more after this time, for example because a server dropped the connection. Only when
    /// that fails too does it leave the run. A device that reports <see cref="EngineMessageCodes.EmbeddingDeviceLost"/> does not try again. The
    /// wait and both calls count as the time of the batch. From zero to one minute. Default: null, a device that fails leaves the run at once.
    /// </summary>
    public TimeSpan? DeviceRetryDelay { get; init; }

    /// <summary>The clock; replaced in tests.</summary>
    public TimeProvider TimeProvider { get; init; } = TimeProvider.System;
}

/// <summary>
/// Spreads passages over the devices of a pool: it forms batches, gives them to free devices as the scheduler says, and moves the batch of a
/// device that fails to another one. For an application with an index loop of its own.
/// </summary>
public sealed class EmbeddingDispatcher
{
    private static readonly TimeSpan MaxDeviceRetryDelay = TimeSpan.FromMinutes(1);

    private readonly IEmbeddingPool _pool;
    private readonly IEmbeddingScheduler _scheduler;
    private readonly EmbeddingDispatcherOptions _options;
    private readonly Lock _gate = new();
    private int _running;

    // Under _gate, so that a new plan reaches the run that is going on or the next one, whichever takes it.
    private EmbeddingPoolPlan _plan;
    private EmbeddingDispatcherRun? _run;

    /// <summary>Creates a dispatcher. The pool stays the caller's, who disposes it after the last run.</summary>
    /// <param name="pool">The pool, opened with the devices of the plan.</param>
    /// <param name="scheduler">The scheduler that made the plan.</param>
    /// <param name="plan">The plan; it has at least one device.</param>
    /// <param name="options">The options; null: the default values.</param>
    public EmbeddingDispatcher(
        IEmbeddingPool pool, IEmbeddingScheduler scheduler, EmbeddingPoolPlan plan, EmbeddingDispatcherOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(pool);
        ArgumentNullException.ThrowIfNull(scheduler);
        CheckPlan(plan);
        _pool = pool;
        _scheduler = scheduler;
        _plan = plan;
        _options = options ?? new EmbeddingDispatcherOptions();
        ArgumentOutOfRangeException.ThrowIfLessThan(_options.MaxWaitingBatches, 1, nameof(options));
        ArgumentNullException.ThrowIfNull(_options.Budget, nameof(options));
        ArgumentNullException.ThrowIfNull(_options.TimeProvider, nameof(options));
        if (_options.DeviceRetryDelay is { } delay)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(delay, TimeSpan.Zero, nameof(options));
            ArgumentOutOfRangeException.ThrowIfGreaterThan(delay, MaxDeviceRetryDelay, nameof(options));
        }
    }

    /// <summary>What each device did in the last run that came to its end.</summary>
    internal IReadOnlyList<EmbeddingDeviceWork> LastWork { get; private set; } = [];

    /// <summary>
    /// Replaces the plan: its devices, batch sizes and <see cref="EmbeddingPoolPlan.RepeatLastBatches"/>. It holds for the run that is going on, from
    /// the next batch on, and for later runs. For example, a run begins on one device and goes on with more when they have been opened.
    /// <para>
    /// Batches that run are finished where they are. A device the new plan does not name gets no more work, but stays in reserve: it works while none
    /// of the named ones is in the pool, and when all of them have failed. A device that failed in this run gets no more work in it, also when the
    /// new plan names it.
    /// </para>
    /// <para>
    /// The plan opens no device. The pool has to list it (<see cref="IEmbeddingPool.Executors"/>), and until the first one is there the earlier ones go on.
    /// <see cref="EmbeddingPoolDeviceUse.ParallelBatches"/> does not change a device that is open.
    /// </para>
    /// <para>
    /// May be called from any thread, also by the scheduler. A plan that is given in <see cref="IEmbeddingScheduler.Completed"/> applies before the run
    /// can end for lack of a device.
    /// </para>
    /// </summary>
    /// <param name="plan">The whole new plan; it has at least one device.</param>
    public void ChangePlan(EmbeddingPoolPlan plan)
    {
        CheckPlan(plan);
        lock (_gate)
        {
            _plan = plan;
            _run?.ChangePlan(plan);
        }
    }

    private static void CheckPlan(EmbeddingPoolPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (plan.Devices is not { Count: > 0 })
        {
            throw new ArgumentException("The plan has no device: such a run works without a pool.", nameof(plan));
        }
    }

    /// <summary>
    /// Embeds the work. Each item comes back exactly once, in batches, in the order in which they finish. Reading the work stops while the caller
    /// takes no results.
    /// <para>
    /// A text that fails comes back with its <see cref="EmbeddingResult.Error"/>. A device that fails gets no more work in this run, and its batch goes
    /// to another device. When none is left, the finished results come first and then the <see cref="EmbeddingException"/> of the last device.
    /// </para>
    /// <para>
    /// Cancelling, or leaving the loop, cancels the running batches and waits until the devices have returned, so the pool can be disposed
    /// afterwards. One run at a time.
    /// </para>
    /// </summary>
    /// <param name="work">The passages. It is read on another thread, and only as far as needed.</param>
    /// <param name="cancellationToken">Stops the run.</param>
    public IAsyncEnumerable<IReadOnlyList<EmbeddedWork>> RunAsync(
        IAsyncEnumerable<EmbeddingWork> work, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(work);
        return IterateAsync(work, cancellationToken);
    }

    private async IAsyncEnumerable<IReadOnlyList<EmbeddedWork>> IterateAsync(
        IAsyncEnumerable<EmbeddingWork> work, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        if (Interlocked.Exchange(ref _running, 1) != 0)
        {
            throw new InvalidOperationException("Another run of this dispatcher has not ended.");
        }
        try
        {
            await using var run = BeginRun(work, cancellationToken);
            await foreach (var batch in run.ReadResultsAsync(cancellationToken))
            {
                yield return batch;
                run.Taken(batch.Length);
            }
            LastWork = run.DeviceWork;
            if (run.WasCancelled)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }
        }
        finally
        {
            lock (_gate)
            {
                _run = null;
            }
            Volatile.Write(ref _running, 0);
        }
    }

    private EmbeddingDispatcherRun BeginRun(IAsyncEnumerable<EmbeddingWork> work, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            return _run = new EmbeddingDispatcherRun(_pool, _scheduler, _plan, _options, work, cancellationToken);
        }
    }
}
