// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Events;
using ContextIndex.Engine.Resources;

namespace ContextIndex.Engine.Chat.LlamaCpp;

/// <summary>A model of a <see cref="LlamaCppModelPool"/>.</summary>
/// <param name="Model">
/// How it is loaded and run; every replica gets these options. <see cref="LlamaCppModelOptions.IdleUnloadDelay"/> counts for each replica by itself.
/// <see cref="LlamaCppModelOptions.GpuMemory"/> is replaced by the budget of the pool. When neither <see cref="LlamaCppModelOptions.GpuId"/> nor
/// <see cref="LlamaCppModelOptions.GpuIndex"/> is set, the pool chooses the graphics processor of each replica.
/// </param>
public sealed record LlamaCppPooledModelOptions(LlamaCppModelOptions Model)
{
    /// <summary>
    /// The most copies of the weights in memory at once, at least 1. Another one is loaded only when all loaded ones generate
    /// <see cref="LlamaCppModelOptions.MaxParallelGenerations"/> answers. More answers on one graphics processor need less memory with
    /// <see cref="LlamaCppModelOptions.MaxParallelGenerations"/>; replicas are for several graphics processors.
    /// </summary>
    public int Replicas { get; init; } = 1;

    /// <summary>
    /// The most memory of a graphics processor one replica may take, by estimate, with its contexts and buffers. Only as many layers as fit run
    /// there, the others on the processor; <see cref="LlamaCppModelStatus.Warning"/> then has <see cref="EngineMessageCodes.ChatGpuLimited"/>.
    /// Null: as much as the model needs.
    /// </summary>
    public long? MaxGpuMemoryBytes { get; init; }

    internal void Validate()
    {
        ArgumentNullException.ThrowIfNull(Model);
        Model.Validate();
        ArgumentOutOfRangeException.ThrowIfLessThan(Replicas, 1);
        if (MaxGpuMemoryBytes is { } bytes)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(bytes, nameof(MaxGpuMemoryBytes));
        }
    }
}

/// <summary>
/// Keeps several local chat models in memory at once, also several copies of one, within the memory of the graphics processors. Add the models,
/// then use each one as an <see cref="IChatModel"/>: the pool loads and unloads the weights. Thread-safe.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>The memory of a graphics processor is what its <see cref="GpuMemoryBudget"/> allows, at most all it has, less what everything counted
/// there takes, by estimate (<see cref="ComputePlacements.Place"/>).</item>
/// <item>Weights stay for the <see cref="LlamaCppModelOptions.IdleUnloadDelay"/> of their model. When another model needs the memory earlier, the
/// idle weights that were used longest ago leave first (<see cref="ModelUnloadReason.Evicted"/>). Weights an answer uses are never unloaded.</item>
/// <item>When answers of other models hold the memory, an answer waits until enough of it is idle. So do not ask one model of a pool inside the
/// loop over an answer of another one unless both fit.</item>
/// <item>A model that does not fit even alone fails with <see cref="EngineMessageCodes.ChatModelOutOfMemory"/>, or runs elsewhere as
/// <see cref="LlamaCppModelOptions.GpuFallback"/> says.</item>
/// <item>Models on the processor are not counted: they leave only after their idle time.</item>
/// </list>
/// </remarks>
public sealed class LlamaCppModelPool : IAsyncDisposable
{
    private readonly GpuMemoryBudget _gpuMemory;
    private readonly Func<ILlamaBackend> _backend;

    // One load at a time looks for room. Never held while waiting for an answer to end.
    private readonly SemaphoreSlim _placing = new(1, 1);

    // Guards the fields below and the use of the replicas.
    private readonly Lock _lock = new();
    private readonly List<LlamaCppPooledModel> _models = [];
    private readonly List<Share> _shares = [];
    private TaskCompletionSource _changed = NewSignal();
    private long _uses;
    private bool _disposed;

    /// <summary>Creates an empty pool.</summary>
    /// <param name="gpuMemory">
    /// The memory the models share, also with models outside the pool that count in it; the pool unloads only its own. Null: all the memory of every
    /// graphics processor.
    /// </param>
    public LlamaCppModelPool(GpuMemoryBudget? gpuMemory = null)
        : this(gpuMemory, () => new LlamaSharpBackend())
    {
    }

    internal LlamaCppModelPool(GpuMemoryBudget? gpuMemory, Func<ILlamaBackend> backend)
    {
        _gpuMemory = gpuMemory ?? new GpuMemoryBudget();
        _backend = backend;
    }

    /// <summary>Adds a model: checks it like <see cref="LlamaCppChatModel.OpenAsync(LlamaCppModelOptions, CancellationToken)"/>. No weights are loaded yet.</summary>
    /// <returns>The model. Disposing it takes it out of the pool.</returns>
    /// <exception cref="ChatFailureException">With one of the codes of <see cref="LlamaCppChatModel.OpenAsync(LlamaCppModelOptions, CancellationToken)"/>.</exception>
    public async Task<LlamaCppPooledModel> AddAsync(LlamaCppPooledModelOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();
        ObjectDisposedException.ThrowIf(_disposed, this);
        var settings = options.Model with { GpuMemory = _gpuMemory, MaxGpuMemoryBytes = options.MaxGpuMemoryBytes };
        var replicas = new List<LlamaReplica>();
        try
        {
            for (var i = 0; i < options.Replicas; i++)
            {
                var replica = new LlamaReplica(this, Path.GetFileName(settings.ModelPath));
                replica.Model = await LlamaCppChatModel.OpenAsync(settings, _backend(), replica, cancellationToken);
                replicas.Add(replica);
            }
            var model = new LlamaCppPooledModel(this, replicas, settings.MaxParallelGenerations);
            lock (_lock)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                _models.Add(model);
            }
            return model;
        }
        catch
        {
            foreach (var replica in replicas)
            {
                await replica.Model.DisposeAsync();
            }
            throw;
        }
    }

    /// <summary>Disposes all models: cancels their answers, waits until they ended and releases all memory.</summary>
    public async ValueTask DisposeAsync()
    {
        LlamaCppPooledModel[] models;
        lock (_lock)
        {
            _disposed = true;
            models = [.. _models];
        }
        await Task.WhenAll(models.Select(model => model.DisposeAsync().AsTask()));
    }

    internal void Remove(LlamaCppPooledModel model)
    {
        lock (_lock)
        {
            _models.Remove(model);
        }
    }

    /// <summary>
    /// Chooses the replica of an answer: the one in memory with the fewest answers; when all of them are full, one that is not in memory; without
    /// one, the answer queues at the one with the fewest.
    /// </summary>
    /// <param name="model">The model.</param>
    /// <param name="mayGrow">False: no further replica is loaded.</param>
    internal LlamaReplica Enter(LlamaCppPooledModel model, bool mayGrow)
    {
        lock (_lock)
        {
            LlamaReplica[] active = [.. model.Members.Where(replica => replica.IsActive)];
            var chosen = active.Where(replica => replica.Users < model.AnswersPerReplica).MinBy(replica => replica.Users)
                ?? (mayGrow ? model.Members.FirstOrDefault(replica => !replica.IsActive) : null)
                ?? active.MinBy(replica => replica.Users)
                ?? model.Members[0];
            chosen.Users++;
            return chosen;
        }
    }

    internal void Leave(LlamaReplica replica)
    {
        lock (_lock)
        {
            replica.Users--;
            replica.LastUse = ++_uses;
            Signal();
        }
    }

    /// <summary>See <see cref="ILlamaResidency.PlaceAsync"/>.</summary>
    internal async Task<LlamaRoom?> PlaceAsync(LlamaReplica replica, IReadOnlyList<LlamaCandidate> candidates, CancellationToken cancellationToken)
    {
        while (true)
        {
            Task changed;
            await _placing.WaitAsync(cancellationToken);
            try
            {
                IReadOnlyList<LlamaCandidate> ordered;
                lock (_lock)
                {
                    // Taken before the look: what ends from now on wakes this up.
                    changed = _changed.Task;
                    ordered = Order(replica, candidates);
                }
                foreach (var candidate in ordered)
                {
                    if (HasRoom(candidate))
                    {
                        return Take(replica, candidate);
                    }
                }
                foreach (var candidate in ordered)
                {
                    if (await EvictForAsync(replica, candidate))
                    {
                        return Take(replica, candidate);
                    }
                }
                lock (_lock)
                {
                    if (replica.Owner.Members.Any(other => other != replica && other.IsActive))
                    {
                        throw new LlamaPoolFullException();
                    }
                    if (!ordered.Any(candidate => CanGetRoom(replica, candidate)))
                    {
                        return null;
                    }
                }
            }
            finally
            {
                _placing.Release();
            }
            await changed.WaitAsync(cancellationToken);
        }
    }

    internal IDisposable Count(LlamaReplica replica, GpuAdapter gpu, long bytes)
    {
        var share = new Share(this, replica, _gpuMemory.Reserve(gpu, ModelKind.Chat, replica.Name, bytes));
        lock (_lock)
        {
            _shares.Add(share);
        }
        return share;
    }

    /// <summary>
    /// A graphics processor without a replica of the model first: a second one beside the first makes nothing faster. An integrated one only when
    /// there is no other, as for a model alone. Call under the lock.
    /// </summary>
    private IReadOnlyList<LlamaCandidate> Order(LlamaReplica replica, IReadOnlyList<LlamaCandidate> candidates)
    {
        var hasOther = candidates.Any(candidate => candidate.Target.Gpu is { Kind: not GpuKind.Integrated });
        return
        [
            .. candidates
                .Where(candidate => !hasOther || candidate.Target.Gpu is not { Kind: GpuKind.Integrated })
                .OrderBy(candidate => _shares.Any(share => share.Replica.Owner == replica.Owner && share.GpuId == candidate.Target.Gpu?.Id)),
        ];
    }

    private ComputeDeviceFit Fit(GpuAdapter gpu, long bytes) =>
        // The limits of the model are in the layers of the candidate already.
        ComputePlacements.Place([new ComputeDevice(gpu, [])], bytes, limits: null, _gpuMemory).Devices[0];

    /// <summary>Whether it fits now. What cannot be said does not hold up a load, as for a model alone.</summary>
    private bool HasRoom(LlamaCandidate candidate) =>
        candidate is not { Target.Gpu: { } gpu, Bytes: { } bytes } || Fit(gpu, bytes).Fits != false;

    private LlamaRoom Take(LlamaReplica replica, LlamaCandidate candidate) => new(
        candidate.Target, candidate is { Target.Gpu: { } gpu, Bytes: { } bytes } ? Count(replica, gpu, bytes) : null);

    /// <summary>Unloads idle weights of other models, the ones used longest ago first, but only when that makes enough room.</summary>
    private async Task<bool> EvictForAsync(LlamaReplica replica, LlamaCandidate candidate)
    {
        if (candidate is not { Target.Gpu: { } gpu, Bytes: { } bytes })
        {
            return true;
        }
        Share[] idle;
        lock (_lock)
        {
            idle = [.. _shares.Where(share => share.GpuId == gpu.Id && share.Replica.Users == 0 && share.Replica.Owner != replica.Owner)
                .OrderBy(share => share.Replica.LastUse)];
        }
        if (!Covers(gpu, bytes, idle))
        {
            return false;
        }
        foreach (var share in idle)
        {
            // Releasing the memory blocks. An answer that began meanwhile keeps its weights.
            if (await Task.Run(share.Replica.Model.TryEvict, CancellationToken.None) && HasRoom(candidate))
            {
                return true;
            }
        }
        return HasRoom(candidate);
    }

    /// <summary>
    /// Whether waiting helps: other weights of the pool are still there, and without them it would fit. Its own do not count: they are given up, and
    /// their last answers cannot end before this load does. Call under the lock.
    /// </summary>
    private bool CanGetRoom(LlamaReplica replica, LlamaCandidate candidate)
    {
        if (candidate is not { Target.Gpu: { } gpu, Bytes: { } bytes })
        {
            return true;
        }
        Share[] others = [.. _shares.Where(share => share.GpuId == gpu.Id && share.Replica != replica)];
        return HasRoom(candidate) || (others.Length > 0 && Covers(gpu, bytes, others));
    }

    private bool Covers(GpuAdapter gpu, long bytes, Share[] shares) =>
        bytes - (Fit(gpu, bytes).AvailableBytes ?? 0) <= shares.Sum(share => share.Bytes);

    /// <summary>Wakes the loads that wait for room. Call under the lock.</summary>
    private void Signal()
    {
        var changed = _changed;
        _changed = NewSignal();
        changed.SetResult();
    }

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>The memory of one replica on a graphics processor.</summary>
    private sealed class Share(LlamaCppModelPool pool, LlamaReplica replica, GpuMemoryReservation reservation) : IDisposable
    {
        public LlamaReplica Replica => replica;

        public string GpuId => reservation.GpuId;

        public long Bytes => reservation.Use.EstimatedBytes;

        public void Dispose()
        {
            lock (pool._lock)
            {
                if (pool._shares.Remove(this))
                {
                    reservation.Dispose();
                    pool.Signal();
                }
            }
        }
    }
}

/// <summary>One copy of a model in a pool. <see cref="Users"/> and <see cref="LastUse"/> are guarded by the lock of the pool.</summary>
internal sealed class LlamaReplica(LlamaCppModelPool pool, string name) : ILlamaResidency
{
    /// <summary>The file name, for <see cref="GpuMemoryBudget.GetUsage"/>.</summary>
    public string Name => name;

    public LlamaCppChatModel Model { get; set; } = null!;

    public LlamaCppPooledModel Owner { get; set; } = null!;

    /// <summary>The answers and loads that use it or wait for it.</summary>
    public int Users { get; set; }

    /// <summary>The number of its last use, counted over the pool; 0: never.</summary>
    public long LastUse { get; set; }

    /// <summary>In memory, or on the way there.</summary>
    public bool IsActive => Users > 0 || Model.Status.IsLoaded;

    public Task<LlamaRoom?> PlaceAsync(IReadOnlyList<LlamaCandidate> candidates, CancellationToken cancellationToken) =>
        pool.PlaceAsync(this, candidates, cancellationToken);

    public IDisposable Count(GpuAdapter gpu, long bytes) => pool.Count(this, gpu, bytes);
}
