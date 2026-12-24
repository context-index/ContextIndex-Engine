// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Events;
using ContextIndex.Engine.Searching;
using ContextIndex.Engine.Storage;
using ContextIndex.Engine.Vectors;

namespace ContextIndex.Engine.Stores;

/// <summary>
/// Many stores behind one search, for example one store per subject.
/// <list type="bullet">
/// <item>A store opens when it is first needed and closes after an idle time, or when another one needs its place. A store with a
/// <see cref="StoreLease"/>, a running search or a snapshot of <see cref="BeginReadSnapshotAsync"/> is never closed.</item>
/// <item>The in-memory vector indexes of all stores share one budget (<see cref="VectorMemory"/>).</item>
/// <item>Two writable stores with the same <see cref="StoreInfo.InstanceId"/> (a copied file) are refused with
/// <see cref="EngineMessageCodes.StoreIdInUse"/>; give the copy a new id with <see cref="IndexStoreBase.RenewInstanceIdAsync"/>.</item>
/// </list>
/// Thread-safe.
/// </summary>
public sealed partial class StoreSet : IAsyncDisposable
{
    private readonly StoreSetOptions _options;
    private readonly InMemoryVectorIndexOptions _vectorOptions;
    private readonly HybridSearchOptions _searchOptions;
    private readonly ITimer? _idleTimer;

    // Guards every field below and the entries. Never held during a call into a store.
    private readonly Lock _gate = new();
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private TaskCompletionSource _changed = NewSignal();
    private int _occupied;
    private long _useClock;
    private bool _disposed;

    /// <summary>Creates an empty set.</summary>
    public StoreSet(StoreSetOptions? options = null)
    {
        options ??= new StoreSetOptions();
        ArgumentOutOfRangeException.ThrowIfLessThan(options.MaxOpenStores, 1, nameof(options));
        if (options.IdleTimeout <= TimeSpan.Zero && options.IdleTimeout != Timeout.InfiniteTimeSpan)
        {
            throw new ArgumentOutOfRangeException(nameof(options), options.IdleTimeout, "The idle timeout must be positive or infinite.");
        }
        ArgumentOutOfRangeException.ThrowIfLessThan(options.OpenWaitTimeout, TimeSpan.Zero, nameof(options));
        _options = options;
        VectorMemory = new VectorMemoryBudget(options.MaxVectorBytes);
        _vectorOptions = options.VectorIndex with { Budget = VectorMemory };
        // No event sink: the set reports one measurement per search, not one per store.
        _searchOptions = new HybridSearchOptions
        {
            KeywordTerms = options.KeywordTerms,
            KeywordPrefixTerms = options.KeywordPrefixTerms,
            LeaveOutCommonTerms = options.LeaveOutCommonTerms,
            IsCommonTerm = options.IsCommonTerm,
            VectorIndex = _vectorOptions,
            TimeProvider = options.TimeProvider,
        };
        if (options.IdleTimeout != Timeout.InfiniteTimeSpan)
        {
            var period = TimeSpan.FromTicks(Math.Max(options.IdleTimeout.Ticks / 4, TimeSpan.TicksPerSecond));
            _idleTimer = options.TimeProvider.CreateTimer(_ => _ = CloseIdleAsync().AsTask(), null, period, period);
        }
    }

    /// <summary>The memory of all in-memory vector indexes of the set.</summary>
    public VectorMemoryBudget VectorMemory { get; }

    /// <summary>The registered stores, ordered by store id.</summary>
    public IReadOnlyList<StoreSetEntry> Stores
    {
        get
        {
            lock (_gate)
            {
                return
                [
                    .. _entries.Values.OrderBy(entry => entry.StoreId, StringComparer.Ordinal).Select(entry =>
                        new StoreSetEntry(entry.StoreId, entry.State == EntryState.Open, entry.InstanceId, entry.RebuildRequired)),
                ];
            }
        }
    }

    /// <summary>Adds a store. It is not opened and need not exist yet.</summary>
    public void Register(StoreRegistration registration)
    {
        ArgumentNullException.ThrowIfNull(registration);
        ArgumentException.ThrowIfNullOrEmpty(registration.StoreId, nameof(registration));
        ArgumentNullException.ThrowIfNull(registration.Create, nameof(registration));
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!_entries.TryAdd(registration.StoreId, new Entry(registration)))
            {
                throw new ArgumentException("A store with this id is already registered.", nameof(registration));
            }
        }
    }

    /// <summary>
    /// Closes a store as <see cref="CloseAsync(string, CancellationToken)"/> does and removes it from the set. Before a host renames or
    /// moves the folder of a store it unregisters the store, so that no search opens it again meanwhile. Returns false when it was not
    /// registered.
    /// </summary>
    public ValueTask<bool> UnregisterAsync(string storeId, CancellationToken cancellationToken = default) =>
        CloseAsync(storeId, remove: true, cancellationToken);

    /// <summary>
    /// Waits until the store is no longer in use and closes it, which releases its file. The next use opens it again. Returns false
    /// when it was not registered or not open. A caller that holds a lease of the store itself would wait forever.
    /// </summary>
    public ValueTask<bool> CloseAsync(string storeId, CancellationToken cancellationToken = default) =>
        CloseAsync(storeId, remove: false, cancellationToken);

    /// <summary>
    /// Closes the stores unused for <see cref="StoreSetOptions.IdleTimeout"/>; a timer calls it too. Returns how many. The token is
    /// checked before the first store is chosen; once stores are chosen, they are closed completely.
    /// </summary>
    public async ValueTask<int> CloseIdleAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_options.IdleTimeout == Timeout.InfiniteTimeSpan)
        {
            return 0;
        }
        Entry[] idle;
        lock (_gate)
        {
            idle =
            [
                .. _entries.Values.Where(entry => entry.State == EntryState.Open && entry.Leases == 0
                    && _options.TimeProvider.GetElapsedTime(entry.LastUsed) >= _options.IdleTimeout),
            ];
            foreach (var entry in idle)
            {
                entry.State = EntryState.Closing;
            }
        }
        foreach (var entry in idle)
        {
            await CloseStoreAsync(entry);
        }
        return idle.Length;
    }

    /// <summary>
    /// Opens the store if necessary and keeps it open until the lease is disposed. Fails with
    /// <see cref="EngineMessageCodes.StoreNotRegistered"/>, <see cref="EngineMessageCodes.StoreSetBusy"/>,
    /// <see cref="EngineMessageCodes.StoreIdInUse"/> or with what opening the store throws.
    /// </summary>
    public async ValueTask<StoreLease> OpenAsync(string storeId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(storeId);
        var started = _options.TimeProvider.GetTimestamp();
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Entry? toOpen = null;
            Entry? victim = null;
            Task changed;
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                if (!_entries.TryGetValue(storeId, out var entry))
                {
                    throw new StoreUnavailableException(new EngineMessage(EngineMessageCodes.StoreNotRegistered));
                }
                changed = _changed.Task;
                if (entry.CloseRequests == 0 && entry.State == EntryState.Open)
                {
                    return Lease(entry);
                }
                if (entry.CloseRequests == 0 && entry.State == EntryState.Closed)
                {
                    if (_occupied < _options.MaxOpenStores)
                    {
                        _occupied++;
                        entry.State = EntryState.Opening;
                        toOpen = entry;
                    }
                    else
                    {
                        victim = _entries.Values.Where(other => other.State == EntryState.Open && other.Leases == 0)
                            .MinBy(other => other.LastUse);
                        if (victim is not null)
                        {
                            victim.State = EntryState.Closing;
                        }
                    }
                }
            }
            if (toOpen is not null)
            {
                return await OpenStoreAsync(toOpen, cancellationToken);
            }
            if (victim is not null)
            {
                await CloseStoreAsync(victim);
                continue;
            }
            var remaining = _options.OpenWaitTimeout - _options.TimeProvider.GetElapsedTime(started);
            try
            {
                await changed.WaitAsync(remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero, _options.TimeProvider, cancellationToken);
            }
            catch (TimeoutException)
            {
                throw new StoreUnavailableException(new EngineMessage(EngineMessageCodes.StoreSetBusy));
            }
        }
    }

    /// <summary>A read snapshot of a store (<see cref="IndexStoreBase.BeginReadSnapshotAsync"/>) that also keeps the store open.</summary>
    public async ValueTask<ReadSnapshot> BeginReadSnapshotAsync(
        string storeId, string collectionId, CancellationToken cancellationToken = default)
    {
        var lease = await OpenAsync(storeId, cancellationToken);
        try
        {
            var snapshot = await lease.Store.BeginReadSnapshotAsync(collectionId, cancellationToken);
            return new ReadSnapshot(snapshot.CollectionId, snapshot.Generation, snapshot.Reader, snapshot.IsCurrentAsync, async () =>
            {
                using (lease)
                {
                    await snapshot.DisposeAsync();
                }
            });
        }
        catch
        {
            lease.Dispose();
            throw;
        }
    }

    /// <summary>After a rebuild: the store has the engine's format now.</summary>
    internal void MarkRebuilt(string storeId)
    {
        lock (_gate)
        {
            if (_entries.TryGetValue(storeId, out var entry))
            {
                entry.RebuildRequired = false;
            }
        }
    }

    /// <summary>Waits for running searches and for every lease, then closes all stores. New calls fail at once.</summary>
    public async ValueTask DisposeAsync()
    {
        string[] storeIds;
        lock (_gate)
        {
            _disposed = true;
            storeIds = [.. _entries.Keys];
            Signal();
        }
        if (_idleTimer is not null)
        {
            await _idleTimer.DisposeAsync();
        }
        foreach (var storeId in storeIds)
        {
            await CloseAsync(storeId, remove: true, CancellationToken.None);
        }
    }

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Wakes everybody who waits for a store or a place. Caller holds the gate.</summary>
    private void Signal()
    {
        _changed.SetResult();
        _changed = NewSignal();
    }

    /// <summary>Caller holds the gate.</summary>
    private StoreLease Lease(Entry entry)
    {
        entry.Leases++;
        var (store, searcher, opened) = entry.Opened!.Value;
        return new StoreLease(entry.StoreId, store, opened, searcher, () =>
        {
            lock (_gate)
            {
                entry.Leases--;
                entry.LastUse = ++_useClock;
                entry.LastUsed = _options.TimeProvider.GetTimestamp();
                Signal();
            }
        });
    }

    /// <summary>The caller has set the state to Opening and taken a place.</summary>
    private async ValueTask<StoreLease> OpenStoreAsync(Entry entry, CancellationToken cancellationToken)
    {
        IndexStoreBase? store = null;
        try
        {
            var registration = entry.Registration;
            store = registration.Create(_vectorOptions) ?? throw new InvalidOperationException("The store factory returned null.");
            var result = await EngineStoreOpener.OpenAsync(
                store,
                new EngineStoreOpenOptions { Mode = registration.Mode, Policy = registration.Policy },
                _options.Events,
                cancellationToken);
            lock (_gate)
            {
                if (registration.Mode == StoreOpenMode.ReadWrite && result.Info.InstanceId is { } id && _entries.Values.Any(other =>
                        other != entry && other.Registration.Mode == StoreOpenMode.ReadWrite && other.InstanceId == id))
                {
                    throw new StoreUnavailableException(new EngineMessage(EngineMessageCodes.StoreIdInUse));
                }
                entry.InstanceId = result.Info.InstanceId;
                entry.RebuildRequired = result.RebuildRequired;
                entry.Opened = (store, new HybridSearcher(store, _searchOptions), result);
                entry.State = EntryState.Open;
                Signal();
                return Lease(entry);
            }
        }
        catch
        {
            await DisposeQuietlyAsync(store);
            SetClosed(entry);
            throw;
        }
    }

    private async ValueTask<bool> CloseAsync(string storeId, bool remove, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(storeId);
        Entry? entry;
        lock (_gate)
        {
            if (!_entries.TryGetValue(storeId, out entry))
            {
                return false;
            }
            entry.CloseRequests++; // From now on nobody opens or leases it.
        }
        var closed = false;
        try
        {
            while (true)
            {
                var closeNow = false;
                Task changed;
                lock (_gate)
                {
                    if (entry.State == EntryState.Closed)
                    {
                        // Another call may have removed it already, and the id may be registered again.
                        var removed = remove && _entries.TryGetValue(storeId, out var current) && current == entry && _entries.Remove(storeId);
                        return closed || removed;
                    }
                    changed = _changed.Task;
                    if (entry.State == EntryState.Open && entry.Leases == 0)
                    {
                        entry.State = EntryState.Closing;
                        closeNow = closed = true;
                    }
                }
                if (closeNow)
                {
                    await CloseStoreAsync(entry);
                }
                else
                {
                    await changed.WaitAsync(cancellationToken);
                }
            }
        }
        finally
        {
            lock (_gate)
            {
                entry.CloseRequests--;
                Signal();
            }
        }
    }

    /// <summary>The caller has set the state to Closing, so nobody else uses the store.</summary>
    private async ValueTask CloseStoreAsync(Entry entry)
    {
        var (store, searcher, _) = entry.Opened!.Value;
        entry.Opened = null;
        searcher.Dispose();
        await DisposeQuietlyAsync(store);
        SetClosed(entry);
    }

    private void SetClosed(Entry entry)
    {
        lock (_gate)
        {
            entry.State = EntryState.Closed;
            _occupied--;
            Signal();
        }
    }

    /// <summary>A store that fails while it closes is given up; its committed content is not affected.</summary>
    private static async ValueTask DisposeQuietlyAsync(IndexStoreBase? store)
    {
        try
        {
            if (store is not null)
            {
                await store.DisposeAsync();
            }
        }
        catch (Exception)
        {
            // It must not fail the caller, who may have asked for another store.
        }
    }

    private enum EntryState
    {
        Closed,
        Opening,
        Open,
        Closing,
    }

    private sealed class Entry(StoreRegistration registration)
    {
        public StoreRegistration Registration { get; } = registration;

        public string StoreId => Registration.StoreId;

        public EntryState State { get; set; }

        public (IndexStoreBase Store, HybridSearcher Searcher, EngineStoreOpenResult Result)? Opened { get; set; }

        public int Leases { get; set; }

        /// <summary>Running calls that close the store; nobody may open or lease it meanwhile.</summary>
        public int CloseRequests { get; set; }

        /// <summary>Order of the last uses (timestamps can be equal).</summary>
        public long LastUse { get; set; }

        public long LastUsed { get; set; }

        public string? InstanceId { get; set; }

        public bool RebuildRequired { get; set; }
    }
}
