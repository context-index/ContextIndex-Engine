// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Globalization;
using ContextIndex.Engine.Events;
using ContextIndex.Engine.Resources;

namespace ContextIndex.Engine.Chat.LlamaCpp;

/// <summary>
/// What a load of a <see cref="LlamaCppPooledModel"/> does when the memory of the graphics processors that is free now does not hold all the layers
/// it asks for.
/// </summary>
public enum LlamaCppGpuShortage
{
    /// <summary>The pool unloads idle weights of other models that are not kept, so that all layers run on a graphics processor.</summary>
    UnloadIdle,

    /// <summary>
    /// Nothing is unloaded for the memory of a graphics processor, and nothing waits for it: the model loads with as many layers as fit on the one
    /// that holds the most, and runs the others on the processor; all of them there when not one layer fits.
    /// <see cref="LlamaCppModelStatus.Warning"/> then has <see cref="EngineMessageCodes.ChatGpuLimited"/>. The weights stay like that until they
    /// are unloaded. A further replica of a model is never loaded with fewer layers: the answer waits for the one in memory. The limits of
    /// <see cref="LlamaCppPoolLimits"/> still unload idle weights.
    /// </summary>
    FewerLayers,
}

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

    /// <summary>
    /// What a load does when the free memory of the graphics processors is too little (<see cref="LlamaCppModelPool.FreeGpuMemory"/> can state what
    /// is free). <see cref="LlamaCppPooledModel.GpuShortage"/> changes it later, for the loads that follow.
    /// </summary>
    public LlamaCppGpuShortage GpuShortage { get; init; }

    internal void Validate()
    {
        ArgumentNullException.ThrowIfNull(Model);
        Model.Validate();
        ArgumentOutOfRangeException.ThrowIfLessThan(Replicas, 1);
        if (!Enum.IsDefined(GpuShortage))
        {
            throw new ArgumentOutOfRangeException(nameof(GpuShortage));
        }
        if (MaxGpuMemoryBytes is { } bytes)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(bytes, nameof(MaxGpuMemoryBytes));
        }
    }
}

/// <summary>
/// What the models of a <see cref="LlamaCppModelPool"/> may use together, besides the memory of the graphics processors.
/// <see cref="LlamaCppModelPool.SetLimitsAsync"/> changes it while the pool runs.
/// </summary>
public sealed record LlamaCppPoolLimits
{
    /// <summary>
    /// The most models with weights in memory at once, at least 1; null: no limit. Several replicas of one model count once, and any number of models
    /// can be added. A load of one more unloads the idle model used longest ago that is not kept (<see cref="LlamaCppPooledModelOptions.Keep"/>),
    /// and otherwise waits or fails like a load without room on a graphics processor.
    /// </summary>
    public int? MaxModels { get; init; }

    /// <summary>
    /// The most memory of the computer the weights in memory may take together, at least 1; null: no limit. Each replica in memory counts the size
    /// of its model files less the weights of the layers that run on a graphics processor with memory of its own, by estimate
    /// (<see cref="LlamaCppReplicaInfo.RamBytes"/>). On an integrated one, on one llama.cpp does not describe and on the processor the whole size
    /// counts. A load that does not fit unloads idle weights of other models that are not kept (<see cref="LlamaCppPooledModelOptions.Keep"/>), the
    /// ones used longest ago first, and otherwise waits or fails like a load without room on a graphics processor. A model whose part in the memory
    /// of the computer is larger than the limit can never load.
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
/// <param name="FileBytes">The size of the model file, with all its parts.</param>
public sealed record LlamaCppReplicaInfo(int Index, LlamaCppModelStatus Status, long GpuBytes, long FileBytes)
{
    /// <summary>
    /// What its weights take of the memory of the computer now, by estimate: what counts against <see cref="LlamaCppPoolLimits.MaxLoadedBytes"/>;
    /// 0: not in memory.
    /// </summary>
    public long RamBytes { get; init; }
}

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
/// <item>Models on the processor take no memory of a graphics processor: they leave only after their idle time, or for the
/// <see cref="LlamaCppPoolLimits"/>.</item>
/// </list>
/// </remarks>
public sealed class LlamaCppModelPool : IAsyncDisposable
{
    private readonly GpuMemoryBudget _gpuMemory;
    private readonly Func<ILlamaBackend> _backend;
    private volatile LlamaCppPoolLimits _limits;
    private volatile Func<GpuAdapter, long?>? _freeGpuMemory;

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

    /// <summary>
    /// What the weights of all replicas in memory take of the memory of the computer now, by estimate, which counts against
    /// <see cref="LlamaCppPoolLimits.MaxLoadedBytes"/> (<see cref="LlamaCppReplicaInfo.RamBytes"/>).
    /// </summary>
    public long LoadedBytes
    {
        get
        {
            lock (_lock)
            {
                return RamBytesExcept(null);
            }
        }
    }

    /// <summary>The limits that count now.</summary>
    public LlamaCppPoolLimits Limits => _limits;

    /// <summary>
    /// What the application says is free of the memory of a graphics processor now, for example <see cref="GpuAdapter.FreeMemoryBytes"/> read again;
    /// null for a graphics processor it cannot say it of. A load then fits only when it also fits into this, less what other loads of the pool are
    /// about to take there, besides what the <see cref="GpuMemoryBudget"/> allows. It is asked at every load, also after the pool unloaded something,
    /// so give what is free at that moment. It is called while the pool looks for room: return at once and do not call the pool. What it throws ends
    /// the load. Null, the default: only the budget counts.
    /// </summary>
    public Func<GpuAdapter, long?>? FreeGpuMemory
    {
        get => _freeGpuMemory;
        set => _freeGpuMemory = value;
    }

    /// <summary>
    /// Changes <see cref="Limits"/> while the pool runs. Idle weights of models that are not kept are unloaded until the new ones hold
    /// (<see cref="ModelUnloadReason.Requested"/>; <see cref="Evicted"/> is not raised), and loads that wait for room look again. Weights an answer
    /// uses or that are being loaded stay: the next load that needs room unloads them when they are idle by then.
    /// </summary>
    /// <param name="limits">The new limits.</param>
    /// <param name="cancellationToken">Ends the wait for a load that looks for room now.</param>
    /// <exception cref="ArgumentOutOfRangeException">A limit is less than 1.</exception>
    public async Task SetLimitsAsync(LlamaCppPoolLimits limits, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(limits);
        limits.Validate();
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
        }
        await _placing.WaitAsync(cancellationToken);
        try
        {
            _limits = limits;
            var skipped = new HashSet<LlamaReplica>();
            while (true)
            {
                LlamaReplica? victim;
                lock (_lock)
                {
                    victim = NextVictim(null, null, null, skipped);
                }
                if (victim is null)
                {
                    break;
                }
                if (!await Task.Run(() => victim.Model.TryEvict(out _, ModelUnloadReason.Requested), CancellationToken.None))
                {
                    skipped.Add(victim);
                }
            }
            lock (_lock)
            {
                Signal();
            }
        }
        finally
        {
            _placing.Release();
        }
    }

    /// <summary>Adds a model: checks it like <see cref="LlamaCppChatModel.OpenAsync(LlamaCppModelOptions, CancellationToken)"/>. No weights are loaded yet.</summary>
    /// <returns>The model. Disposing it takes it out of the pool.</returns>
    /// <exception cref="ChatFailureException">With one of the codes of <see cref="LlamaCppChatModel.OpenAsync(LlamaCppModelOptions, CancellationToken)"/>.</exception>
    public async Task<LlamaCppPooledModel> AddAsync(LlamaCppPooledModelOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
        }
        var settings = options.Model with { GpuMemory = _gpuMemory, MaxGpuMemoryBytes = options.MaxGpuMemoryBytes };
        var replicas = new List<LlamaReplica>();
        try
        {
            var fileBytes = SizeOf(settings.ModelPath);
            for (var i = 0; i < options.Replicas; i++)
            {
                var replica = new LlamaReplica(this, Path.GetFileName(settings.ModelPath)) { Index = i, FileBytes = fileBytes };
                replica.Model = await LlamaCppChatModel.OpenAsync(settings, _backend(), replica, cancellationToken);
                replicas.Add(replica);
            }
            var model = new LlamaCppPooledModel(this, replicas, settings.MaxParallelGenerations, options)
            {
                Keep = options.Keep,
                GpuShortage = options.GpuShortage,
            };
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

    /// <summary>The size of a model file with the other parts of a model in several files; 0: not there.</summary>
    private static long SizeOf(string path)
    {
        var first = new FileInfo(path);
        if (!first.Exists)
        {
            return 0;
        }
        var bytes = first.Length;
        // name-00001-of-00003.gguf
        const string ending = ".gguf";
        const int digits = 5;
        if (path.EndsWith(ending, StringComparison.OrdinalIgnoreCase) && path.Length > ending.Length + digits
            && int.TryParse(path.AsSpan(path.Length - ending.Length - digits, digits), NumberStyles.None, CultureInfo.InvariantCulture, out var parts))
        {
            for (var part = 2; part <= parts; part++)
            {
                if (LlamaModelMemory.PartPath(path, part, parts) is { } next && new FileInfo(next) is { Exists: true } file)
                {
                    bytes += file.Length;
                }
            }
        }
        return bytes;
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
                var free = Stated(candidates);
                IReadOnlyList<LlamaCandidate> ordered;
                lock (_lock)
                {
                    // Taken before the look: what ends from now on wakes this up.
                    changed = _changed.Task;
                    ordered = Order(replica, candidates);
                }
                if (replica.Owner.GpuShortage == LlamaCppGpuShortage.FewerLayers)
                {
                    if (TryTake(replica, ordered, free) is { } whole)
                    {
                        return whole;
                    }
                    lock (_lock)
                    {
                        // Another replica with fewer layers beside one in memory makes nothing faster.
                        if (HasOtherActive(replica) && !ordered.Any(candidate => HasGpuRoom(candidate, free)))
                        {
                            throw new LlamaPoolFullException();
                        }
                    }
                    // The limits of the pool unload whatever the choice is, and what leaves can free the graphics processor.
                    await EvictForAsync(replica, ordered[0], gpu: false);
                    free = Stated(candidates);
                    lock (_lock)
                    {
                        ordered = Reduced(ordered, free);
                    }
                }
                if (TryTake(replica, ordered, free) is { } room)
                {
                    return room;
                }
                foreach (var candidate in ordered)
                {
                    if (await EvictForAsync(replica, candidate, gpu: true))
                    {
                        return Take(replica, candidate);
                    }
                }
                free = Stated(candidates);
                lock (_lock)
                {
                    if (HasOtherActive(replica))
                    {
                        throw new LlamaPoolFullException();
                    }
                    // Without room now: no wait when the application asked not to, or when only kept weights are in the way.
                    var removable = Removable(replica).ToHashSet();
                    if (!replica.Owner.WaitForRoom || !ordered.Any(candidate => CouldFit(replica, candidate, free, removable, gpu: true)))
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

    /// <summary>What the weights of the replica take of the memory of the computer now; 0: not in memory.</summary>
    internal long CountedRamBytes(LlamaReplica replica)
    {
        lock (_lock)
        {
            return RamBytes(replica);
        }
    }

    private static bool InMemory(LlamaReplica replica) => replica.Placed || replica.Model.Status.IsLoaded;

    private static bool HasOtherActive(LlamaReplica replica) => replica.Owner.Members.Any(other => other != replica && other.IsActive);

    /// <summary>Call under the lock.</summary>
    private static long RamBytes(LlamaReplica replica)
    {
        // While it loads, what was given room counts.
        if (replica.Placed)
        {
            return replica.PlannedRamBytes;
        }
        var status = replica.Model.Status;
        return !status.IsLoaded ? 0
            : RamBytes(replica.FileBytes, replica.Memory, status.UsesGpu ? status.Gpu : null, status.GpuLayers, status.ModelLayers);
    }

    /// <summary>
    /// The files of a model less the weights on a graphics processor with memory of its own. Without their sizes, the share of the layers there is
    /// taken off; unknown layers or an unknown graphics processor take nothing off.
    /// </summary>
    private static long RamBytes(long fileBytes, LlamaModelMemory? memory, GpuAdapter? gpu, int gpuLayers, int modelLayers)
    {
        if (gpu is null or { Kind: GpuKind.Integrated } || gpuLayers <= 0)
        {
            return fileBytes;
        }
        var onGpu = memory?.FileBytesOnGpu(gpuLayers)
            ?? (modelLayers > 0 ? (long)((double)fileBytes * Math.Min(gpuLayers, modelLayers) / modelLayers) : 0);
        return Math.Max(0, fileBytes - onGpu);
    }

    private static long RamBytes(LlamaReplica replica, LlamaCandidate candidate) =>
        RamBytes(replica.FileBytes, candidate.Memory, candidate.Target.Gpu, candidate.Layers, candidate.Memory?.Layers ?? 0);

    /// <summary>Call under the lock.</summary>
    private long RamBytesExcept(LlamaReplica? except) =>
        _models.SelectMany(model => model.Members).Where(other => other != except).Sum(RamBytes);

    /// <summary>What the application states as free for the graphics processors of the candidates. It asks outside the lock.</summary>
    private Dictionary<string, long> Stated(IReadOnlyList<LlamaCandidate> candidates)
    {
        var stated = new Dictionary<string, long>(StringComparer.Ordinal);
        if (_freeGpuMemory is { } free)
        {
            foreach (var candidate in candidates)
            {
                if (candidate.Target.Gpu is { } gpu && !stated.ContainsKey(gpu.Id) && free(gpu) is { } bytes)
                {
                    stated[gpu.Id] = Math.Max(0, bytes);
                }
            }
        }
        return stated;
    }

    /// <summary>What a load can take of a graphics processor now; null: not known. Call under the lock.</summary>
    private long? Available(GpuAdapter gpu, Dictionary<string, long> stated)
    {
        // The limits of the model are in the layers of the candidate already. Asked for more than any card has, the answer says what is left also
        // when only a budget is known.
        var available = ComputePlacements.Place([new ComputeDevice(gpu, [])], long.MaxValue, limits: null, _gpuMemory).Devices[0].AvailableBytes;
        if (!stated.TryGetValue(gpu.Id, out var free))
        {
            return available;
        }
        // Loads under way have not taken their memory yet.
        free = Math.Max(0, free - _shares.Where(share => share.GpuId == gpu.Id && share.Replica.Placed).Sum(share => share.Bytes));
        return available is { } allowed ? Math.Min(allowed, free) : free;
    }

    /// <summary>Whether it fits on the graphics processor now. What cannot be said does not hold up a load, as for a model alone. Call under the lock.</summary>
    private bool HasGpuRoom(LlamaCandidate candidate, Dictionary<string, long> stated) =>
        candidate is not { Target.Gpu: { } gpu, Bytes: { } bytes } || !(bytes > Available(gpu, stated));

    /// <summary>
    /// The candidates with only the layers that fit into what is free now, the one with the most first; the processor alone when no graphics
    /// processor takes a layer. Call under the lock.
    /// </summary>
    private IReadOnlyList<LlamaCandidate> Reduced(IReadOnlyList<LlamaCandidate> candidates, Dictionary<string, long> stated)
    {
        LlamaCandidate[] reduced =
        [
            .. candidates.Select(candidate =>
            {
                // Without the sizes of the layers there is nothing to choose.
                if (HasGpuRoom(candidate, stated) || candidate is not { Target.Gpu: { } gpu, Memory: { } memory })
                {
                    return candidate;
                }
                var layers = Math.Min(candidate.Layers, memory.LayersWithin(Available(gpu, stated) ?? 0));
                return layers == 0
                    ? new LlamaCandidate(LlamaTarget.Processor with { MaxLayers = 0 }, null) { Memory = memory }
                    : candidate with { Target = candidate.Target with { MaxLayers = layers }, Bytes = memory.BytesFor(layers), Layers = layers };
            })
            .Where(candidate => HasGpuRoom(candidate, stated)),
        ];
        LlamaCandidate[] onGpu = [.. reduced.Where(candidate => candidate.Target.IsGpu).OrderByDescending(candidate => candidate.Layers)];
        return onGpu.Length > 0 ? onGpu
            : reduced.Length > 0 ? [reduced[0]]
            : [new LlamaCandidate(LlamaTarget.Processor with { MaxLayers = 0 }, null) { Memory = candidates[0].Memory }];
    }

    private LlamaRoom? TryTake(LlamaReplica replica, IReadOnlyList<LlamaCandidate> candidates, Dictionary<string, long> stated)
    {
        LlamaCandidate? fitting;
        lock (_lock)
        {
            fitting = candidates.FirstOrDefault(candidate => Fits(replica, candidate, stated, gpu: true));
        }
        return fitting is null ? null : Take(replica, fitting);
    }

    /// <summary>Whether a load fits as things are. Call under the lock.</summary>
    private bool Fits(LlamaReplica replica, LlamaCandidate candidate, Dictionary<string, long> stated, bool gpu) =>
        CouldFit(replica, candidate, stated, [], gpu);

    /// <summary>Whether a load would fit without the weights of these replicas. Call under the lock.</summary>
    /// <param name="replica">The one that loads.</param>
    /// <param name="candidate">Where to.</param>
    /// <param name="stated">See <see cref="Stated"/>.</param>
    /// <param name="gone">The replicas to leave out.</param>
    /// <param name="gpu">False: only the limits of the pool are asked about.</param>
    private bool CouldFit(LlamaReplica replica, LlamaCandidate candidate, Dictionary<string, long> stated, HashSet<LlamaReplica> gone, bool gpu)
    {
        var limits = _limits;
        if (limits.MaxModels is { } models && !replica.Owner.Members.Any(other => other != replica && InMemory(other))
            && _models.Count(model => model != replica.Owner && model.Members.Any(other => InMemory(other) && !gone.Contains(other))) >= models)
        {
            return false;
        }
        if (limits.MaxLoadedBytes is { } cap && RamBytesExcept(replica) - gone.Sum(RamBytes) + RamBytes(replica, candidate) > cap)
        {
            return false;
        }
        if (!gpu || candidate is not { Target.Gpu: { } card, Bytes: { } bytes } || Available(card, stated) is not { } available)
        {
            return true;
        }
        var freed = _shares.Where(share => share.GpuId == card.Id && gone.Contains(share.Replica)).Sum(share => share.Bytes);
        return bytes <= available + freed;
    }

    /// <summary>The weights that could be unloaded for a load: in memory, unused, and of another model that is not kept. Call under the lock.</summary>
    private IEnumerable<LlamaReplica> Evictable(LlamaReplica? replica) =>
        _models.Where(model => model != replica?.Owner && !model.Keep).SelectMany(model => model.Members)
            .Where(other => other.Users == 0 && !other.Placed && other.Model.Status.IsLoaded);

    /// <summary>
    /// The weights a load could wait for: all that are not kept. Its own do not count: they are given up, and their last answers cannot end before
    /// this load does. Call under the lock.
    /// </summary>
    private IEnumerable<LlamaReplica> Removable(LlamaReplica replica) =>
        _models.Where(model => !model.Keep).SelectMany(model => model.Members).Where(other => other != replica);

    /// <summary>
    /// The idle weights to unload next, or null when nothing more is needed or nothing helps. First a whole model for the number of models, the one
    /// used longest ago, then weights for the memory of the computer, then for the graphics processor. Call under the lock.
    /// </summary>
    /// <param name="replica">The one that loads; null: only the limits of the pool are to hold again.</param>
    /// <param name="candidate">Where it loads; null with <paramref name="replica"/>.</param>
    /// <param name="stated">See <see cref="Stated"/>; null: the graphics processor is not asked about.</param>
    /// <param name="skipped">Those that could not be unloaded.</param>
    private LlamaReplica? NextVictim(LlamaReplica? replica, LlamaCandidate? candidate, Dictionary<string, long>? stated, HashSet<LlamaReplica> skipped)
    {
        var limits = _limits;
        LlamaReplica[] idle = [.. Evictable(replica).Where(other => !skipped.Contains(other)).OrderBy(other => other.LastUse)];
        if (limits.MaxModels is { } models && (replica is null || !replica.Owner.Members.Any(other => other != replica && InMemory(other))))
        {
            var others = _models.Count(model => model != replica?.Owner && model.Members.Any(InMemory));
            if (others + (replica is null ? 0 : 1) > models)
            {
                // Only a model whose weights can all go gives its place back.
                var victim = idle.GroupBy(other => other.Owner)
                    .Where(group => group.Count() == group.Key.Members.Count(InMemory))
                    .OrderBy(group => group.Max(other => other.LastUse))
                    .FirstOrDefault()?.First();
                // For new limits the memory can still be freed.
                if (victim is not null || replica is not null)
                {
                    return victim;
                }
            }
        }
        if (limits.MaxLoadedBytes is { } cap
            && RamBytesExcept(replica) + (replica is null ? 0 : RamBytes(replica, candidate!)) > cap)
        {
            return idle.FirstOrDefault(other => RamBytes(other) > 0);
        }
        if (stated is not null && candidate is not null && !HasGpuRoom(candidate, stated))
        {
            return idle.FirstOrDefault(other => _shares.Any(share => share.Replica == other && share.GpuId == candidate.Target.Gpu!.Id));
        }
        return null;
    }

    /// <summary>Unloads idle weights of other models, the ones used longest ago first, but only when that makes enough room. Call under the placing gate.</summary>
    /// <returns>Whether the load fits now.</returns>
    private async Task<bool> EvictForAsync(LlamaReplica replica, LlamaCandidate candidate, bool gpu)
    {
        var skipped = new HashSet<LlamaReplica>();
        var stated = Stated([candidate]);
        lock (_lock)
        {
            if (!CouldFit(replica, candidate, stated, [.. Evictable(replica)], gpu))
            {
                return false;
            }
        }
        while (true)
        {
            stated = Stated([candidate]);
            LlamaReplica? victim;
            lock (_lock)
            {
                if (Fits(replica, candidate, stated, gpu))
                {
                    return true;
                }
                victim = NextVictim(replica, candidate, gpu ? stated : null, skipped);
            }
            if (victim is null)
            {
                return false;
            }
            // Releasing the memory blocks. An answer that began meanwhile keeps its weights.
            if (!await EvictAsync(victim, replica))
            {
                skipped.Add(victim);
            }
        }
    }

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

    private LlamaRoom Take(LlamaReplica replica, LlamaCandidate candidate)
    {
        lock (_lock)
        {
            replica.Placed = true;
            replica.Memory = candidate.Memory;
            replica.PlannedRamBytes = RamBytes(replica, candidate);
        }
        return new LlamaRoom(candidate.Target, candidate is { Target.Gpu: { } gpu, Bytes: { } bytes } ? Count(replica, gpu, bytes) : null);
    }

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

    /// <summary>What the load with room is expected to take of the memory of the computer. Guarded by the lock of the pool.</summary>
    public long PlannedRamBytes { get; set; }

    /// <summary>The sizes of the layers, from the last load with room; null: not known. Guarded by the lock of the pool.</summary>
    public LlamaModelMemory? Memory { get; set; }

    /// <summary>The number of its last use, counted over the pool; 0: never.</summary>
    public long LastUse { get; set; }

    /// <summary>In memory, or on the way there.</summary>
    public bool IsActive => Users > 0 || Model.Status.IsLoaded;

    public void Changed() => pool.Changed(this);

    public Task<LlamaRoom?> PlaceAsync(IReadOnlyList<LlamaCandidate> candidates, CancellationToken cancellationToken) =>
        pool.PlaceAsync(this, candidates, cancellationToken);

    public IDisposable Count(GpuAdapter gpu, long bytes) => pool.Count(this, gpu, bytes);
}
