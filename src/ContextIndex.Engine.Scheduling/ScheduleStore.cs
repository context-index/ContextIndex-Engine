// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0
namespace ContextIndex.Engine.Scheduling;

/// <summary>What the scheduler remembers about a collection over a restart. Contains no document key, path or text.</summary>
/// <param name="Collection">The collection.</param>
public sealed record ScheduleState(CollectionRef Collection)
{
    /// <summary>When a run last completed.</summary>
    public DateTimeOffset? LastCompletedAt { get; init; }

    /// <summary>When the last completed run started (<see cref="CollectionSchedule.RescanFromRunStart"/>).</summary>
    public DateTimeOffset? LastStartedAt { get; init; }

    /// <summary>
    /// The stamp read before the last completed run (<see cref="CollectionSchedule.ChangeProbe"/>), or after it with
    /// <see cref="CollectionSchedule.ReadStampAfterRun"/>; null: none. A store that does not keep it causes one run at the next start.
    /// </summary>
    public ChangeStamp? ChangeStamp { get; init; }

    /// <summary>The run that waits or was working; null: none.</summary>
    public RunTrigger? PendingTrigger { get; init; }

    /// <summary>Whether that run reads every document again.</summary>
    public bool PendingRepair { get; init; }

    /// <summary>When that run may start, after a failure or a refusal.</summary>
    public DateTimeOffset? RetryAt { get; init; }

    /// <summary>Failed attempts since the last success.</summary>
    public int ConsecutiveFailures { get; init; }

    /// <summary>The host paused the collection.</summary>
    public bool IsPaused { get; init; }
}

/// <summary>
/// Host port that keeps the state of the schedules. The schedules themselves are set by the host after every start. The scheduler never
/// makes two calls at the same time.
/// </summary>
public interface IScheduleStore
{
    /// <summary>Every saved state. Read once, when the scheduler starts.</summary>
    ValueTask<IReadOnlyList<ScheduleState>> LoadAsync(CancellationToken cancellationToken = default);

    /// <summary>Saves the state of a collection, replacing the earlier one.</summary>
    ValueTask SaveAsync(ScheduleState state, CancellationToken cancellationToken = default);

    /// <summary>Forgets a collection.</summary>
    ValueTask RemoveAsync(CollectionRef collection, CancellationToken cancellationToken = default);
}

/// <summary>A schedule store that lasts as long as the process.</summary>
public sealed class InMemoryScheduleStore : IScheduleStore
{
    private readonly Lock _gate = new();
    private readonly Dictionary<CollectionRef, ScheduleState> _states = [];

    /// <inheritdoc/>
    public ValueTask<IReadOnlyList<ScheduleState>> LoadAsync(CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            return new([.. _states.Values]);
        }
    }

    /// <inheritdoc/>
    public ValueTask SaveAsync(ScheduleState state, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(state);
        lock (_gate)
        {
            _states[state.Collection] = state;
        }
        return ValueTask.CompletedTask;
    }

    /// <inheritdoc/>
    public ValueTask RemoveAsync(CollectionRef collection, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            _states.Remove(collection);
        }
        return ValueTask.CompletedTask;
    }
}
