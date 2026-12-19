// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0
using System.Collections.Frozen;
using ContextIndex.Engine.Events;
using ContextIndex.Engine.Runs;
using ContextIndex.Engine.Scheduling.Watching;

namespace ContextIndex.Engine.Scheduling;

/// <summary>Options and host ports of a <see cref="RunScheduler"/>.</summary>
public sealed record SchedulerOptions
{
    /// <summary>
    /// Failures that another attempt does not repair. They are not retried: the collection is blocked until the next rescan, a request
    /// of the host or a new schedule.
    /// </summary>
    public static IReadOnlySet<string> DefaultPermanentFailures { get; } = new[]
    {
        EngineMessageCodes.StoreReadOnly,
        EngineMessageCodes.StoreSealed,
        EngineMessageCodes.StoreRebuildRequired,
        EngineMessageCodes.StoreSchemaMissing,
        EngineMessageCodes.StoreSchemaOutdated,
        EngineMessageCodes.StoreSchemaNewer,
        EngineMessageCodes.StoreDamaged,
        EngineMessageCodes.StoreNotRegistered,
        EngineMessageCodes.StoreIdInUse,
        EngineMessageCodes.SourcesOverlap,
    }.ToFrozenSet(StringComparer.Ordinal);

    /// <summary>Runs at the same time, over all collections. A collection never has two.</summary>
    public int MaxConcurrentRuns { get; init; } = 2;

    /// <summary>Lanes with their own limit inside <see cref="MaxConcurrentRuns"/>: name and runs at the same time.</summary>
    public IReadOnlyDictionary<string, int> Lanes { get; init; } = new Dictionary<string, int>(StringComparer.Ordinal);

    /// <summary>A waiting run rises by one priority each time this interval is over, so no run waits forever.</summary>
    public TimeSpan AgingInterval { get; init; } = TimeSpan.FromMinutes(10);

    /// <summary>A change starts a run when no further change came for this time.</summary>
    public TimeSpan ChangeQuietPeriod { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>A change starts a run after this time at the latest, also when changes never stop.</summary>
    public TimeSpan ChangeMaxDelay { get; init; } = TimeSpan.FromMinutes(1);

    /// <summary>The rescan interval while a folder cannot be watched, or not reliably (network drives).</summary>
    public TimeSpan UnwatchedRescanInterval { get; init; } = TimeSpan.FromMinutes(15);

    /// <summary>Delays after failed runs.</summary>
    public RetryDelays FailureRetry { get; init; } = new(TimeSpan.FromSeconds(30), TimeSpan.FromHours(1));

    /// <summary>Delays while another run holds the write lease. Each attempt leaves a cancelled run in the journal.</summary>
    public RetryDelays BusyRetry { get; init; } = new(TimeSpan.FromSeconds(15), TimeSpan.FromMinutes(5));

    /// <summary>Delays before a folder that cannot be watched is tried again.</summary>
    public RetryDelays WatchRetry { get; init; } = new(TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(15));

    /// <summary>Error codes (<see cref="IndexRun.ReasonCode"/>) that are not retried.</summary>
    public IReadOnlySet<string> PermanentFailures { get; init; } = DefaultPermanentFailures;

    /// <summary>
    /// Approves the runs the scheduler wants to start by itself. Default: refuse, so nothing starts that the host did not ask for.
    /// </summary>
    public IRunConsent Consent { get; init; } = RunConsent.Refuse;

    /// <summary>Runs start only while all of them allow it. The host disposes them.</summary>
    public IReadOnlyList<IRunCondition> Conditions { get; init; } = [];

    /// <summary>Whether a condition that stops allowing runs also stops the running ones; they continue later. False: they finish.</summary>
    public bool StopRunsOnCondition { get; init; } = true;

    /// <summary>Keeps what is waiting over a restart. Default: in memory.</summary>
    public IScheduleStore Store { get; init; } = new InMemoryScheduleStore();

    /// <summary>The journal of the engine, to continue runs a crash interrupted and to estimate runs; null: neither.</summary>
    public IRunJournal? Journal { get; init; }

    /// <summary>See <see cref="IndexRunnerOptions.IsOwnerAlive"/>.</summary>
    public Func<string, bool>? IsOwnerAlive { get; init; }

    /// <summary>Watches folders.</summary>
    public IChangeWatcher Watcher { get; init; } = new FileSystemChangeWatcher();

    /// <summary>Receives the <see cref="SchedulerEvent"/>s, one at a time and in order.</summary>
    public IEngineEventSink? Events { get; init; }

    /// <summary>The clock; replaced in tests.</summary>
    public TimeProvider TimeProvider { get; init; } = TimeProvider.System;

    /// <summary>Starts background work. Tests run it on the calling thread.</summary>
    internal Action<Func<Task>> Launch { get; init; } = work => _ = Task.Run(work);

    internal void Validate()
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(MaxConcurrentRuns, 1);
        ArgumentNullException.ThrowIfNull(Lanes);
        foreach (var limit in Lanes.Values)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1, nameof(Lanes));
        }
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(AgingInterval, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfLessThan(ChangeQuietPeriod, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfLessThan(ChangeMaxDelay, ChangeQuietPeriod);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(UnwatchedRescanInterval, TimeSpan.Zero);
        FailureRetry.Validate(nameof(FailureRetry));
        BusyRetry.Validate(nameof(BusyRetry));
        WatchRetry.Validate(nameof(WatchRetry));
        ArgumentNullException.ThrowIfNull(PermanentFailures);
        ArgumentNullException.ThrowIfNull(Consent);
        ArgumentNullException.ThrowIfNull(Conditions);
        ArgumentNullException.ThrowIfNull(Store);
        ArgumentNullException.ThrowIfNull(Watcher);
        ArgumentNullException.ThrowIfNull(TimeProvider);
    }
}
