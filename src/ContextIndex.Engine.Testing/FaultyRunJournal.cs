// Copyright (c) 2026 Husam Ebish. All rights reserved. Licence terms to be added before the repository becomes public.

using ContextIndex.Engine.Runs;

namespace ContextIndex.Engine.Testing;

/// <summary>
/// A run journal whose writes can be made to fail or block: each hook runs before the write reaches the inner journal; an exception
/// from it replaces the write.
/// </summary>
public sealed class FaultyRunJournal(IRunJournal inner) : IRunJournal
{
    private int _starts;
    private int _finishes;

    /// <summary>Receives the number of the call, from 1.</summary>
    public Func<int, CancellationToken, Task>? BeforeStart { get; init; }

    /// <summary>Receives the number of the call, from 1.</summary>
    public Func<int, CancellationToken, Task>? BeforeFinish { get; init; }

    public int Finishes => Volatile.Read(ref _finishes);

    public async ValueTask StartAsync(IndexRun run, CancellationToken cancellationToken = default)
    {
        var call = Interlocked.Increment(ref _starts);
        if (BeforeStart is not null)
        {
            await BeforeStart(call, cancellationToken);
        }
        await inner.StartAsync(run, cancellationToken);
    }

    public async ValueTask<bool> FinishAsync(IndexRun run, CancellationToken cancellationToken = default)
    {
        var call = Interlocked.Increment(ref _finishes);
        if (BeforeFinish is not null)
        {
            await BeforeFinish(call, cancellationToken);
        }
        return await inner.FinishAsync(run, cancellationToken);
    }

    public ValueTask<IndexRun?> GetAsync(Guid runId, CancellationToken cancellationToken = default) =>
        inner.GetAsync(runId, cancellationToken);

    public ValueTask<IReadOnlyList<IndexRun>> ListAsync(RunListQuery query, CancellationToken cancellationToken = default) =>
        inner.ListAsync(query, cancellationToken);
}
