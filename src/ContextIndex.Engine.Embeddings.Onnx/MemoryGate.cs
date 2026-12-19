// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Embeddings.Onnx;

/// <summary>
/// Lets inferences start while their estimated memory fits the budget, in the order they asked. One that is larger than the whole budget
/// runs alone.
/// </summary>
internal sealed class MemoryGate(long budget)
{
    private readonly Lock _gate = new();
    private readonly LinkedList<(long Cost, TaskCompletionSource Ready)> _waiting = [];
    private long _used;

    public long Budget => budget;

    /// <summary>The largest amount in use at one time.</summary>
    public long Peak { get; private set; }

    /// <summary>
    /// Estimated working memory of one inference in bytes. It is an estimate for transformer models with 16 attention heads, not a
    /// measurement: the states of a layer grow with the length, the attention with its square.
    /// </summary>
    public static long Estimate(int texts, int length, int dimensions) =>
        texts * (64L * length * dimensions + 64L * length * length);

    /// <summary>Waits for the memory; dispose the result to return it.</summary>
    public async ValueTask<IDisposable> EnterAsync(long cost, CancellationToken cancellationToken)
    {
        cost = Math.Clamp(cost, 0, budget);
        LinkedListNode<(long Cost, TaskCompletionSource Ready)>? node = null;
        lock (_gate)
        {
            if (_waiting.Count == 0 && _used + cost <= budget)
            {
                Take(cost);
            }
            else
            {
                node = _waiting.AddLast((cost, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)));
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
    }

    private void Admit()
    {
        while (_waiting.First is { } first && _used + first.Value.Cost <= budget)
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
