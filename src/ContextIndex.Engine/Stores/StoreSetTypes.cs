// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Events;
using ContextIndex.Engine.Searching;
using ContextIndex.Engine.Storage;
using ContextIndex.Engine.Vectors;

namespace ContextIndex.Engine.Stores;

/// <summary>A store of a <see cref="StoreSet"/>.</summary>
/// <param name="StoreId">
/// The host's name of the store in the set. Results and failures carry it, so it must not be a path or a secret;
/// <see cref="StoreInfo.InstanceId"/> is a good choice.
/// </param>
/// <param name="Create">
/// Creates the store object every time the set opens the store; the set opens and disposes it. Pass the given options on to a store
/// that ranks vectors in memory itself (<c>options => new SqliteIndexStore(path) { VectorIndexOptions = options }</c>): they carry the
/// set's shared memory budget.
/// </param>
public sealed record StoreRegistration(string StoreId, Func<InMemoryVectorIndexOptions, IndexStoreBase> Create)
{
    /// <summary>How the store is opened.</summary>
    public StoreOpenMode Mode { get; init; } = StoreOpenMode.ReadWrite;

    /// <summary>Whether the store may create or reset its schema.</summary>
    public StoreUpgradePolicy Policy { get; init; } = StoreUpgradePolicy.AllowUpgrades;
}

/// <summary>Options of <see cref="StoreSet"/>.</summary>
public sealed record StoreSetOptions
{
    /// <summary>
    /// The most stores open at the same time. Opening one more closes the least recently used store that is not in use. A search over
    /// more stores opens them one after the other.
    /// </summary>
    public int MaxOpenStores { get; init; } = 16;

    /// <summary>The shared limit of all in-memory vector indexes of the set (<see cref="VectorMemoryBudget"/>).</summary>
    public long MaxVectorBytes { get; init; } = 512L * 1024 * 1024;

    /// <summary>A store unused for this long is closed; <see cref="Timeout.InfiniteTimeSpan"/> turns it off.</summary>
    public TimeSpan IdleTimeout { get; init; } = TimeSpan.FromMinutes(10);

    /// <summary>
    /// How long opening a store may wait while <see cref="MaxOpenStores"/> stores are in use, or while the store is being opened or
    /// closed; then it fails with <see cref="EngineMessageCodes.StoreSetBusy"/>.
    /// </summary>
    public TimeSpan OpenWaitTimeout { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// The embedding model of a collection, by store id and collection id; null when it has none. One search embeds its text once per
    /// model, whatever the number of stores.
    /// </summary>
    public Func<string, string, QueryEmbedder?> EmbedderFor { get; init; } = static (_, _) => null;

    /// <summary>See <see cref="HybridSearchOptions.KeywordTerms"/>.</summary>
    public Func<string, IReadOnlyList<string>> KeywordTerms { get; init; } = new HybridSearchOptions().KeywordTerms;

    /// <summary>See <see cref="HybridSearchOptions.KeywordPrefixTerms"/>.</summary>
    public Func<string, IReadOnlyList<string>> KeywordPrefixTerms { get; init; } = new HybridSearchOptions().KeywordPrefixTerms;

    /// <summary>See <see cref="HybridSearchOptions.LeaveOutCommonTerms"/>. Each store counts its own passages.</summary>
    public bool LeaveOutCommonTerms { get; init; } = true;

    /// <summary>See <see cref="HybridSearchOptions.IsCommonTerm"/>.</summary>
    public Func<string, bool>? IsCommonTerm { get; init; }

    /// <summary>Options of the in-memory vector indexes; the set replaces <see cref="InMemoryVectorIndexOptions.Budget"/>.</summary>
    public InMemoryVectorIndexOptions VectorIndex { get; init; } = InMemoryVectorIndexOptions.Default;

    /// <summary>
    /// Receives one <see cref="StageMeasured"/> per answered search (not one per store), and <see cref="StoreUpgraded"/>, <see cref="IndexReset"/> and
    /// <see cref="RebuildRequired"/> whenever a store that raises them is opened.
    /// </summary>
    public IEngineEventSink? Events { get; init; }

    /// <summary>The clock; replaced in tests.</summary>
    public TimeProvider TimeProvider { get; init; } = TimeProvider.System;
}

/// <summary>The state of a registered store.</summary>
/// <param name="StoreId">The id it was registered with.</param>
/// <param name="IsOpen">Whether it is open now.</param>
/// <param name="InstanceId"><see cref="StoreInfo.InstanceId"/> of the last open; null before the first one.</param>
/// <param name="RebuildRequired">Whether the last open found content of another engine format. The store still answers searches.</param>
public sealed record StoreSetEntry(string StoreId, bool IsOpen, string? InstanceId, bool RebuildRequired);

/// <summary>Where a <see cref="StoreSet"/> searches.</summary>
/// <param name="StoreId">The id the store was registered with.</param>
public sealed record StoreTarget(string StoreId)
{
    /// <summary>The collections of this store; null: <see cref="SearchQuery.CollectionIds"/> of the query.</summary>
    public IReadOnlyList<string>? CollectionIds { get; init; }
}

/// <summary>A found passage and its store. Chunk ids and <see cref="PassageRef"/>s are unique only together with the store id.</summary>
/// <param name="StoreId">The store the passage was found in.</param>
/// <param name="Hit">The hit.</param>
public sealed record StoreSetHit(string StoreId, SearchHit Hit);

/// <summary>A store that could not answer a search. <see cref="Reason"/> contains no path and no exception text.</summary>
/// <param name="StoreId">The store that did not answer.</param>
/// <param name="Reason">Why it did not.</param>
public sealed record StoreSearchFailure(string StoreId, EngineMessage Reason);

/// <summary>The answer of a search over several stores, best hit first.</summary>
/// <param name="Hits">The hits of all stores, best first.</param>
/// <param name="ModeUsed">The mode the search ran in.</param>
public sealed record StoreSetSearchResult(IReadOnlyList<StoreSetHit> Hits, SearchMode ModeUsed)
{
    /// <summary>
    /// The embedding models whose vector hits took part, ordered ordinally (<see cref="QueryEmbedder.Model"/>); empty when no vector
    /// hit did. With one model the vector hits of all stores were merged by their score. With more, each model was ranked by itself and
    /// the rankings were fused by rank, so <see cref="SearchHit.VectorScore"/> of different hits must not be compared.
    /// </summary>
    public IReadOnlyList<string> VectorModels { get; init; } = [];

    /// <summary>More candidates follow after this page.</summary>
    public bool HasMore { get; init; }

    /// <summary>See <see cref="SearchResult.Warnings"/>; the stores' warnings are combined.</summary>
    public IReadOnlyList<EngineMessage> Warnings { get; init; } = [];

    /// <summary>
    /// The stores whose results are missing, by store id. The other stores still answer; when this lists every searched store, no
    /// store answered and empty <see cref="Hits"/> do not mean that nothing matches.
    /// </summary>
    public IReadOnlyList<StoreSearchFailure> Failures { get; init; } = [];

    /// <summary>Whether a searched collection is being rebuilt.</summary>
    public IndexState State { get; init; }
}

/// <summary>
/// An open store of a <see cref="StoreSet"/>. The set does not close the store until the lease is disposed: hold it for an index run
/// and for as long as anything from <see cref="Store"/> is in use.
/// </summary>
public sealed class StoreLease : IDisposable
{
    private Action? _release;

    internal StoreLease(string storeId, IndexStoreBase store, EngineStoreOpenResult opened, HybridSearcher searcher, Action release)
    {
        StoreId = storeId;
        Store = store;
        Opened = opened;
        Searcher = searcher;
        _release = release;
    }

    /// <summary>Id the store is registered with.</summary>
    public string StoreId { get; }

    /// <summary>The open store. The set owns it: do not dispose it.</summary>
    public IndexStoreBase Store { get; }

    /// <summary>What opening the store found.</summary>
    public EngineStoreOpenResult Opened { get; }

    internal HybridSearcher Searcher { get; }

    /// <summary>Returns the store to the set. Calling it again does nothing.</summary>
    public void Dispose() => Interlocked.Exchange(ref _release, null)?.Invoke();
}
