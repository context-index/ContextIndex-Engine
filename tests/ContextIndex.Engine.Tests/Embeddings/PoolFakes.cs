// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using ContextIndex.Engine.Embeddings;

namespace ContextIndex.Engine.Tests.Embeddings;

/// <summary>One call of a <see cref="TestExecutor"/>.</summary>
internal sealed record EmbeddingCall(int Number, IReadOnlyList<string> Texts, CancellationToken Token);

/// <summary>A device without a model: the vector of a text is its length. What a call does first, for example wait or fail, is given.</summary>
internal sealed class TestExecutor(string deviceId, Func<EmbeddingCall, Task>? before = null) : IEmbeddingExecutor
{
    private readonly Lock _gate = new();
    private readonly List<EmbeddingCall> _calls = [];
    private int _places = 1;
    private int _running;

    public string DeviceId => deviceId;

    public EmbeddingDeviceInfo Info { get; init; } = new(EmbeddingDeviceKind.Gpu);

    public int MaxConcurrentBatches
    {
        get => Volatile.Read(ref _places);
        set => Volatile.Write(ref _places, value);
    }

    public Func<string, EmbeddingResult> Result { get; init; } = text => EmbeddingResult.Success(new float[] { text.Length }, tokens: 1);

    public int Running => Volatile.Read(ref _running);

    public int MostRunning { get; private set; }

    public IReadOnlyList<EmbeddingCall> Calls
    {
        get
        {
            lock (_gate)
            {
                return [.. _calls];
            }
        }
    }

    public async ValueTask<IReadOnlyList<EmbeddingResult>> EmbedPassagesAsync(
        IReadOnlyList<string> texts, CancellationToken cancellationToken = default)
    {
        EmbeddingCall call;
        lock (_gate)
        {
            call = new EmbeddingCall(_calls.Count + 1, texts, cancellationToken);
            _calls.Add(call);
            MostRunning = Math.Max(MostRunning, Interlocked.Increment(ref _running));
        }
        try
        {
            if (before is not null)
            {
                await before(call);
            }
            return [.. texts.Select(Result)];
        }
        finally
        {
            Interlocked.Decrement(ref _running);
        }
    }

    public static EmbeddingException Lost() => new(new EngineMessage(EngineMessageCodes.EmbeddingDeviceLost));

    public static Task UntilCancelled(EmbeddingCall call) => Task.Delay(Timeout.Infinite, call.Token);
}

/// <summary>A pool the test changes. It is final unless <c>joining</c> is true.</summary>
internal sealed class TestPool(IReadOnlyList<IEmbeddingExecutor> executors, bool joining = false) : IEmbeddingPool
{
    private readonly SemaphoreSlim _changes = new(0);
    private volatile IReadOnlyList<IEmbeddingExecutor> _executors = executors;
    private volatile bool _joining = joining;
    private int _waits;

    public IReadOnlyList<IEmbeddingExecutor> Executors => _executors;

    public IReadOnlyList<EmbeddingDeviceStatus> Devices { get; set; } = [];

    /// <summary>Thrown by the wait for a change.</summary>
    public Exception? WaitFailure { get; init; }

    public void Change(params IReadOnlyList<IEmbeddingExecutor> now)
    {
        _executors = now;
        _changes.Release();
    }

    public void NoMore()
    {
        _joining = false;
        _changes.Release();
    }

    /// <summary>How often a change was waited for. The run has seen a change when it waits for the next one.</summary>
    public int Waits => Volatile.Read(ref _waits);

    public async ValueTask<bool> WaitForChangeAsync(CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _waits);
        if (WaitFailure is not null)
        {
            throw WaitFailure;
        }
        if (_joining)
        {
            await _changes.WaitAsync(cancellationToken);
        }
        return _joining;
    }

    public bool IsDisposed { get; private set; }

    public ValueTask DisposeAsync()
    {
        IsDisposed = true;
        return ValueTask.CompletedTask;
    }
}

/// <summary>A scheduler whose answers are given.</summary>
internal sealed class TestScheduler(Func<EmbeddingRouteRequest, EmbeddingRoute>? route = null) : IEmbeddingScheduler
{
    public List<EmbeddingRouteRequest> Requests { get; } = [];

    public List<EmbeddingBatchCompletion> Completions { get; } = [];

    public Action<EmbeddingBatchCompletion>? OnCompleted { get; init; }

    /// <summary>The answers for the end of a run; null: the rule of the dispatcher.</summary>
    public Func<EmbeddingRepeatRequest, EmbeddingRepeat>? OnRepeat { get; init; }

    public ConcurrentQueue<EmbeddingRepeatRequest> RepeatRequests { get; } = [];

    /// <summary>The plan of a run; null: there is none.</summary>
    public Func<EmbeddingPoolRequest, EmbeddingPoolPlan?>? Plan { get; init; }

    public ValueTask<EmbeddingPoolPlan?> PlanAsync(EmbeddingPoolRequest request, CancellationToken cancellationToken = default) => new(Plan?.Invoke(request));

    public EmbeddingRoute Route(EmbeddingRouteRequest request)
    {
        lock (Requests)
        {
            Requests.Add(request);
        }
        return route?.Invoke(request) ?? EmbeddingRoute.Automatic;
    }

    public EmbeddingRepeat Repeat(EmbeddingRepeatRequest request)
    {
        RepeatRequests.Enqueue(request);
        return OnRepeat?.Invoke(request) ?? EmbeddingRepeat.Automatic;
    }

    public void Completed(EmbeddingBatchCompletion completion)
    {
        lock (Completions)
        {
            Completions.Add(completion);
        }
        OnCompleted?.Invoke(completion);
    }

    public int RequestCount
    {
        get
        {
            lock (Requests)
            {
                return Requests.Count;
            }
        }
    }
}

/// <summary>Work that is there at once, and how much of it was read.</summary>
internal sealed class TestWork(int count)
{
    private int _read;

    public int Read => Volatile.Read(ref _read);

    public bool Disposed { get; private set; }

    /// <summary>Runs before an item is given, with its number from 0.</summary>
    public Func<int, CancellationToken, Task>? Before { get; init; }

    public static string TextOf(long id) => new('x', (int)(id % 50) + 1);

    public async IAsyncEnumerable<EmbeddingWork> ItemsAsync([EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        try
        {
            for (var i = 0; i < count; i++)
            {
                if (Before is not null)
                {
                    await Before(i, cancellationToken);
                }
                Interlocked.Increment(ref _read);
                yield return new EmbeddingWork(i, TextOf(i));
            }
        }
        finally
        {
            Disposed = true;
        }
    }
}
