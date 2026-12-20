// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Embeddings;
using ContextIndex.Engine.Events;
using ContextIndex.Engine.Indexing;
using ContextIndex.Engine.Runs;
using ContextIndex.Engine.Searching;
using ContextIndex.Engine.Storage;
using ContextIndex.Engine.Stores;

namespace ContextIndex.Engine;

/// <summary>A collection and where its documents come from.</summary>
/// <param name="Id">The collection id (<see cref="CollectionId"/>).</param>
/// <param name="Sources">Its sources, each with its own id. Folders must not overlap.</param>
public sealed record CollectionSpec(string Id, IReadOnlyList<CollectionSource> Sources)
{
    /// <summary>The store of a <see cref="StoreSet"/> that holds the collection; null with a single store.</summary>
    public string? StoreId { get; init; }
}

/// <summary>
/// An open index: set the collections, synchronise them with their sources, search them. Made by <see cref="EngineBuilder"/>.
/// Thread-safe. Disposing cancels running work, waits for it and closes the stores.
/// </summary>
public sealed class IndexEngine : IAsyncDisposable
{
    private readonly EngineOptions _options;
    private readonly IRunJournal _journal;
    private readonly EngineStoreOpenResult? _opened;
    private readonly HybridSearcher? _searcher;
    private readonly IEmbeddingProvider? _embeddings;
    private readonly bool _allowSpaceChange;
    private readonly CancellationTokenSource _closing = new();
    private readonly TaskCompletionSource _idle = new(TaskCreationOptions.RunContinuationsAsynchronously);

    // Guards the fields below.
    private readonly Lock _gate = new();
    private readonly Dictionary<(string? StoreId, string CollectionId), CollectionSpec> _collections = [];
    private int _working;
    private bool _disposed;

    internal IndexEngine(
        EngineOptions options,
        IndexStoreBase? store,
        EngineStoreOpenResult? opened,
        StoreSet? stores,
        IRunJournal journal,
        IEmbeddingProvider? embeddings,
        bool allowSpaceChange)
    {
        _embeddings = embeddings;
        _allowSpaceChange = allowSpaceChange;
        _options = options;
        _opened = opened;
        _journal = journal;
        Store = store;
        Stores = stores;
        _searcher = store is null ? null : new HybridSearcher(store, options.Search);
    }

    /// <summary>The store, or null when the engine works on <see cref="Stores"/>. The engine owns it.</summary>
    public IndexStoreBase? Store { get; }

    /// <summary>The stores, or null when the engine works on one <see cref="Store"/>. The engine owns them.</summary>
    public StoreSet? Stores { get; }

    /// <summary>
    /// True when <see cref="Store"/> has content of another engine format: searches still work, index runs fail with
    /// <see cref="EngineMessageCodes.StoreRebuildRequired"/>.
    /// </summary>
    public bool RebuildRequired => _opened?.RebuildRequired ?? false;

    /// <summary>The collections set with <see cref="SetCollection"/>, ordered by store id and collection id.</summary>
    public IReadOnlyList<CollectionSpec> Collections
    {
        get
        {
            lock (_gate)
            {
                return
                [
                    .. _collections.Values.OrderBy(spec => spec.StoreId, StringComparer.Ordinal).ThenBy(spec => spec.Id, StringComparer.Ordinal),
                ];
            }
        }
    }

    /// <summary>
    /// Says where the documents of a collection come from, or replaces that. Nothing is stored or indexed: a host sets its collections
    /// after every start and calls <see cref="SyncAsync"/>. The next run removes the documents of sources that are no longer listed
    /// (<see cref="IndexRunOptions.KeepUnlistedSources"/>).
    /// </summary>
    public void SetCollection(CollectionSpec collection)
    {
        ArgumentNullException.ThrowIfNull(collection);
        CollectionId.ThrowIfInvalid(collection.Id);
        IndexPipeline.Validate(collection.Sources);
        CheckStoreId(collection.StoreId);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _collections[(collection.StoreId, collection.Id)] = collection;
        }
    }

    /// <summary>
    /// Brings a collection up to date with its sources (<see cref="IndexPipeline"/>). The run always ends Completed, Failed or Cancelled;
    /// only a store of a set that cannot be opened throws, before the run starts. With <see cref="EngineBuilder.UseEmbeddings"/> the pending
    /// passages are embedded after a completed run; the result says what came of it and the run stays completed.
    /// </summary>
    /// <param name="collectionId">A collection of <see cref="SetCollection"/>.</param>
    /// <param name="storeId">Its store, with a <see cref="StoreSet"/>.</param>
    /// <param name="run">Null: the defaults.</param>
    /// <param name="progress">Called on a thread-pool thread after every commit.</param>
    /// <param name="cancellationToken">Cancels the run or the embedding after it; committed documents and stored vectors stay.</param>
    public async ValueTask<IndexRunResult> SyncAsync(
        string collectionId,
        string? storeId = null,
        IndexRunOptions? run = null,
        IProgress<IndexProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        CollectionId.ThrowIfInvalid(collectionId);
        CheckStoreId(storeId);
        CollectionSpec? collection;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!_collections.TryGetValue((storeId, collectionId), out collection))
            {
                throw new ArgumentException("The collection is not set.", nameof(collectionId));
            }
        }
        return await WorkAsync(
            async token =>
            {
                using var lease = Stores is null ? null : await Stores.OpenAsync(storeId!, token);
                var store = lease?.Store ?? Store!;
                var pipeline = new IndexPipeline(store, lease?.Opened ?? _opened!, _journal, _options.Indexing);
                var result = await pipeline.RunAsync(collectionId, collection.Sources, run, progress, token);
                return _embeddings is not null && result.Run.State == IndexRunState.Completed
                    ? await EmbedAsync(_embeddings, store, collectionId, result, token)
                    : result;
            },
            cancellationToken);
    }

    /// <summary>The documents are committed already: whatever happens here becomes a warning of the run.</summary>
    private async ValueTask<IndexRunResult> EmbedAsync(
        IEmbeddingProvider provider, IndexStoreBase store, string collectionId, IndexRunResult result, CancellationToken cancellationToken)
    {
        static EngineMessage Incomplete(string error) => EngineMessage.Create(EngineMessageCodes.EmbeddingIncomplete, ("Error", error));
        try
        {
            var embedder = new CollectionEmbedder(store, provider, new CollectionEmbedderOptions
            {
                Events = _options.Indexing.Runner.Events,
                TimeProvider = _options.Indexing.Runner.TimeProvider,
                AllowSpaceChange = _allowSpaceChange,
            });
            // On the thread pool: a local model may work synchronously.
            var embedded = await Task.Run(() => embedder.RunAsync(collectionId, result.Run.Id, cancellationToken), cancellationToken);
            result = result with { Embeddings = embedded };
            return embedded.FirstError is { } error ? result with { Warnings = [.. result.Warnings, Incomplete(error.Code)] } : result;
        }
        catch (Exception exception)
        {
            // The exception text may contain a path or a passage: only a code or the type is reported.
            var error = exception is OperationCanceledException && cancellationToken.IsCancellationRequested
                ? "Cancelled"
                : (exception as IEngineMessageException)?.ErrorCode ?? exception.GetType().Name;
            return result with { Warnings = [.. result.Warnings, Incomplete(error)] };
        }
    }

    /// <summary>Searches the single store (<see cref="HybridSearcher"/>). With a <see cref="StoreSet"/> use <see cref="SearchStoresAsync"/>.</summary>
    public ValueTask<SearchResult> SearchAsync(SearchQuery query, CancellationToken cancellationToken = default)
    {
        var searcher = _searcher ?? throw new InvalidOperationException("The engine has several stores: use SearchStoresAsync.");
        return WorkAsync(token => searcher.SearchAsync(query, token), cancellationToken);
    }

    /// <summary>One search over several stores (<see cref="StoreSet.SearchAsync"/>); the hits carry their store id.</summary>
    /// <param name="query">The query. Its collections are searched in every target without collections of its own.</param>
    /// <param name="targets">The stores to search; null: all.</param>
    /// <param name="cancellationToken">Cancels the whole search.</param>
    public ValueTask<StoreSetSearchResult> SearchStoresAsync(
        SearchQuery query, IReadOnlyList<StoreTarget>? targets = null, CancellationToken cancellationToken = default)
    {
        var stores = Stores ?? throw new InvalidOperationException("The engine has one store: use SearchAsync.");
        return WorkAsync(token => stores.SearchAsync(query, targets, token), cancellationToken);
    }

    /// <summary>Cancels running work, waits for it and closes the stores.</summary>
    public async ValueTask DisposeAsync()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            if (_working == 0)
            {
                _idle.SetResult();
            }
        }
        await _closing.CancelAsync();
        await _idle.Task;
        _closing.Dispose();
        _searcher?.Dispose();
        if (Store is not null)
        {
            await Store.DisposeAsync();
        }
        if (Stores is not null)
        {
            await Stores.DisposeAsync();
        }
    }

    private void CheckStoreId(string? storeId)
    {
        if ((Stores is null) != (storeId is null))
        {
            throw new ArgumentException("A store id is needed with a store set, and only then.", nameof(storeId));
        }
    }

    /// <summary>Runs work that <see cref="DisposeAsync"/> cancels and waits for.</summary>
    private async ValueTask<T> WorkAsync<T>(Func<CancellationToken, ValueTask<T>> work, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _working++;
        }
        try
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _closing.Token);
            return await work(linked.Token);
        }
        finally
        {
            lock (_gate)
            {
                if (--_working == 0 && _disposed)
                {
                    _idle.SetResult();
                }
            }
        }
    }
}
