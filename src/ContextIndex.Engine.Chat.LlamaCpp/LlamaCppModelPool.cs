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

    /// <summary>
    /// True: the pool never unloads this model's weights to make room for another model, also not under memory pressure. The model that asks
    /// for the room fails with <see cref="EngineMessageCodes.ChatModelOutOfMemory"/> instead (or runs elsewhere as
    /// <see cref="LlamaCppModelOptions.GpuFallback"/> says). The weights still leave after their <see cref="LlamaCppModelOptions.IdleUnloadDelay"/>
    /// and by <see cref="LlamaCppPooledModel.UnloadAsync"/>. <see cref="LlamaCppPooledModel.Keep"/> changes it later.
    /// </summary>
    public bool Keep { get; init; }

    /// <summary>
    /// False: an answer or a load that finds no room now does not wait until other answers end, but fails at once with
    /// <see cref="EngineMessageCodes.ChatModelOutOfMemory"/> (or runs elsewhere as <see cref="LlamaCppModelOptions.GpuFallback"/> says). Idle
    /// weights of models that are not kept are still unloaded first. True (default): it waits.
    /// </summary>
    public bool WaitForRoom { get; init; } = true;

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

/// <summary>What the models of a <see cref="LlamaCppModelPool"/> may use together, besides the memory of the graphics processors.</summary>
public sealed record LlamaCppPoolLimits
{
    /// <summary>The most models that can be added at once, at least 1; null: no limit. <see cref="LlamaCppModelPool.AddAsync"/> refuses the next one.</summary>
    public int? MaxModels { get; init; }

    /// <summary>
    /// The most memory of the computer the weights in memory may take together, at least 1; null: no limit. Each replica in memory counts the size
    /// of its model file, which is an upper bound whatever part of it runs on a graphics processor. A load that does not fit unloads idle weights
    /// of other models that are not kept (<see cref="LlamaCppPooledModelOptions.Keep"/>), the ones used longest ago first, and otherwise waits or
    /// fails like a load without room on a graphics processor. A model whose file is larger than the limit can never load.
    /// </summary>
    public long? MaxLoadedBytes { get; init; }

    internal void Validate()
    {
        if (MaxModels is { } models)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(models, 1, nameof(MaxModels));
        }
        if (MaxLoadedBytes is { } bytes)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(bytes, 1, nameof(MaxLoadedBytes));
        }
    }
}

/// <summary>A replica of a <see cref="LlamaCppPooledModel"/>: where it is and what it holds.</summary>
/// <param name="Index">The position among the replicas of its model, from 0.</param>
/// <param name="Status">Whether it is in memory and where it runs. <see cref="LlamaCppModelStatus.Gpu"/> is the graphics processor card.</param>
/// <param name="GpuBytes">What the pool counts for its weights and contexts on the graphics processor, by estimate; 0: nothing counted.</param>
/// <param name="FileBytes">The size of the model file, which counts against <see cref="LlamaCppPoolLimits.MaxLoadedBytes"/> while it is in memory.</param>
public sealed record LlamaCppReplicaInfo(int Index, LlamaCppModelStatus Status, long GpuBytes, long FileBytes);

/// <summary>An unload of weights the pool made for another model, from <see cref="LlamaCppModelPool.Evicted"/>.</summary>
/// <param name="Model">The model that lost its weights.</param>
/// <param name="ReplicaIndex">Its replica, as <see cref="LlamaCppReplicaInfo.Index"/>.</param>
/// <param name="GpuId">The <see cref="GpuAdapter.Id"/> of the graphics processor the weights were on; null: none.</param>
/// <param name="GpuBytes">What the pool counted for them on it, by estimate.</param>
/// <param name="FileBytes">The size of the model file.</param>
/// <param name="For">The model that needed the room.</param>
public sealed record LlamaCppEviction(LlamaCppPooledModel Model, int ReplicaIndex, string? GpuId, long GpuBytes, long FileBytes, LlamaCppPooledModel For);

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
/// <item>Weights of a model with <see cref="LlamaCppPooledModelOptions.Keep"/> are never unloaded for another model.</item>
/// <item>When answers of other models hold the memory, an answer waits until enough of it is idle (unless
/// <see cref="LlamaCppPooledModelOptions.WaitForRoom"/> is false, or only kept models could give the room). So do not ask one model of a pool
/// inside the loop over an answer of another one unless both fit).</item>
/// <item>A model that does not fit even alone fails with <see cref="EngineMessageCodes.ChatModelOutOfMemory"/>, or runs elsewhere as
/// <see cref="LlamaCppModelOptions.GpuFallback"/> says.</item>
/// <item>Models on the processor are not counted: they leave only after their idle time.</item>
/// </list>
/// </remarks>
public sealed class LlamaCppModelPool : IAsyncDisposable
{
    private readonly GpuMemoryBudget _gpuMemory;
    private readonly Func<ILlamaBackend> _backend;
    private readonly LlamaCppPoolLimits _limits;

    // One load at a time looks for room. Never held while waiting for an answer to end.
    private readonly SemaphoreSlim _placing = new(1, 1);

    // Guards the fields below and the use of the replicas.
    private readonly Lock _lock = new();
    private readonly List<LlamaCppPooledModel> _models = [];
    private readonly List<Share> _shares = [];
    private TaskCompletionSource _changed = NewSignal();
    private long _uses;
    private int _adding;
    private bool _disposed;

    /// <summary>Creates an empty pool.</summary>
    /// <param name="gpuMemory">
    /// The memory the models share, also with models outside the pool that count in it; the pool unloads only its own. Null: all the memory of every
    /// graphics processor.
    /// </param>
    /// <param name="limits">How many models, and how much memory of the computer, the pool may use; null: no limit.</param>
    /// <exception cref="ArgumentOutOfRangeException">A limit is less than 1.</exception>
    public LlamaCppModelPool(GpuMemoryBudget? gpuMemory = null, LlamaCppPoolLimits? limits = null)
        : this(gpuMemory, limits ?? new LlamaCppPoolLimits(), () => new LlamaSharpBackend())
    {
    }

    internal LlamaCppModelPool(GpuMemoryBudget? gpuMemory, Func<ILlamaBackend> backend)
        : this(gpuMemory, new LlamaCppPoolLimits(), backend)
    {
    }

    internal LlamaCppModelPool(GpuMemoryBudget? gpuMemory, LlamaCppPoolLimits limits, Func<ILlamaBackend> backend)
    {
        ArgumentNullException.ThrowIfNull(limits);
        limits.Validate();
        _gpuMemory = gpuMemory ?? new GpuMemoryBudget();
        _limits = limits;
        _backend = backend;
    }

    /// <summary>
    /// Raised after the pool unloaded weights of one model so that another one could load. It runs on the thread that made the room, outside the
    /// locks of the pool; an exception of a handler is ignored. Unloads for any other reason (idle time, <see cref="LlamaCppPooledModel.UnloadAsync"/>)
    /// do not raise it.
    /// </summary>
    public event Action<LlamaCppEviction>? Evicted;

    /// <summary>The models that were added and not disposed.</summary>
    public IReadOnlyList<LlamaCppPooledModel> Models
    {
        get
        {
            lock (_lock)
            {
                return [.. _models];
            }
        }
    }

    /// <summary>The size of the model files of all replicas in memory now, which counts against <see cref="LlamaCppPoolLimits.MaxLoadedBytes"/>.</summary>
    public long LoadedBytes
    {
        get
        {
            lock (_lock)
            {
                return LoadedBytesExcept(null);
            }
        }
    }

    /// <summary>Adds a model: checks it like <see cref="LlamaCppChatModel.OpenAsync(LlamaCppModelOptions, CancellationToken)"/>. No weights are loaded yet.</summary>
    /// <returns>The model. Disposing it takes it out of the pool.</returns>
    /// <exception cref="ChatFailureException">With one of the codes of <see cref="LlamaCppChatModel.OpenAsync(LlamaCppModelOptions, CancellationToken)"/>.</exception>
    public async Task<LlamaCppPooledModel> AddAsync(LlamaCppPooledModelOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();
        Reserve();
        var settings = options.Model with { GpuMemory = _gpuMemory, MaxGpuMemoryBytes = options.MaxGpuMemoryBytes };
        var replicas = new List<LlamaReplica>();
        try
        {
            var file = new FileInfo(settings.ModelPath);
            for (var i = 0; i < options.Replicas; i++)
            {
                var replica = new LlamaReplica(this, Path.GetFileName(settings.ModelPath)) { Index = i, FileBytes = file.Exists ? file.Length : 0 };
                replica.Model = await LlamaCppChatModel.OpenAsync(settings, _backend(), replica, cancellationToken);
                replicas.Add(replica);
            }
            var model = new LlamaCppPooledModel(this, replicas, settings.MaxParallelGenerations, options) { Keep = options.Keep };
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
        finally
        {
            lock (_lock)
            {
                _adding--;
            }
        }
    }

    /// <summary>Takes a place among the models that may be added.</summary>
    private void Reserve()
    {
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_limits.MaxModels is { } max && _models.Count + _adding >= max)
            {
                throw new InvalidOperationException($"The pool holds {max} models at most.");
            }
            _adding++;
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
                var fitsMemory = await MakeMemoryRoomAsync(replica);
                if (fitsMemory)
                {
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
                }
                lock (_lock)
                {
                    if (replica.Owner.Members.Any(other => other != replica && other.IsActive))
                    {
                        throw new LlamaPoolFullException();
                    }
                    // Without room now: no wait when the application asked not to, or when only kept weights are in the way.
                    var mayWait = replica.Owner.WaitForRoom
                        && (fitsMemory ? ordered.Any(candidate => CanGetRoom(replica, candidate)) : CanGetMemoryRoom(replica));
                    if (!mayWait)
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

    internal bool LimitsMemory => _limits.MaxLoadedBytes is not null;

    /// <summary>A load or an unload ended: the weights of the replica count by what its model says, and loads that wait look again.</summary>
    internal void Changed(LlamaReplica replica)
    {
        lock (_lock)
        {
            replica.Placed = false;
            Signal();
        }
    }

    /// <summary>What the replica holds on graphics processors, by estimate.</summary>
    internal long CountedGpuBytes(LlamaReplica replica)
    {
        lock (_lock)
        {
            return _shares.Where(share => share.Replica == replica).Sum(share => share.Bytes);
        }
    }

    /// <summary>The model files of the replicas in memory or on the way there, except one. Call under the lock.</summary>
    private long LoadedBytesExcept(LlamaReplica? except) =>
        _models.SelectMany(model => model.Members).Where(other => other != except && (other.Placed || other.Model.Status.IsLoaded)).Sum(other => other.FileBytes);

    /// <summary>Whether the weights of the replica fit under <see cref="LlamaCppPoolLimits.MaxLoadedBytes"/>; unloads idle ones for that. Call under the placing gate.</summary>
    private async Task<bool> MakeMemoryRoomAsync(LlamaReplica replica)
    {
        if (_limits.MaxLoadedBytes is not { } cap)
        {
            return true;
        }
        LlamaReplica[] idle;
        lock (_lock)
        {
            var deficit = LoadedBytesExcept(replica) + replica.FileBytes - cap;
            if (deficit <= 0)
            {
                return true;
            }
            idle = [.. Evictable(replica).OrderBy(other => other.LastUse)];
            if (idle.Sum(other => other.FileBytes) < deficit)
            {
                return false;
            }
        }
        foreach (var victim in idle)
        {
            await EvictAsync(victim, replica);
            lock (_lock)
            {
                if (LoadedBytesExcept(replica) + replica.FileBytes <= cap)
                {
                    return true;
                }
            }
        }
        return false;
    }

    /// <summary>Replicas in memory that no answer uses and that belong to another model that is not kept. Call under the lock.</summary>
    private IEnumerable<LlamaReplica> Evictable(LlamaReplica replica) =>
        _models.Where(model => model != replica.Owner && !model.Keep).SelectMany(model => model.Members)
            .Where(other => other.Users == 0 && !other.Placed && other.Model.Status.IsLoaded);

    /// <summary>Whether waiting helps against the limit of memory: weights that are not kept would leave room. Call under the lock.</summary>
    private bool CanGetMemoryRoom(LlamaReplica replica) =>
        _limits.MaxLoadedBytes is not { } cap
        || (replica.FileBytes <= cap
            && LoadedBytesExcept(replica) - _models.Where(model => model != replica.Owner && !model.Keep).SelectMany(model => model.Members)
                .Where(other => other.Placed || other.Model.Status.IsLoaded).Sum(other => other.FileBytes) + replica.FileBytes <= cap);

    /// <summary>Unloads idle weights for another model; false when an answer began or a load runs meanwhile.</summary>
    private async Task<bool> EvictAsync(LlamaReplica victim, LlamaReplica forReplica)
    {
        var (gpuId, gpuBytes) = Counted(victim);
        var (done, wasLoaded) = await Task.Run(
            () =>
            {
                var done = victim.Model.TryEvict(out var wasLoaded);
                return (done, wasLoaded);
            },
            CancellationToken.None);
        if (done && wasLoaded)
        {
            Raise(new LlamaCppEviction(victim.Owner, victim.Index, gpuId, gpuBytes, victim.FileBytes, forReplica.Owner));
        }
        return done;
    }

    private (string? GpuId, long Bytes) Counted(LlamaReplica replica)
    {
        lock (_lock)
        {
            Share[] shares = [.. _shares.Where(share => share.Replica == replica)];
            return (shares.FirstOrDefault()?.GpuId, shares.Sum(share => share.Bytes));
        }
    }

    private void Raise(LlamaCppEviction eviction)
    {
        try
        {
            Evicted?.Invoke(eviction);
        }
        catch (Exception)
        {
            // The application's handler must not break the load that made the room.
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

    private LlamaRoom Take(LlamaReplica replica, LlamaCandidate candidate)
    {
        lock (_lock)
        {
            replica.Placed = true;
        }
        return new LlamaRoom(candidate.Target, candidate is { Target.Gpu: { } gpu, Bytes: { } bytes } ? Count(replica, gpu, bytes) : null);
    }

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
            idle = [.. _shares.Where(share => share.GpuId == gpu.Id && share.Replica.Users == 0 && share.Replica.Owner != replica.Owner && !share.Replica.Owner.Keep)
                .OrderBy(share => share.Replica.LastUse)];
        }
        if (!Covers(gpu, bytes, idle))
        {
            return false;
        }
        foreach (var share in idle)
        {
            // Releasing the memory blocks. An answer that began meanwhile keeps its weights.
            if (await EvictAsync(share.Replica, replica) && HasRoom(candidate))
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
        Share[] others = [.. _shares.Where(share => share.GpuId == gpu.Id && share.Replica != replica && !share.Replica.Owner.Keep)];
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

    /// <summary>The position among the replicas of its model.</summary>
    public int Index { get; init; }

    /// <summary>The size of the model file; 0: not known.</summary>
    public long FileBytes { get; init; }

    /// <summary>Room was given to a load that has not ended. Guarded by the lock of the pool.</summary>
    public bool Placed { get; set; }

    /// <summary>The number of its last use, counted over the pool; 0: never.</summary>
    public long LastUse { get; set; }

    /// <summary>In memory, or on the way there.</summary>
    public bool IsActive => Users > 0 || Model.Status.IsLoaded;

    public bool LimitsMemory => pool.LimitsMemory;

    public void Changed() => pool.Changed(this);

    public Task<LlamaRoom?> PlaceAsync(IReadOnlyList<LlamaCandidate> candidates, CancellationToken cancellationToken) =>
        pool.PlaceAsync(this, candidates, cancellationToken);

    public IDisposable Count(GpuAdapter gpu, long bytes) => pool.Count(this, gpu, bytes);
}
