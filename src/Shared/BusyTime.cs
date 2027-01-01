// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using ContextIndex.Engine.Resources;

namespace ContextIndex.Engine;

/// <summary>The shares of the time in percent, from 1 to 99, that count for a model where it runs; null: no limit. Compiled into the packages that compute.</summary>
internal readonly record struct TimeLimit(int? Gpu, int? Processor)
{
    public bool IsNone => Gpu is null && Processor is null;

    /// <param name="limits">The limits of the resource budget.</param>
    /// <param name="gpuLayers">The layers on the graphics processor.</param>
    /// <param name="layers">All layers; 0: not known, so the processor may compute some.</param>
    /// <param name="gpuId">The graphics processor, for its own limit; null: not known.</param>
    public static TimeLimit Of(ResourceLimits limits, int gpuLayers, int layers, string? gpuId = null) => new(
        gpuLayers > 0 && limits.GetMaxGpuTimePercent(gpuId) is < 100 and var gpu ? gpu : null,
        (gpuLayers == 0 || gpuLayers < layers || layers == 0) && limits.MaxCpuTimePercent is < 100 and var processor ? processor : null);
}

/// <summary>
/// The computing time of one device, for one kind of work. It counts how long the device computed beyond its share; that is made up for by time that
/// passes. Up to <paramref name="maxConcurrent"/> steps at a time compute on it, admitted in the order in which they asked, so that the time a step
/// takes is time the device is busy with it.
/// </summary>
/// <remarks>In any period, the device computes for at most its share of the period and of <see cref="Window"/>, and one step more per turn in flight.</remarks>
internal sealed class BusyTimeDevice(TimeProvider time, int maxConcurrent)
{
    /// <summary>
    /// How far a step may come early after steps that came late: a timer of the system can wake 15 ms late or more, longer than a token takes. Without
    /// it, the device would stay far below its share. A device that was idle for long gets no more than this either.
    /// </summary>
    public static readonly TimeSpan Window = TimeSpan.FromMilliseconds(250);

    private static readonly ConditionalWeakTable<IResourceBudget, ConcurrentDictionary<(WorkKind Kind, string Key, TimeProvider Time), BusyTimeDevice>> ByBudget = [];

    // Its waiting steps go on in the order in which they came. The limit can only grow (GrowTo), so the maximum it was ever given room for.
    private readonly SemaphoreSlim _turn = new(maxConcurrent, int.MaxValue);

    // Guards the fields below: with more than one turn admitted at a time, _turn no longer does.
    private readonly Lock _gate = new();

    /// <summary>Seconds of computing that no time has made up for yet, at <see cref="_settled"/>.</summary>
    private double _used;
    private long _settled = time.GetTimestamp();

    private int _maxConcurrent = maxConcurrent;

    /// <summary>The device as all models with this budget see it, for this kind of work.</summary>
    public static BusyTimeDevice Of(IResourceBudget budget, WorkKind kind, string key, TimeProvider time, int maxConcurrent)
    {
        var device = ByBudget.GetOrCreateValue(budget).GetOrAdd(
            (kind, key, time), static (device, concurrent) => new BusyTimeDevice(device.Time, concurrent), maxConcurrent);
        device.GrowTo(maxConcurrent);
        return device;
    }

    /// <summary>
    /// A later caller that asks for more turns at once than any caller before it widens the limit for everyone; it is never narrowed
    /// again, so a caller that asks for fewer never takes turns away from one that asked for more.
    /// </summary>
    private void GrowTo(int maxConcurrent)
    {
        lock (_gate)
        {
            if (maxConcurrent > _maxConcurrent)
            {
                _turn.Release(maxConcurrent - _maxConcurrent);
                _maxConcurrent = maxConcurrent;
            }
        }
    }

    public Task EnterAsync(CancellationToken cancellationToken) => _turn.WaitAsync(cancellationToken);

    public void Leave() => _turn.Release();

    /// <summary>How long the device has to rest before the next step. Only in a turn.</summary>
    public TimeSpan Rest(int percent)
    {
        lock (_gate)
        {
            var now = time.GetTimestamp();
            MakeUp(time.GetElapsedTime(_settled, now), percent);
            _settled = now;
            var over = (_used * 100 / percent) - Window.TotalSeconds;
            // A timer counts whole milliseconds. The small part is what is left of a rest by rounding.
            return over <= 1e-6 ? TimeSpan.Zero : TimeSpan.FromMilliseconds(Math.Ceiling((over * 1000) - 1e-3));
        }
    }

    /// <summary>Counts a step that has just ended. Only in a turn.</summary>
    public void Computed(TimeSpan duration, int percent)
    {
        lock (_gate)
        {
            // First the time before the step, then the step with its own time: a part of that belongs to the share.
            var now = time.GetTimestamp();
            MakeUp(time.GetElapsedTime(_settled, now) - duration, percent);
            _used += duration.TotalSeconds;
            MakeUp(duration, percent);
            _settled = now;
        }
    }

    /// <summary>Time that has passed makes up for its share of computing. Only under <see cref="_gate"/>.</summary>
    private void MakeUp(TimeSpan passed, int percent) => _used = Math.Max(0, _used - (passed.TotalSeconds * percent / 100));
}

/// <summary>
/// A limit on how many steps run at the same time, shared by every caller that gives the same budget and key, however many callers or
/// models they belong to.
/// </summary>
internal sealed class ThreadGate
{
    private static readonly ConditionalWeakTable<IResourceBudget, ConcurrentDictionary<string, ThreadGate>> ByBudget = [];

    private readonly SemaphoreSlim _slots;

    private ThreadGate(int maxThreads) => _slots = new SemaphoreSlim(maxThreads, maxThreads);

    /// <summary>The gate as all callers with this budget and key share it. Sized once, by whichever of them asks for it first.</summary>
    public static ThreadGate Of(IResourceBudget budget, string key, int maxThreads) =>
        ByBudget.GetOrCreateValue(budget).GetOrAdd(key, static (_, max) => new ThreadGate(max), maxThreads);

    /// <summary>Waits for a free slot; dispose the result to give it back.</summary>
    public IDisposable Enter(CancellationToken cancellationToken)
    {
        _slots.Wait(cancellationToken);
        return new Lease(_slots);
    }

    private sealed class Lease(SemaphoreSlim slots) : IDisposable
    {
        private int _released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
            {
                slots.Release();
            }
        }
    }
}

/// <summary>The turn of one step on the devices that have a limit. Dispose it when the step has ended.</summary>
internal sealed class BusyTimeTurn : IDisposable
{
    /// <summary>The longest wait before the limits are read again.</summary>
    private static readonly TimeSpan LongestWait = TimeSpan.FromSeconds(1);

    private BusyTimeDevice? _processor;
    private BusyTimeDevice? _gpu;
    private TimeProvider _time = TimeProvider.System;
    private TimeLimit _limit;

    public async Task EnterProcessorAsync(IResourceBudget budget, WorkKind kind, string key, TimeProvider time, int maxConcurrent, CancellationToken cancellationToken) =>
        _processor = await EnterAsync(budget, kind, key, time, maxConcurrent, cancellationToken);

    public async Task EnterGpuAsync(IResourceBudget budget, WorkKind kind, string key, TimeProvider time, int maxConcurrent, CancellationToken cancellationToken) =>
        _gpu = await EnterAsync(budget, kind, key, time, maxConcurrent, cancellationToken);

    /// <summary>How long to wait before asking again; zero: the step may begin. A limit that is gone no longer counts.</summary>
    public TimeSpan Rest(TimeLimit limit)
    {
        _limit = limit;
        var processor = limit.Processor is { } share ? _processor?.Rest(share) ?? TimeSpan.Zero : TimeSpan.Zero;
        var gpu = limit.Gpu is { } gpuShare ? _gpu?.Rest(gpuShare) ?? TimeSpan.Zero : TimeSpan.Zero;
        var rest = processor > gpu ? processor : gpu;
        return rest < LongestWait ? rest : LongestWait;
    }

    /// <summary>Runs the step and counts its time, also when it fails.</summary>
    /// <param name="work">The step.</param>
    /// <param name="deviceTime">Asked after the step: how long the graphics processor computed of it; null: not known, so all of the time counts.</param>
    public T Measure<T>(Func<T> work, Func<TimeSpan?> deviceTime)
    {
        TimeSpan? computed = null;
        var started = _time.GetTimestamp();
        try
        {
            var result = work();
            computed = deviceTime();
            return result;
        }
        finally
        {
            var duration = _time.GetElapsedTime(started);
            _processor?.Computed(duration, _limit.Processor ?? 100);
            _gpu?.Computed(computed is { } part && part < duration ? part : duration, _limit.Gpu ?? 100);
        }
    }

    public void Dispose()
    {
        _gpu?.Leave();
        _processor?.Leave();
        (_gpu, _processor) = (null, null);
    }

    private async Task<BusyTimeDevice> EnterAsync(
        IResourceBudget budget, WorkKind kind, string key, TimeProvider time, int maxConcurrent, CancellationToken cancellationToken)
    {
        _time = time;
        var device = BusyTimeDevice.Of(budget, kind, key, time, maxConcurrent);
        await device.EnterAsync(cancellationToken);
        return device;
    }
}
