// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Resources;

namespace ContextIndex.Engine.Embeddings.Onnx;

/// <summary>The devices of a pool that ended, for the next one.</summary>
/// <param name="Choice">The devices of the provider they belong to.</param>
/// <param name="Models">The devices that work, with what they were opened for.</param>
/// <param name="Refused">The devices that failed or do not fit. They are not tried again before the model was unloaded.</param>
/// <param name="Reference">The vectors every further device is compared with; null: the device that works deviates from the stored ones.</param>
/// <param name="Holder">The one the sessions are registered for.</param>
/// <param name="WasReported">The load was published.</param>
internal sealed record KeptPool(
    DeviceChoice Choice, IReadOnlyList<(EmbeddingPoolDeviceUse Use, LoadedModel Model)> Models,
    IReadOnlyList<(EmbeddingPoolDeviceUse Use, EmbeddingDeviceStatus Status)> Refused, float[]?[]? Reference, SessionHolder Holder, bool WasReported);

/// <summary>One round of opening devices for a pool.</summary>
internal sealed class PoolLoad(
    SessionHolder holder, IReadOnlyList<IExecutionProviderModule> modules, IReadOnlyDictionary<string, int?> parallelBatches, float[]?[]? reference,
    Action<LoadedModel, float[]?[]?> join, Action<IReadOnlyList<EmbeddingDeviceStatus>> tried)
{
    private readonly List<PooledDevice> _devices = [];

    public SessionHolder Holder => holder;

    /// <summary>The devices to open. None of them is lost.</summary>
    public IReadOnlyList<IExecutionProviderModule> Modules => modules;

    /// <summary>The vectors of the first device of the pool; null: there is none yet.</summary>
    public float[]?[]? Reference => reference;

    /// <summary>The pool was opened just now, so this is a load like that of the provider and is reported as one.</summary>
    public bool IsFirst { get; init; }

    /// <summary>The devices of this round that work.</summary>
    public IReadOnlyList<PooledDevice> Devices => _devices;

    public int Joined => _devices.Count;

    /// <summary>Reports the load of the devices given to it; set by <see cref="OnnxEmbeddingProvider.LoadForPoolAsync"/> for a load that is
    /// <see cref="IsFirst"/>, null for any other. See <see cref="ReportBeforeJoin"/>.</summary>
    public Action<IReadOnlyList<PooledDevice>>? Report { get; set; }

    /// <summary>Whether <see cref="Report"/> has already run.</summary>
    public bool Reported { get; private set; }

    public int? ParallelBatches(IExecutionProviderModule module) => parallelBatches.GetValueOrDefault(module.DeviceId);

    /// <summary>
    /// Reports the load with <paramref name="model"/> counted among its devices, before <see cref="Join"/> of the device that will not let
    /// another one join this round any more: told so by the caller, which alone knows whether a further device of <see cref="Modules"/> could
    /// still be tried. Without this, the pool could tell a waiter the round had settled before the load was reported at all, and an event that
    /// follows at once on the device that just joined, such as a health check, would then be recorded before it.
    /// </summary>
    public void ReportBeforeJoin(LoadedModel model)
    {
        if (Report is { } report && !Reported)
        {
            Reported = true;
            report([.. _devices, model.Devices[0]]);
        }
    }

    /// <summary>Gives a device to the pool, with the reference for the ones after it.</summary>
    public void Join(LoadedModel model, float[]?[]? pooledReference)
    {
        _devices.Add(model.Devices[0]);
        join(model, pooledReference);
    }

    /// <summary>
    /// What became of the devices so far, without those that joined: they compute already, so the pool can know more about them than this load.
    /// One that was lost meanwhile would be active again, and be opened a second time.
    /// </summary>
    public void Tried(IReadOnlyList<EmbeddingDeviceStatus> statuses) =>
        tried([.. statuses.Where(status => !_devices.Exists(device => device.Module.DeviceId == status.DeviceId))]);
}

/// <summary>
/// Devices of an <see cref="OnnxEmbeddingProvider"/> that work on one index run. One task (<see cref="SuperviseAsync"/>) opens and closes them: it opens
/// what the plan asked for, one device after the other, and then follows the limits of the resource budget. Each device is a
/// <see cref="LoadedModel"/> of its own. When the pool closes it, its last running call frees it.
/// </summary>
internal sealed class OnnxEmbeddingPool : IEmbeddingPool
{
    private readonly OnnxEmbeddingProvider _provider;
    private readonly DeviceChoice _choice;
    private readonly SessionHolder _holder;
    private readonly (EmbeddingPoolDeviceUse Use, IExecutionProviderModule? Module)[] _uses;
    private readonly IExecutionProviderModule _processor;
    private readonly CancellationTokenSource _stop = new();
    private readonly TaskCompletionSource _first = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>One place per inference on all devices, for <see cref="ResourceLimits.MaxThreads"/>.</summary>
    private readonly MemoryGate _threads = new(int.MaxValue);
    private Task _supervisor = Task.CompletedTask;

    // Guards the fields below. Never held while the provider is asked for something that takes its own lock.
    private readonly Lock _gate = new();
    private readonly List<OnnxPoolExecutor> _members = [];

    /// <summary>Devices that worked and were closed for a limit.</summary>
    private readonly List<OnnxPoolExecutor> _closed = [];
    private readonly Dictionary<string, EmbeddingDeviceStatus> _statuses = new(StringComparer.Ordinal);
    private TaskCompletionSource _changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private float[]?[]? _reference;
    private Exception? _failure;
    private bool _isChanged;
    private bool _isOpening = true;
    private bool _followsLimits;
    private bool _wasReported;
    private bool _hasLost;
    private bool _hasFailed;
    private bool _isDisposed;

    public OnnxEmbeddingPool(OnnxEmbeddingProvider provider, DeviceChoice choice, IReadOnlyList<EmbeddingPoolDeviceUse> uses, KeptPool? kept)
    {
        _provider = provider;
        _choice = choice;
        _uses =
        [
            .. uses.Select(use => (use, (IExecutionProviderModule?)choice.Modules.FirstOrDefault(module => module.DeviceId == use.DeviceId))),
        ];
        _processor = choice.Modules.FirstOrDefault(DeviceChoice.IsProcessor) ?? ExecutionProviders.Cpu;
        _holder = kept?.Holder ?? new SessionHolder(isPool: true);
        _wasReported = kept is { WasReported: true };
        _followsLimits = provider.LimitCheck is not null;
        foreach (var (use, module) in _uses)
        {
            if (module is null)
            {
                _statuses[use.DeviceId] = Failed(use.DeviceId, EngineMessageCodes.EmbeddingDeviceUnavailable);
            }
            else if (choice.Lost?.StatusOf(module) is { } lost)
            {
                _statuses[use.DeviceId] = lost;
            }
            else if (kept?.Refused.FirstOrDefault(device => device.Use == use).Status is { } refused)
            {
                _statuses[use.DeviceId] = refused;
            }
        }
        // Called under the lock of the provider, so nobody else can take or free them meanwhile.
        foreach (var (use, model) in kept?.Models ?? [])
        {
            if (Array.Exists(_uses, wanted => wanted.Use == use))
            {
                _members.Add(new OnnxPoolExecutor(this, model, use));
                _statuses[use.DeviceId] = model.Statuses[0];
                _reference = kept!.Reference;
            }
            else
            {
                Unneeded.Add(model);
            }
        }
    }

    /// <summary>The application unloaded the model or changed the devices: the pool is not kept at its end. Set under the lock of the provider.</summary>
    public bool IsRetired => _holder.IsRetired;

    /// <summary>The inferences of all devices together.</summary>
    internal MemoryGate Threads => _threads;

    /// <summary>Kept devices the new plan does not name.</summary>
    private List<LoadedModel> Unneeded { get; } = [];

    public IReadOnlyList<IEmbeddingExecutor> Executors
    {
        get
        {
            lock (_gate)
            {
                return [.. _members];
            }
        }
    }

    public IReadOnlyList<EmbeddingDeviceStatus> Devices
    {
        get
        {
            lock (_gate)
            {
                return
                [
                    .. _uses.Select(use => use.Use.DeviceId).Append(_processor.DeviceId).Distinct(StringComparer.Ordinal)
                        .Where(_statuses.ContainsKey).Select(id => _statuses[id]),
                ];
            }
        }
    }

    /// <summary>Starts to open the devices, and returns when the first one works.</summary>
    /// <exception cref="EmbeddingException">None works.</exception>
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        Unneeded.ForEach(_provider.Close);
        foreach (var member in _members.ToArray())
        {
            if (!await _provider.StillWorksAsync(member.Model, cancellationToken))
            {
                // It is opened again like a device that was never there.
                foreach (var session in member.Model.Sessions)
                {
                    _choice.Sessions.Drop(session);
                }
                Remove(member);
                lock (_gate)
                {
                    _statuses.Remove(member.DeviceId);
                }
            }
        }
        if (_members.Count > 0)
        {
            _first.SetResult();
        }
        _supervisor = Task.Run(SuperviseAsync, CancellationToken.None);
        await _first.Task.WaitAsync(cancellationToken);
        lock (_gate)
        {
            _isChanged = false;
        }
    }

    public async ValueTask<bool> WaitForChangeAsync(CancellationToken cancellationToken = default)
    {
        while (true)
        {
            Task changed;
            lock (_gate)
            {
                if (_isChanged || !CanChange)
                {
                    _isChanged = false;
                    return CanChange;
                }
                changed = _changed.Task;
            }
            await changed.WaitAsync(cancellationToken);
        }
    }

    /// <summary>Not kept at its end. Call under the lock of the provider.</summary>
    public void Retire() => _holder.IsRetired = true;

    public async ValueTask DisposeAsync()
    {
        lock (_gate)
        {
            if (_isDisposed)
            {
                return;
            }
            _isDisposed = true;
        }
        await _stop.CancelAsync().ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        // A device that is being opened at this moment is not left behind.
        await _supervisor.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);

        OnnxPoolExecutor[] members;
        KeptPool? rest = null;
        lock (_gate)
        {
            members = [.. _members];
            _members.Clear();
            var planned = members.Where(member => member.Use is not null).ToArray();
            if (planned.Length > 0 && !_hasLost && !_hasFailed)
            {
                rest = new KeptPool(
                    _choice, [.. planned.Select(member => (member.Use!, member.Model))],
                    [
                        .. _uses.Where(use => use.Module is not null && IsRefused(use.Use.DeviceId)).Select(use => (use.Use, _statuses[use.Use.DeviceId])),
                    ],
                    _reference, _holder, _wasReported);
            }
            Signal();
        }
        foreach (var member in members.Where(member => member.Use is null))
        {
            _provider.Close(member.Model);
        }
        _provider.TakeBack(this, rest, [.. members.Select(member => member.Model)], _wasReported, _hasLost);
        _stop.Dispose();
        foreach (var member in members.Concat(_closed))
        {
            await member.RecordSpeedAsync(_provider);
        }
    }

    /// <summary>Whether the limits of the budget allow this device now. They are read at every call.</summary>
    internal bool IsAllowed(OnnxPoolExecutor member) =>
        DeviceChoice.IsAllowed(member.Info.Kind, member.Info.GpuId, _provider.LimitCheck is null ? new AllowedDevices(true, true) : _provider.AllowedNow());

    internal async ValueTask<IReadOnlyList<EmbeddingResult>> EmbedAsync(
        OnnxPoolExecutor member, IReadOnlyList<string> texts, CancellationToken cancellationToken)
    {
        while (!_provider.TryEnter(member.Model))
        {
            // Closed between the choice of the device and this call. When a limit was the reason, another device computes the texts: an error
            // would keep the device out of the run also after it is allowed again.
            Task? changed = null;
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_isDisposed, this);
                if (_statuses.GetValueOrDefault(member.DeviceId) is { State: EmbeddingDeviceState.Lost } || (_members.Count == 0 && !CanChange))
                {
                    throw new EmbeddingException(new EngineMessage(EngineMessageCodes.EmbeddingDeviceLost));
                }
                if (_members.Count > 0)
                {
                    member = _members[0];
                }
                else
                {
                    changed = _changed.Task;
                }
            }
            if (changed is not null)
            {
                await changed.WaitAsync(cancellationToken);
            }
        }
        try
        {
            member.Begin(_provider.Time);
            IReadOnlyList<EmbeddingResult>? results = null;
            var wasPaused = false;
            try
            {
                (results, wasPaused) = await _provider.EmbedForPoolAsync(member.Model, texts, _threads, cancellationToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                lock (_gate)
                {
                    _hasFailed = true;
                }
                throw;
            }
            finally
            {
                member.End(_provider.Time, results, wasPaused);
            }
            if (member.Model.Devices[0].Health.Removed)
            {
                Lose(member);
            }
            return results ?? throw new EmbeddingException(new EngineMessage(EngineMessageCodes.EmbeddingDeviceLost));
        }
        finally
        {
            _provider.Leave(member.Model);
        }
    }

    /// <summary>A device can still join, or be closed by a limit. Call under the lock.</summary>
    private bool CanChange => !_isDisposed && (_isOpening || _followsLimits && Array.Exists(
        _uses, use => use.Module is { } module && !DeviceChoice.IsProcessor(module) && !IsRefused(use.Use.DeviceId)));

    /// <summary>The device failed, does not fit or was lost: it does not come back into this pool. Call under the lock.</summary>
    private bool IsRefused(string deviceId) => _statuses.GetValueOrDefault(deviceId) is { State: not EmbeddingDeviceState.Active };

    /// <summary>Call under the lock.</summary>
    private void Signal()
    {
        _isChanged = true;
        _changed.TrySetResult();
        _changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private static EmbeddingDeviceStatus Failed(string deviceId, string error) => new(deviceId, EmbeddingDeviceState.Failed) { Error = error };

    /// <summary>Takes a device out of the pool. Calls that run on it finish, and the last one frees it.</summary>
    private void Remove(OnnxPoolExecutor member, bool isClosed = false)
    {
        lock (_gate)
        {
            if (!_members.Remove(member))
            {
                return;
            }
            if (isClosed)
            {
                _closed.Add(member);
            }
            Signal();
        }
        _provider.Close(member.Model);
    }

    private void Lose(OnnxPoolExecutor member)
    {
        lock (_gate)
        {
            _hasLost = true;
            _statuses[member.DeviceId] = member.Model.Statuses[0];
        }
        Remove(member);
    }

    private async Task SuperviseAsync()
    {
        try
        {
            while (true)
            {
                _stop.Token.ThrowIfCancellationRequested();
                _choice.Replaced.ThrowIfCancellationRequested();
                var allowed = _provider.AllowedNow();
                CloseForbidden(allowed);
                if (Missing(allowed) is { Length: > 0 } missing)
                {
                    await OpenAsync(missing);
                    continue;
                }
                if (SetOpen() is { } failure)
                {
                    throw failure;
                }
                if (_provider.LimitCheck is not { } interval || !MayChange())
                {
                    return;
                }
                await Task.Delay(interval, _provider.Time, _stop.Token);
            }
        }
        catch (Exception exception)
        {
            // The run ended, the devices were changed, or none works. A pool that has devices goes on with them.
            lock (_gate)
            {
                _isOpening = false;
                _followsLimits = false;
                Signal();
            }
            _first.TrySetException(exception);
            // Seen here when nobody waits for it any more.
            _ = _first.Task.Exception;
        }
    }

    private void CloseForbidden(AllowedDevices allowed)
    {
        foreach (var member in Members())
        {
            if (!DeviceChoice.IsAllowed(member.Info.Kind, member.Info.GpuId, allowed))
            {
                Remove(member, isClosed: true);
            }
        }
    }

    private OnnxPoolExecutor[] Members()
    {
        lock (_gate)
        {
            return [.. _members];
        }
    }

    /// <summary>
    /// The devices to open now: those of the plan that are allowed and not there or, when only forbidden ones are left, the processor in their place.
    /// </summary>
    private IExecutionProviderModule[] Missing(AllowedDevices allowed)
    {
        lock (_gate)
        {
            var open = _uses.Where(use => use.Module is not null && !IsRefused(use.Use.DeviceId)).Select(use => use.Module!).ToArray();
            if (Array.FindAll(open, module => DeviceChoice.IsAllowed(DeviceChoice.KindOf(module), module.Info.GpuId, allowed)) is { Length: > 0 } usable)
            {
                return Array.FindAll(usable, module => !_members.Exists(member => member.DeviceId == module.DeviceId));
            }
            return open.Length > 0 && _members.Count == 0 && !IsRefused(_processor.DeviceId) ? [_processor] : [];
        }
    }

    private async Task OpenAsync(IExecutionProviderModule[] modules)
    {
        PoolLoad load;
        lock (_gate)
        {
            _isOpening = true;
            load = new PoolLoad(
                _holder, modules, _uses.ToDictionary(use => use.Use.DeviceId, use => use.Use.ParallelBatches, StringComparer.Ordinal), _reference,
                Join, Tried)
            {
                IsFirst = !_wasReported,
            };
        }
        try
        {
            await _provider.LoadForPoolAsync(_choice, load, _stop.Token);
        }
        catch (Exception exception) when (!_stop.IsCancellationRequested && !_choice.Replaced.IsCancellationRequested)
        {
            lock (_gate)
            {
                _failure ??= exception;
                // The model itself could not be used, so no device was tried.
                foreach (var module in modules.Where(module =>
                    !IsRefused(module.DeviceId) && !_members.Exists(member => member.DeviceId == module.DeviceId)))
                {
                    _statuses[module.DeviceId] = Failed(
                        module.DeviceId, exception is EmbeddingException known ? known.ErrorCode : exception.GetType().Name);
                }
            }
        }
    }

    private void Join(LoadedModel model, float[]?[]? reference)
    {
        OnnxPoolExecutor[] standIns;
        lock (_gate)
        {
            var id = model.Devices[0].Module.DeviceId;
            var use = Array.Find(_uses, use => use.Use.DeviceId == id).Use;
            standIns = use is null ? [] : [.. _members.Where(member => member.Use is null)];
            _members.Add(new OnnxPoolExecutor(this, model, use));
            _reference ??= reference;
            _wasReported = true;
            // Settles here, under the same lock, whether this was the last device this round could still bring in: SetOpen would
            // work it out too, but only once the supervisor loop gets back to it, which races the waiter that _first.TrySetResult
            // below unblocks (its continuation runs on the thread pool, asynchronously, so it can get there first). A waiter that
            // reads _isOpening before the loop catches up would see it still true and wrongly think more could still join.
            _isOpening = _isOpening && HasMoreToTry();
            Signal();
        }
        foreach (var member in standIns)
        {
            Remove(member, isClosed: true);
        }
        _first.TrySetResult();
    }

    /// <summary>A device of <see cref="_uses"/> that is not a member yet and was not refused could still join this round. Call under the lock.</summary>
    private bool HasMoreToTry() =>
        Array.Exists(_uses, use => use.Module is not null && !IsRefused(use.Use.DeviceId) && !_members.Exists(member => member.DeviceId == use.Use.DeviceId));

    private void Tried(IReadOnlyList<EmbeddingDeviceStatus> statuses)
    {
        lock (_gate)
        {
            foreach (var status in statuses)
            {
                _statuses[status.DeviceId] = status;
            }
        }
    }

    /// <summary>Everything that can be opened now is open. Returns why the pool cannot begin when that is nothing.</summary>
    private EmbeddingException? SetOpen()
    {
        lock (_gate)
        {
            if (_isOpening)
            {
                _isOpening = false;
                if (!CanChange)
                {
                    Signal();
                }
            }
            return _members.Count > 0 || _first.Task.IsCompleted ? null
                : _failure is not null ? OnnxEmbeddingProvider.Unusable(_failure)
                : new EmbeddingException(_uses.Any(use => _statuses.GetValueOrDefault(use.Use.DeviceId) is { State: EmbeddingDeviceState.Lost })
                    ? new EngineMessage(EngineMessageCodes.EmbeddingDeviceLost)
                    : EngineMessage.Create(EngineMessageCodes.EmbeddingDeviceUnavailable, ("Error", "NoDevice")));
        }
    }

    private bool MayChange()
    {
        lock (_gate)
        {
            return CanChange;
        }
    }
}

/// <summary>A device of an <see cref="OnnxEmbeddingPool"/>.</summary>
/// <param name="pool">The pool.</param>
/// <param name="model">The model on this device only.</param>
/// <param name="use">What the plan says about it; null: it stands in for devices that a limit forbids.</param>
internal sealed class OnnxPoolExecutor(OnnxEmbeddingPool pool, LoadedModel model, EmbeddingPoolDeviceUse? use) : IEmbeddingExecutor
{
    // The time in which at least one call ran. What is measured ends with the last call that finished: a cancelled one says nothing.
    private readonly Lock _gate = new();
    private int _running;
    private long _since;
    private TimeSpan _busy;
    private TimeSpan _measured;
    private long _passages;
    private long _tokens;
    private bool _wasPaused;

    public LoadedModel Model => model;

    public EmbeddingPoolDeviceUse? Use => use;

    public string DeviceId => model.Devices[0].Module.DeviceId;

    public EmbeddingDeviceInfo Info { get; } = OnnxEmbeddingProvider.InfoOf(model.Devices[0].Module);

    /// <summary>
    /// One call more than the device computes at the same time, so that its next batch is encoded while it works. A device without batches spreads one
    /// call over all its slots.
    /// </summary>
    public int MaxConcurrentBatches => !pool.IsAllowed(this) ? 0 : model.Devices[0].Module.UsesBatches ? model.Slots + 1 : 2;

    public ValueTask<IReadOnlyList<EmbeddingResult>> EmbedPassagesAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(texts);
        if (texts.Any(text => text is null))
        {
            throw new ArgumentException("A text is null.", nameof(texts));
        }
        return texts.Count == 0 ? new([]) : pool.EmbedAsync(this, texts, cancellationToken);
    }

    public void Begin(TimeProvider time)
    {
        lock (_gate)
        {
            if (_running++ == 0)
            {
                _since = time.GetTimestamp();
            }
        }
    }

    /// <param name="time">The clock.</param>
    /// <param name="results">Null: the call did not finish.</param>
    /// <param name="wasPaused">The host paused embedding during the call.</param>
    public void End(TimeProvider time, IReadOnlyList<EmbeddingResult>? results, bool wasPaused)
    {
        lock (_gate)
        {
            var now = time.GetTimestamp();
            _busy += time.GetElapsedTime(_since, now);
            _since = now;
            _running--;
            _wasPaused |= wasPaused;
            if (results is not null)
            {
                _measured = _busy;
                _passages += results.Count(result => result.Error is null);
                _tokens += results.Sum(result => (long)result.Tokens);
            }
        }
    }

    /// <summary>The speed of this device in the run, as one sample. None when the host paused it: the time would be too long.</summary>
    public ValueTask RecordSpeedAsync(OnnxEmbeddingProvider provider)
    {
        long passages, tokens;
        TimeSpan measured;
        lock (_gate)
        {
            (passages, tokens, measured) = _wasPaused ? default : (_passages, _tokens, _measured);
        }
        return provider.RecordPoolSpeedAsync(model, passages, tokens, measured);
    }
}
