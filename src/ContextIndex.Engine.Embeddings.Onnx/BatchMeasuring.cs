// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Runtime.ExceptionServices;

namespace ContextIndex.Engine.Embeddings.Onnx;

/// <summary>Texts that go into one inference.</summary>
internal sealed record TextBatch(int[][] Texts, int PaddedLength);

/// <summary>Takes the time of batches that run as in a provider with enough texts for all of its slots.</summary>
internal sealed class BatchMeasuring
{
    private readonly IReadOnlyList<TextBatch> _batches;
    private readonly TimeSpan _atLeast;
    private readonly Action<TextBatch, CancellationToken> _infer;
    private readonly TimeProvider _time;
    private readonly Lock _gate = new();
    private long _started;
    private int _next;
    private Exception? _failure;

    private BatchMeasuring(IReadOnlyList<TextBatch> batches, TimeSpan atLeast, Action<TextBatch, CancellationToken> infer, TimeProvider time)
    {
        _batches = batches;
        _atLeast = atLeast;
        _infer = infer;
        _time = time;
    }

    /// <summary>Whole passes over the batches that were begun.</summary>
    private int Passes { get; set; } = 1;

    /// <summary>The batches the provider forms: longest text first, padded to a common step; a text alone is not padded.</summary>
    /// <param name="texts">The token ids of the texts.</param>
    /// <param name="maxBatchTokens">The most padded tokens in one batch.</param>
    /// <param name="places">The texts of a batch by its longest one, in place of the tokens, for a device with fixed shapes.</param>
    public static IReadOnlyList<TextBatch> Form(IReadOnlyList<int[]> texts, int maxBatchTokens, Func<int, int?>? places = null)
    {
        int[][] order = [.. texts.OrderByDescending(text => text.Length)];
        var batches = new List<TextBatch>();
        for (var start = 0; start < order.Length;)
        {
            var padded = OnnxEmbeddingProvider.Padded(order[start].Length);
            var count = Math.Clamp(places?.Invoke(order[start].Length) ?? maxBatchTokens / padded, 1, order.Length - start);
            batches.Add(new TextBatch(order[start..(start + count)], count == 1 ? order[start].Length : padded));
            start += count;
        }
        return batches;
    }

    /// <summary>
    /// The first batch once without the clock, then whole passes until <paramref name="atLeast"/> is reached. A pass begins while the last
    /// batches of the one before still run, so the workers never wait for each other. A failure stops all of them.
    /// </summary>
    public static (int Passes, TimeSpan Duration) Run(
        IReadOnlyList<TextBatch> batches, int workers, TimeSpan atLeast, Action<TextBatch, CancellationToken> infer, CancellationToken cancellationToken,
        TimeProvider? time = null)
    {
        infer(batches[0], cancellationToken);
        var measuring = new BatchMeasuring(batches, atLeast, infer, time ?? TimeProvider.System);
        var duration = measuring.RunWorkers(workers, cancellationToken);
        return (measuring.Passes, duration);
    }

    private TimeSpan RunWorkers(int workers, CancellationToken cancellationToken)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var running = new List<Task>();
        _started = _time.GetTimestamp();
        try
        {
            while (running.Count < workers)
            {
                // Threads of their own: a busy thread pool would start them late, and the device would seem slower than it is.
                running.Add(Task.Factory.StartNew(() => Work(stop), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default));
            }
        }
        catch (Exception exception)
        {
            // Too many threads for the system. Those that run use the session of the caller: they end before this call does.
            Fail(exception, stop);
        }
        Task.WaitAll(running, CancellationToken.None);
        var duration = _time.GetElapsedTime(_started);
        cancellationToken.ThrowIfCancellationRequested();
        if (_failure is { } failure)
        {
            ExceptionDispatchInfo.Throw(failure);
        }
        return duration;
    }

    private void Work(CancellationTokenSource stop)
    {
        try
        {
            while (Next() is { } batch)
            {
                _infer(batch, stop.Token);
            }
        }
        catch (Exception exception)
        {
            Fail(exception, stop);
        }
    }

    /// <summary>Keeps the first failure; what the other workers report afterwards is only that they were stopped.</summary>
    private void Fail(Exception exception, CancellationTokenSource stop)
    {
        Interlocked.CompareExchange(ref _failure, exception, null);
        stop.Cancel();
    }

    private TextBatch? Next()
    {
        lock (_gate)
        {
            if (_next == _batches.Count)
            {
                if (_time.GetElapsedTime(_started) >= _atLeast)
                {
                    return null;
                }
                _next = 0;
                Passes++;
            }
            return _batches[_next++];
        }
    }
}
