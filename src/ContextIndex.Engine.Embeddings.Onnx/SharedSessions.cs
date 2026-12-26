// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Embeddings.Onnx;

/// <summary>Who has sessions open: a load of the provider, or a pool with its successors.</summary>
/// <param name="isPool">The sessions belong to a pool.</param>
internal sealed class SessionHolder(bool isPool)
{
    private volatile bool _isRetired;

    public bool IsPool => isPool;

    /// <summary>The application unloaded the model: a later load does not take these sessions.</summary>
    public bool IsRetired
    {
        get => _isRetired;
        set => _isRetired = value;
    }
}

/// <summary>
/// The open sessions of one choice of devices, so that a pool and the provider have the weights of a device in memory once. A session is freed by
/// its last user (<see cref="ModelSession.TryShare"/>). Without a pool nothing is shared: each load of the provider opens its own sessions.
/// </summary>
internal sealed class SharedSessions
{
    private readonly Lock _gate = new();
    private readonly List<(SessionHolder Holder, IExecutionProviderModule Module, ModelSession Session)> _open = [];
    private readonly Dictionary<IExecutionProviderModule, SemaphoreSlim> _opening = new(ReferenceEqualityComparer.Instance);

    /// <summary>Waits until nobody else opens this device: the second one then finds the session of the first. Dispose the result.</summary>
    public async ValueTask<IDisposable> EnterAsync(IExecutionProviderModule module, CancellationToken cancellationToken)
    {
        SemaphoreSlim? turn;
        lock (_gate)
        {
            if (!_opening.TryGetValue(module, out turn))
            {
                _opening.Add(module, turn = new SemaphoreSlim(1, 1));
            }
        }
        await turn.WaitAsync(cancellationToken);
        return new Turn(turn);
    }

    /// <summary>
    /// Another holder's session on the device, with the caller as one more user; null when there is none. A load of the provider takes only those
    /// of pools.
    /// </summary>
    public ModelSession? Take(SessionHolder holder, IExecutionProviderModule module)
    {
        lock (_gate)
        {
            foreach (var (other, device, session) in _open)
            {
                if (ReferenceEquals(device, module) && (holder.IsPool || other.IsPool) && !other.IsRetired
                    && !_open.Exists(entry => entry.Holder == holder && ReferenceEquals(entry.Session, session))
                    && session.TryShare())
                {
                    _open.Add((holder, module, session));
                    return session;
                }
            }
            return null;
        }
    }

    /// <summary>Whether a session on the device is open.</summary>
    public bool Has(IExecutionProviderModule module)
    {
        lock (_gate)
        {
            return _open.Exists(entry => ReferenceEquals(entry.Module, module) && !entry.Session.IsFreed);
        }
    }

    public ModelSession Add(SessionHolder holder, IExecutionProviderModule module, ModelSession session)
    {
        lock (_gate)
        {
            _open.RemoveAll(entry => entry.Session.IsFreed);
            _open.Add((holder, module, session));
        }
        return session;
    }

    /// <summary>Nobody gets the sessions of this holder any more; who has them keeps them. Null: of all devices.</summary>
    public void Remove(SessionHolder holder, IExecutionProviderModule? module = null)
    {
        lock (_gate)
        {
            _open.RemoveAll(entry => entry.Holder == holder && (module is null || ReferenceEquals(entry.Module, module)));
        }
    }

    /// <summary>A session that does not work any more, for example of a lost device.</summary>
    public void Drop(ModelSession session)
    {
        lock (_gate)
        {
            _open.RemoveAll(entry => ReferenceEquals(entry.Session, session));
        }
    }

    private sealed class Turn(SemaphoreSlim turn) : IDisposable
    {
        public void Dispose() => turn.Release();
    }
}
