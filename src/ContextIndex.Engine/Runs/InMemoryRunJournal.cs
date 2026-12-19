// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Runs;

/// <summary>A run journal that lasts as long as the process, for hosts that do not keep a run history.</summary>
public sealed class InMemoryRunJournal : IRunJournal
{
    private readonly Lock _gate = new();
    private readonly Dictionary<Guid, IndexRun> _runs = [];

    /// <inheritdoc/>
    public ValueTask StartAsync(IndexRun run, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(run);
        CollectionId.ThrowIfInvalid(run.CollectionId);
        if (run.State != IndexRunState.Running)
        {
            throw new ArgumentException("A run starts in state Running.", nameof(run));
        }
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            if (!_runs.TryAdd(run.Id, run))
            {
                throw new InvalidOperationException("The run is already in the journal.");
            }
        }
        return ValueTask.CompletedTask;
    }

    /// <inheritdoc/>
    public ValueTask<bool> FinishAsync(IndexRun run, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(run);
        CollectionId.ThrowIfInvalid(run.CollectionId);
        if (run.State == IndexRunState.Running)
        {
            throw new ArgumentException("A run ends in a terminal state.", nameof(run));
        }
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            if (_runs.TryGetValue(run.Id, out var known) && known.State != IndexRunState.Running)
            {
                return ValueTask.FromResult(false);
            }
            _runs[run.Id] = run;
            return ValueTask.FromResult(true);
        }
    }

    /// <inheritdoc/>
    public ValueTask<IndexRun?> GetAsync(Guid runId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            return ValueTask.FromResult(_runs.GetValueOrDefault(runId));
        }
    }

    /// <inheritdoc/>
    public ValueTask<IReadOnlyList<IndexRun>> ListAsync(RunListQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentOutOfRangeException.ThrowIfLessThan(query.Limit, 1, nameof(query));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(query.Limit, RunListQuery.MaxLimit, nameof(query));
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            IReadOnlyList<IndexRun> runs =
            [
                .. _runs.Values
                    .Where(run => query.CollectionId is null || string.Equals(run.CollectionId, query.CollectionId, StringComparison.Ordinal))
                    .Where(run => query.State is null || run.State == query.State)
                    .OrderByDescending(run => run.StartedAt.UtcTicks)
                    .ThenBy(run => run.Id.ToString("D"), StringComparer.Ordinal)
                    .Take(query.Limit),
            ];
            return ValueTask.FromResult(runs);
        }
    }
}
