// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Events;
using ContextIndex.Engine.Resources;

namespace ContextIndex.Engine.Embeddings.Onnx;

/// <summary>The provider as the source of device pools: <see cref="OnnxEmbeddingPool"/>.</summary>
public sealed partial class OnnxEmbeddingProvider
{
    /// <summary>The pools an application has open; guarded by <see cref="_gate"/>.</summary>
    private readonly List<OnnxEmbeddingPool> _openPools = [];

    /// <summary>The devices of the last pool, for the next one; guarded by <see cref="_gate"/>.</summary>
    private KeptPool? _kept;

    internal TimeProvider Time => _options.TimeProvider;

    /// <summary>How often a pool looks for changed limits. Null: they never change.</summary>
    internal TimeSpan? LimitCheck => _options.Budget is UnlimitedResourceBudget ? null : _options.PoolLimitCheck;

    /// <summary>
    /// The devices of <see cref="OnnxEmbeddingOptions.Devices"/> or <see cref="ChangeDevices"/>, in their order. Opens none and reads no model file. A
    /// device has a <see cref="EmbeddingPoolDevice.Problem"/> when it was lost and is not tried again (<see cref="EmbeddingDeviceLoss.UseNextDevice"/>
    /// or <see cref="EmbeddingDeviceLoss.UseCpuAtOnce"/>), or when its fixed shapes are too short for the model. One that the
    /// <see cref="OnnxEmbeddingOptions.Budget"/> forbids now has none: a pool
    /// opens it when it is allowed. The speed is that of <see cref="OnnxEmbeddingOptions.SpeedSamples"/>, for the number of parallel inferences the
    /// device has now, or else the newest one.
    /// </summary>
    /// <exception cref="ObjectDisposedException">The provider was disposed.</exception>
    public async ValueTask<IReadOnlyList<EmbeddingPoolDevice>> ListPoolDevicesAsync(CancellationToken cancellationToken = default)
    {
        DeviceChoice chosen;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            chosen = _chosen;
        }
        IReadOnlyList<SpeedMeasurement> speeds = [];
        try
        {
            speeds = _options.SpeedSamples is { } store ? await store.ReadAsync(cancellationToken) : [];
        }
        catch (Exception)
        {
            // Measurements are an extra: without them the scheduler decides with less.
            cancellationToken.ThrowIfCancellationRequested();
        }
        return
        [
            .. chosen.Modules.DistinctBy(module => module.DeviceId, StringComparer.Ordinal).Select(module =>
                new EmbeddingPoolDevice(module.DeviceId, InfoOf(module))
                {
                    Problem = ProblemOf(module, chosen), PassagesPerSecond = SpeedOf(module, speeds),
                }),
        ];
    }

    /// <summary>
    /// Opens devices of <see cref="ListPoolDevicesAsync"/> for an index run, each with its own copy of the model. They are opened one after the other in
    /// the given order, and the call returns when the first one works: put a device that needs long to open at the end.
    /// <list type="bullet">
    /// <item><b>Checks.</b> Every device is checked as at any load: against <see cref="OnnxEmbeddingOptions.ProbeVectors"/>, with
    /// <see cref="OnnxEmbeddingOptions.DeviceVectors"/>, and against the first device of the pool (cosine 0.999). One that deviates never works beside
    /// one that fits; alone it does only with <see cref="DeviceVectorDecision.UseAndMark"/>.</item>
    /// <item><b>Sessions.</b> The pool and the provider share the session of a device both use. After the run the provider keeps the devices for the next pool
    /// until <see cref="OnnxEmbeddingOptions.UnloadAfter"/>, <see cref="Unload"/> or <see cref="ChangeDevices"/>.</item>
    /// <item><b>A lost device</b> leaves the pool and frees its sessions, whatever <see cref="OnnxEmbeddingOptions.DeviceLoss"/> says, and the
    /// provider loads the model again if it used the device too. The option decides whether the next pool tries the device again. The processor cannot be
    /// lost.</item>
    /// <item><b>Limits.</b> A device whose kind <see cref="OnnxEmbeddingOptions.Budget"/> forbids during the run finishes its batches and is closed; it is
    /// opened again when it is allowed. While only forbidden devices are left, the processor stands in for them, also when it is not one of
    /// <paramref name="devices"/>.</item>
    /// <item><b>Memory.</b> <see cref="OnnxEmbeddingOptions.MemoryBudgetBytes"/> holds for all devices together, and not for the copies of the model.</item>
    /// </list>
    /// </summary>
    /// <param name="devices">At least one. Of two entries with the same id the first one counts. An unknown id is a device that failed.</param>
    /// <param name="cancellationToken">Stops the opening. It has no effect on the pool that was returned.</param>
    /// <exception cref="ArgumentException">There is no device, one is null, or its number of batches is below 1.</exception>
    /// <exception cref="EmbeddingException">No device works, with the codes of a load; or none of the ids is known
    /// (<see cref="EngineMessageCodes.EmbeddingDeviceUnavailable"/>).</exception>
    /// <exception cref="ObjectDisposedException">The provider was disposed.</exception>
    public async ValueTask<IEmbeddingPool> OpenPoolAsync(IReadOnlyList<EmbeddingPoolDeviceUse> devices, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(devices);
        EmbeddingPoolDeviceUse[] uses = [.. devices];
        if (uses.Length == 0 || uses.Any(use => use is null || string.IsNullOrEmpty(use.DeviceId) || use.ParallelBatches < 1))
        {
            throw new ArgumentException("A pool needs at least one device, each with an id and with at least one batch at a time.", nameof(devices));
        }
        uses = [.. uses.DistinctBy(use => use.DeviceId, StringComparer.Ordinal)];
        cancellationToken.ThrowIfCancellationRequested();
        while (true)
        {
            DeviceChoice chosen;
            OnnxEmbeddingPool pool;
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                chosen = _chosen;
                pool = new OnnxEmbeddingPool(this, chosen, uses, _kept);
                _kept = null;
                _openPools.Add(pool);
            }
            try
            {
                await pool.StartAsync(cancellationToken);
                return pool;
            }
            catch (Exception)
            {
                lock (_gate)
                {
                    // A device can have opened at the moment of the cancellation: nobody has asked for it any more.
                    pool.Retire();
                }
                await pool.DisposeAsync();
                cancellationToken.ThrowIfCancellationRequested();
                if (!chosen.Replaced.IsCancellationRequested)
                {
                    throw;
                }
                // The application changed the devices meanwhile: the new ones may have the same ids.
            }
        }
    }

    internal AllowedDevices AllowedNow() => AllowedDevices.By(_options.Budget.GetLimits(WorkKind.Embedding));

    /// <summary>What the device says about itself; <c>cpu</c> without a kind is the processor.</summary>
    internal static EmbeddingDeviceInfo InfoOf(IExecutionProviderModule module) => module.Info with { Kind = DeviceChoice.KindOf(module) };

    /// <summary>Opens devices for a pool, one after the other. Throws when none of them works.</summary>
    internal async Task LoadForPoolAsync(DeviceChoice chosen, PoolLoad load, CancellationToken cancellationToken)
    {
        var started = Time.GetTimestamp();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, chosen.Replaced);
        Exception? failure = null;
        if (load.IsFirst)
        {
            // Told to the load itself, so that it can report before it lets a waiter see the round as settled: otherwise an
            // event that follows at once, such as a health check of the device that just joined, could be recorded before this one.
            load.Report = devices => PublishLoad(started, devices, null);
        }
        try
        {
            await Task.Run(() => LoadModelAsync(chosen, default, load, stop.Token), stop.Token);
        }
        catch (Exception exception)
        {
            failure = exception;
            throw;
        }
        finally
        {
            if (load.IsFirst && !load.Reported)
            {
                // Once a device works the model is loaded, also when the run ended before the others were there. When a device
                // joined, load.Report has already reported it, before the round could settle.
                PublishLoad(started, load.Devices, load.Joined > 0 ? null : failure);
            }
        }
    }

    /// <summary>Whether a device that was kept still computes. Its driver can have been reset since the last run.</summary>
    internal async Task<bool> StillWorksAsync(LoadedModel model, CancellationToken cancellationToken)
    {
        if (DeviceChoice.IsProcessor(model.Devices[0].Module) || model.ShortestProbe is not { Length: > 0 } probe)
        {
            return true;
        }
        var budget = new CallBudget(1, Memory.Budget, Background: false, Pauses: false, Pool: null);
        return (await Task.Run(() => InferAsync(model.Devices[0], [probe], probe.Length, budget, cancellationToken), cancellationToken)).Failure is null;
    }

    /// <summary>
    /// Computes passages on the one device of <paramref name="model"/>, which the caller has entered. Null: the device was lost, and nothing is left of the
    /// call.
    /// </summary>
    internal async Task<(IReadOnlyList<EmbeddingResult>? Results, bool WasPaused)> EmbedForPoolAsync(
        LoadedModel model, IReadOnlyList<string> texts, MemoryGate threads, CancellationToken cancellationToken)
    {
        var limits = _options.Budget.GetLimits(WorkKind.Embedding);
        var work = new PoolWork(threads, limits.MaxThreads ?? int.MaxValue);
        var call = new Call(EmbeddingPurpose.Passage, limits, new int[]?[texts.Count], new EmbeddingResult[texts.Count], work);
        var unfinished = await Task.Run(
            () =>
            {
                Encode(model.Tokenizer, texts, call, cancellationToken);
                return ComputeAsync(model, [.. Enumerable.Range(0, texts.Count).Where(i => call.Encoded[i] is not null)], call, cancellationToken);
            },
            cancellationToken);
        return (unfinished.Length > 0 ? null : call.Results, work.IsPaused);
    }

    /// <summary>One more call uses the device of a pool. False: it was closed.</summary>
    internal bool TryEnter(LoadedModel model)
    {
        lock (_gate)
        {
            if (model.Retired)
            {
                return false;
            }
            model.Users++;
            return true;
        }
    }

    internal void Leave(LoadedModel model) => Release(model);

    /// <summary>The pool gives the device up; it is freed when its last call ends.</summary>
    internal void Close(LoadedModel model)
    {
        lock (_gate)
        {
            if (!model.Retired)
            {
                Retire(model);
            }
        }
    }

    internal ValueTask RecordPoolSpeedAsync(LoadedModel model, long passages, long tokens, TimeSpan busy) =>
        _options.SpeedSamples is not { } store || passages < MinSampledTexts || busy <= TimeSpan.Zero
            ? ValueTask.CompletedTask
            : IgnoreStoreFailureAsync(() => store.RecordAsync(new SpeedSample(
                _model.Id, model.Devices[0].Module.DeviceId, model.Slots, (int)Math.Min(passages, int.MaxValue), tokens, busy)));

    /// <summary>Takes the devices of a pool back when it ends. They are kept for the next one, or closed.</summary>
    /// <param name="pool">The pool.</param>
    /// <param name="rest">Its devices; null: they are not to be kept.</param>
    /// <param name="models">The devices it still has.</param>
    /// <param name="wasReported">Its load was published, so the end of it is too.</param>
    /// <param name="lostDevice">A device of it was lost.</param>
    internal void TakeBack(OnnxEmbeddingPool pool, KeptPool? rest, IReadOnlyList<LoadedModel> models, bool wasReported, bool lostDevice)
    {
        KeptPool? replaced = null;
        ModelUnloadReason reason;
        lock (_gate)
        {
            _openPools.Remove(pool);
            reason = _disposed ? ModelUnloadReason.Disposed : lostDevice ? ModelUnloadReason.DeviceLost : ModelUnloadReason.Requested;
            _lastUsed = Time.GetTimestamp();
            if (rest is not null && !_disposed && !pool.IsRetired && ReferenceEquals(rest.Choice, _chosen))
            {
                (replaced, _kept) = (_kept, rest);
                Discard(replaced);
                wasReported = replaced is { WasReported: true };
            }
            else
            {
                foreach (var model in models)
                {
                    if (!model.Retired)
                    {
                        Retire(model);
                    }
                }
            }
            if (_openPools.Count == 0 && !_disposed && (_kept is not null || _loaded is not null) && _options.UnloadAfter is { } idle)
            {
                _idleTimer!.Change(idle, Timeout.InfiniteTimeSpan);
            }
        }
        PublishUnloaded(wasReported, reason);
    }

    /// <summary>Closes the kept devices, and open pools are not kept at their end. Returns whether an unload is to be reported. Call under the lock.</summary>
    private bool RetirePools()
    {
        foreach (var pool in _openPools)
        {
            pool.Retire();
        }
        var kept = _kept;
        _kept = null;
        Discard(kept);
        return kept is { WasReported: true };
    }

    /// <summary>Call under the lock.</summary>
    private static void Discard(KeptPool? kept)
    {
        foreach (var (_, model) in kept?.Models ?? [])
        {
            Retire(model);
        }
    }

    /// <summary>
    /// A pool has lost a device. When the provider works with the same sessions, they are of no use to it either: it loads the model again at the
    /// next call. Call under the lock. Returns whether that is so.
    /// </summary>
    private bool LoseShared(LoadedModel lost)
    {
        foreach (var session in lost.Sessions)
        {
            lost.Choice.Sessions.Drop(session);
        }
        if (_loaded is not { } loaded || !loaded.Sessions.Intersect(lost.Sessions).Any())
        {
            return false;
        }
        var id = lost.Devices[0].Module.DeviceId;
        Volatile.Write(ref _devices, Array.AsReadOnly(_devices.Select(status => status.DeviceId == id
            ? status with { State = EmbeddingDeviceState.Lost, Error = EngineMessageCodes.EmbeddingDeviceLost }
            : status).ToArray()));
        return Detach();
    }

    private EngineMessage? ProblemOf(IExecutionProviderModule module, DeviceChoice chosen)
    {
        if (chosen.Lost?.StatusOf(module) is not null)
        {
            return new EngineMessage(EngineMessageCodes.EmbeddingDeviceLost);
        }
        try
        {
            _ = FixedShapes.Of(module, _model);
            return null;
        }
        catch (Exception exception) when (exception is EmbeddingException or ArgumentException)
        {
            return Unusable(exception).EngineMessage;
        }
    }

    private double? SpeedOf(IExecutionProviderModule module, IReadOnlyList<SpeedMeasurement> speeds)
    {
        var slots = module.Tuning?.ParallelBatches ?? (module.UsesBatches ? _options.BatchesPerDevice : _options.Parallelism);
        return speeds.Where(speed => speed.ModelId == _model.Id && speed.DeviceId == module.DeviceId && speed.ChunksPerSecond > 0)
            .OrderByDescending(speed => speed.Threads == slots).ThenByDescending(speed => speed.UpdatedAt)
            .Select(speed => (double?)speed.ChunksPerSecond).FirstOrDefault();
    }

    /// <summary>What one call of a pool has in common with the others.</summary>
    /// <param name="threads">One place per inference of the whole pool.</param>
    /// <param name="limit">The most inferences at the same time.</param>
    private sealed class PoolWork(MemoryGate threads, long limit)
    {
        private volatile bool _isPaused;

        /// <summary>The host paused embedding during the call, so its time says nothing about the device.</summary>
        public bool IsPaused => _isPaused;

        public void WasPaused() => _isPaused = true;

        public ValueTask<IDisposable> EnterAsync(CancellationToken cancellationToken) => threads.EnterAsync(1, limit, cancellationToken);
    }
}
