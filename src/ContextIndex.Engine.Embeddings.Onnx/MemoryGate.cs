// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Embeddings.Onnx;

/// <summary>
/// Lets inferences start while their estimated memory fits the budget, in the order they asked. One that is larger than the whole budget
/// runs alone. An inference can bring a lower limit of its own (that of its call): it starts only while all memory in use fits that one.
/// </summary>
internal sealed class MemoryGate(long budget)
{
    private readonly Lock _gate = new();
    private readonly LinkedList<(long Cost, long Limit, TaskCompletionSource Ready)> _waiting = [];
    private long _used;

    public long Budget => budget;

    /// <summary>The largest amount in use at one time.</summary>
    public long Peak { get; private set; }

    /// <summary>Inferences that were let in.</summary>
    public long Entries { get; private set; }

    /// <summary>
    /// Estimated working memory of one inference in bytes. It is an estimate for transformer models with 16 attention heads, not a
    /// measurement: the states of a layer grow with the length, the attention with its square.
    /// </summary>
    public static long Estimate(int texts, int length, int dimensions) =>
        texts * (64L * length * dimensions + 64L * length * length);

    /// <summary>Waits for the memory; dispose the result to return it.</summary>
    public ValueTask<IDisposable> EnterAsync(long cost, CancellationToken cancellationToken) => EnterAsync(cost, budget, cancellationToken);

    /// <summary>Waits for the memory within the budget and within <paramref name="limit"/>; dispose the result to return it.</summary>
    public async ValueTask<IDisposable> EnterAsync(long cost, long limit, CancellationToken cancellationToken)
    {
        limit = Math.Clamp(limit, 1, budget);
        cost = Math.Clamp(cost, 0, limit);
        LinkedListNode<(long Cost, long Limit, TaskCompletionSource Ready)>? node = null;
        lock (_gate)
        {
            if (_waiting.Count == 0 && _used + cost <= limit)
            {
                Take(cost);
            }
            else
            {
                node = _waiting.AddLast((cost, limit, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)));
            }
        }
        if (node is not null)
        {
            try
            {
                await node.Value.Ready.Task.WaitAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                lock (_gate)
                {
                    if (node.List is null)
                    {
                        // Admitted at the same moment: give it back.
                        _used -= cost;
                    }
                    else
                    {
                        _waiting.Remove(node);
                    }
                    Admit();
                }
                throw;
            }
        }
        return new Lease(this, cost);
    }

    private void Take(long cost)
    {
        _used += cost;
        Peak = Math.Max(Peak, _used);
        Entries++;
    }

    private void Admit()
    {
        while (_waiting.First is { } first && _used + first.Value.Cost <= first.Value.Limit)
        {
            _waiting.RemoveFirst();
            Take(first.Value.Cost);
            first.Value.Ready.SetResult();
        }
    }

    private sealed class Lease(MemoryGate gate, long cost) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            lock (gate._gate)
            {
                if (!_disposed)
                {
                    _disposed = true;
                    gate._used -= cost;
                    gate.Admit();
                }
            }
        }
    }
}
