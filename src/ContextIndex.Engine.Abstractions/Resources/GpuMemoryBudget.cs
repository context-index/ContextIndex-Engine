// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Events;

namespace ContextIndex.Engine.Resources;

/// <summary>
/// The memory of the GPUs that several models share: a budget for each GPU and what the resident models take of it, by their own estimates. Give the same
/// instance to every model that is to be counted, and ask it before another one is loaded. Thread-safe.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>It only counts and answers. It refuses no load and unloads nothing: that is the decision of the application.</item>
/// <item>The numbers are estimates, not measurements, and they count only the models that were given this instance, not other programs.</item>
/// <item>It is independent of <see cref="GpuLimit.MaxMemoryPercent"/> and <see cref="ResourceLimits.MaxGpuMemoryPercent"/>, which decide what one model
/// puts on a GPU, each model by itself.</item>
/// </list>
/// </remarks>
public sealed class GpuMemoryBudget
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, long> _bytes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _percent = new(StringComparer.Ordinal);
    private readonly List<GpuMemoryReservation> _reservations = [];

    /// <summary>Sets the budget of a GPU in bytes. With a percentage as well, the smaller one counts.</summary>
    /// <param name="gpuId">The <see cref="GpuAdapter.Id"/>.</param>
    /// <param name="maxBytes">At least 0; null: no limit in bytes.</param>
    public void SetMaxBytes(string gpuId, long? maxBytes)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gpuId);
        if (maxBytes is { } bytes)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(bytes, nameof(maxBytes));
        }
        lock (_gate)
        {
            if (maxBytes is { } value)
            {
                _bytes[gpuId] = value;
            }
            else
            {
                _bytes.Remove(gpuId);
            }
        }
    }

    /// <summary>
    /// Sets the budget of a GPU as a share of all its memory: <see cref="GpuAdapter.MemoryBytes"/>, or <see cref="GpuAdapter.SharedMemoryBytes"/> for an
    /// integrated GPU. With a number of bytes as well, the smaller one counts.
    /// </summary>
    /// <param name="gpuId">The <see cref="GpuAdapter.Id"/>.</param>
    /// <param name="maxPercent">From 0 to 100; null: no limit in percent.</param>
    public void SetMaxPercent(string gpuId, int? maxPercent)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gpuId);
        if (maxPercent is { } percent)
        {
            GpuLimit.CheckPercent(percent, nameof(maxPercent));
        }
        lock (_gate)
        {
            if (maxPercent is { } value)
            {
                _percent[gpuId] = value;
            }
            else
            {
                _percent.Remove(gpuId);
            }
        }
    }

    /// <summary>What the resident models take of a GPU now, and its budget.</summary>
    /// <param name="gpu">The GPU. Its memory is needed for a budget in percent.</param>
    public GpuMemoryUsage GetUsage(GpuAdapter gpu)
    {
        ArgumentNullException.ThrowIfNull(gpu);
        lock (_gate)
        {
            var (budget, unknown) = BudgetOf(gpu);
            GpuMemoryUse[] models = [.. _reservations.Where(entry => entry.GpuId == gpu.Id).Select(entry => entry.Use)];
            return new GpuMemoryUsage(gpu.Id, budget, Sum(gpu.Id), Array.AsReadOnly(models)) { IsBudgetUnknown = unknown };
        }
    }

    /// <summary>Whether something of this size still fits on a GPU beside what the resident models take. Nothing is reserved.</summary>
    /// <param name="gpu">The GPU. Its memory is needed for a budget in percent.</param>
    /// <param name="requiredBytes">The estimated memory, at least 0, for example <c>ChatModelMemory.TotalBytes</c> of the catalog of models.</param>
    public GpuMemoryCheck Check(GpuAdapter gpu, long requiredBytes)
    {
        ArgumentNullException.ThrowIfNull(gpu);
        ArgumentOutOfRangeException.ThrowIfNegative(requiredBytes);
        lock (_gate)
        {
            var (budget, unknown) = BudgetOf(gpu);
            return new GpuMemoryCheck(gpu.Id, requiredBytes, Sum(gpu.Id), budget) { IsBudgetUnknown = unknown };
        }
    }

    /// <summary>
    /// Counts memory as taken until the result is disposed, also when it exceeds the budget. The models of the engine do this themselves; use it for a
    /// model the application runs.
    /// </summary>
    /// <param name="gpu">The GPU.</param>
    /// <param name="kind">What kind of model it is.</param>
    /// <param name="model">A name of the model for <see cref="GetUsage"/>.</param>
    /// <param name="estimatedBytes">The estimated memory, at least 0.</param>
    public GpuMemoryReservation Reserve(GpuAdapter gpu, ModelKind kind, string model, long estimatedBytes)
    {
        ArgumentNullException.ThrowIfNull(gpu);
        ArgumentNullException.ThrowIfNull(model);
        ArgumentOutOfRangeException.ThrowIfNegative(estimatedBytes);
        var reservation = new GpuMemoryReservation(this, gpu.Id, new GpuMemoryUse(kind, model, estimatedBytes));
        lock (_gate)
        {
            _reservations.Add(reservation);
        }
        return reservation;
    }

    internal void Release(GpuMemoryReservation reservation)
    {
        lock (_gate)
        {
            _reservations.Remove(reservation);
        }
    }

    /// <summary>Call under the lock.</summary>
    private long Sum(string gpuId)
    {
        long sum = 0;
        foreach (var entry in _reservations)
        {
            if (entry.GpuId == gpuId)
            {
                var bytes = entry.Use.EstimatedBytes;
                sum = bytes > long.MaxValue - sum ? long.MaxValue : sum + bytes;
            }
        }
        return sum;
    }

    /// <summary>Call under the lock. Unknown: a percentage is set and the memory of the GPU is not known.</summary>
    private (long? Bytes, bool Unknown) BudgetOf(GpuAdapter gpu)
    {
        long? budget = _bytes.TryGetValue(gpu.Id, out var bytes) ? bytes : null;
        if (!_percent.TryGetValue(gpu.Id, out var percent))
        {
            return (budget, false);
        }
        var all = gpu.Kind == GpuKind.Integrated && gpu.SharedMemoryBytes > 0 ? gpu.SharedMemoryBytes : gpu.MemoryBytes;
        if (percent == 0)
        {
            return (0, false);
        }
        if (all <= 0)
        {
            return (budget, percent < 100);
        }
        var share = percent == 100 ? all : all / 100 * percent;
        return (Math.Min(share, budget ?? long.MaxValue), false);
    }
}

/// <summary>Memory counted in a <see cref="GpuMemoryBudget"/>. Disposing it gives it back; a second time does nothing.</summary>
public sealed class GpuMemoryReservation : IDisposable
{
    private readonly GpuMemoryBudget _budget;

    internal GpuMemoryReservation(GpuMemoryBudget budget, string gpuId, GpuMemoryUse use)
    {
        _budget = budget;
        GpuId = gpuId;
        Use = use;
    }

    /// <summary>The GPU, by its <see cref="GpuAdapter.Id"/>.</summary>
    public string GpuId { get; }

    /// <summary>What is counted.</summary>
    public GpuMemoryUse Use { get; }

    /// <inheritdoc/>
    public void Dispose() => _budget.Release(this);
}

/// <summary>What one resident model takes of a GPU. A model with several sessions can appear more than once.</summary>
/// <param name="Kind">What kind of model it is.</param>
/// <param name="Model">Its name: the file name of a chat model, the id of an embedding model.</param>
/// <param name="EstimatedBytes">The estimated memory; not a measurement.</param>
public sealed record GpuMemoryUse(ModelKind Kind, string Model, long EstimatedBytes);

/// <summary>The memory of one GPU as a <see cref="GpuMemoryBudget"/> counts it.</summary>
/// <param name="GpuId">The GPU, by its <see cref="GpuAdapter.Id"/>.</param>
/// <param name="BudgetBytes">The budget; null: none, or not known (<see cref="IsBudgetUnknown"/>).</param>
/// <param name="EstimatedBytes">What all resident models take, by estimate.</param>
/// <param name="Models">The parts of that.</param>
public sealed record GpuMemoryUsage(string GpuId, long? BudgetBytes, long EstimatedBytes, IReadOnlyList<GpuMemoryUse> Models)
{
    /// <summary>A budget in percent is set, and the memory of the GPU is not known.</summary>
    public bool IsBudgetUnknown { get; init; }

    /// <summary>What is left of the budget, at least 0; null: there is no budget, or it is not known.</summary>
    public long? AvailableBytes => IsBudgetUnknown || BudgetBytes is not { } budget ? null : Math.Max(0, budget - EstimatedBytes);
}

/// <summary>Whether a model fits on a GPU beside the resident ones.</summary>
/// <param name="GpuId">The GPU, by its <see cref="GpuAdapter.Id"/>.</param>
/// <param name="RequiredBytes">What it would take in addition, by estimate.</param>
/// <param name="UsedBytes">What the resident models take, by estimate.</param>
/// <param name="BudgetBytes">The budget; null: none, or not known (<see cref="IsBudgetUnknown"/>).</param>
public sealed record GpuMemoryCheck(string GpuId, long RequiredBytes, long UsedBytes, long? BudgetBytes)
{
    /// <summary>A budget in percent is set, and the memory of the GPU is not known.</summary>
    public bool IsBudgetUnknown { get; init; }

    /// <summary>
    /// True: it stays within the budget, or there is none. False: it would exceed it. Null: it cannot be said, because the memory of the GPU is not
    /// known.
    /// </summary>
    public bool? Fits => BudgetBytes is { } budget && (UsedBytes > budget || RequiredBytes > budget - UsedBytes) ? false : IsBudgetUnknown ? null : true;
}
