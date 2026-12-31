// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Embeddings;
using ContextIndex.Engine.Events;
using ContextIndex.Engine.Facts;
using ContextIndex.Engine.Indexing;
using ContextIndex.Engine.Rebuilding;
using ContextIndex.Engine.Runs;
using ContextIndex.Engine.Searching;
using ContextIndex.Engine.Sources;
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
    private readonly IEmbeddingScheduler? _scheduler;
    private readonly CancellationTokenSource _closing = new();
    private readonly TaskCompletionSource _idle = new(TaskCreationOptions.RunContinuationsAsynchronously);

    // Guards the fields below.
    private readonly Lock _gate = new();
    private readonly Dictionary<(string? StoreId, string CollectionId), CollectionSpec> _collections = [];
    private int _working;
    private bool _disposed;
    private volatile bool _rebuildRequired;

    internal IndexEngine(
        EngineOptions options,
        IndexStoreBase? store,
        EngineStoreOpenResult? opened,
        StoreSet? stores,
        IRunJournal journal,
        IEmbeddingProvider? embeddings,
        bool allowSpaceChange,
        IEmbeddingScheduler? scheduler)
    {
        _scheduler = scheduler;
        _embeddings = embeddings;
        _allowSpaceChange = allowSpaceChange;
        _options = options;
        _opened = opened;
        _rebuildRequired = opened?.RebuildRequired ?? false;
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
    /// <see cref="EngineMessageCodes.StoreRebuildRequired"/> until <see cref="RebuildAsync"/> has rebuilt their collection
    /// (<see cref="RebuildPolicy"/>). False again when all <see cref="Collections"/> are rebuilt.
    /// </summary>
    public bool RebuildRequired => _rebuildRequired;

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
    /// Deletes a collection's documents and chunks from the store (<see cref="IndexStoreBase.DeleteCollectionAsync"/>) and forgets its
    /// sources, so neither <see cref="Collections"/> nor the next <see cref="SyncAsync"/> see it again; set it again with
    /// <see cref="SetCollection"/> to bring it back. A rebuilt collection is deleted under its current stored id
    /// (<see cref="GetStoredCollectionIdAsync"/>); its write counter is not reset, so a collection set again under the same id never
    /// reuses a stored id of the one just removed, unless <paramref name="purgeVersions"/> is true. Fails with
    /// <see cref="EngineMessageCodes.IndexingElsewhere"/> while a run writes to the collection.
    /// </summary>
    /// <param name="collectionId">A collection of <see cref="SetCollection"/>.</param>
    /// <param name="storeId">Its store, with a <see cref="StoreSet"/>.</param>
    /// <param name="cancellationToken">Cancels the removal.</param>
    /// <param name="purgeVersions">
    /// True: also deletes any version this collection's write counter still names (a rebuild in progress, a kept previous version,
    /// anything a confirm or revert did not yet clean up) and the counter itself, so a collection set again under this id may reuse
    /// a stored id this one used. Only for a collection id being retired for good.
    /// </param>
    /// <exception cref="ArgumentException">The collection is not set.</exception>
    public async ValueTask RemoveCollectionAsync(
        string collectionId, string? storeId = null, CancellationToken cancellationToken = default, bool purgeVersions = false)
    {
        _ = Find(collectionId, storeId);
        await WithStoreAsync<object?>(
            storeId,
            async (store, _, token) =>
            {
                var storedId = await CollectionVersions.ResolveAsync(store, collectionId, token);
                await store.DeleteCollectionAsync(storedId, token);
                if (purgeVersions)
                {
                    await CollectionVersions.PurgeAsync(store, collectionId, token);
                }
                lock (_gate)
                {
                    _collections.Remove((storeId, collectionId));
                }
                return null;
            },
            cancellationToken);
    }

    /// <summary>
    /// Brings a collection up to date with its sources (<see cref="IndexPipeline"/>). The run always ends Completed, Failed or Cancelled;
    /// only a store of a set that cannot be opened throws, before the run starts.
    /// <list type="bullet">
    /// <item>With <see cref="EngineBuilder.UseEmbeddings"/> the pending passages are embedded after a completed run; the result says what came
    /// of it and the run stays completed. <see cref="IndexRunOptions.EmbedAfterEachPage"/> embeds during the run.</item>
    /// <item>With <see cref="RebuildPolicy.Automatic"/> a collection of another engine format is rebuilt instead; <paramref name="run"/> and
    /// <paramref name="progress"/> are then not used, except <see cref="IndexRunOptions.Monitor"/>.</item>
    /// </list>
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
        var collection = Find(collectionId, storeId);
        return await WithStoreAsync(
            storeId,
            async (store, opened, token) =>
            {
                if (_options.Rebuild.Policy == RebuildPolicy.Automatic && store.OpenMode == StoreOpenMode.ReadWrite
                    && !IndexPipeline.IsCurrent(await CollectionVersions.ReadOrDefaultAsync(store, collectionId, token)))
                {
                    var rebuilt = await RunRebuildAsync(collection, store, opened, _options.Rebuild with { Monitor = run?.Monitor ?? _options.Rebuild.Monitor }, null, token);
                    return rebuilt is { IsSwapped: true, Embeddings: { } embedded } ? WithEmbeddings(rebuilt.Run, embedded) : rebuilt.Run;
                }
                var pipeline = new IndexPipeline(store, opened, _journal, _options.Indexing);
                if (_embeddings is not { } provider)
                {
                    return await pipeline.RunAsync(collectionId, collection.Sources, run, progress, token);
                }
                using var embedding = new EmbeddingAfterRun();
                run = (run ?? new IndexRunOptions()) with { Embedding = embedding };
                var pages = run.EmbedAfterEachPage
                    ? new PageEmbedding((done, stored) => Embedder(provider, store, embedding.Progress, done, stored), run.PageCommitted)
                    : null;
                var result = await pipeline.RunAsync(
                    collectionId, collection.Sources, pages is null ? run : run with { PageCommitted = pages.EmbedAsync }, progress, token);
                if (result.Run.State == IndexRunState.Completed)
                {
                    result = await EmbedAsync(
                        Embedder(provider, store, embedding.Progress, PageEmbedding.CountOf(pages?.Done), stored: null), collectionId, result, token);
                }
                else if (pages?.Error is { } error)
                {
                    result = result with { Warnings = [.. result.Warnings, Incomplete(error)] };
                }
                return pages?.Done is { } done ? result with { Embeddings = PageEmbedding.Add(done, result.Embeddings) } : result;
            },
            cancellationToken);
    }

    /// <summary>Embeds the new passages of a run after each of its pages (<see cref="IndexRunOptions.EmbedAfterEachPage"/>).</summary>
    private sealed class PageEmbedding(
        Func<long, Action<CollectionEmbeddingResult>, CollectionEmbedder> embedderAfter, Func<SourcePageCommit, CancellationToken, ValueTask>? next)
    {
        private long _reindexed;

        /// <summary>What the pages got together, or null.</summary>
        public CollectionEmbeddingResult? Done { get; private set; }

        /// <summary>The first failure. After it the pages are not embedded any more: each of them would try the failed passages again.</summary>
        public string? Error { get; private set; }

        public async ValueTask EmbedAsync(SourcePageCommit page, CancellationToken cancellationToken)
        {
            if (Error is null && page.Counts.Reindexed > _reindexed)
            {
                _reindexed = page.Counts.Reindexed;
                var before = Done;
                // Also what a cancelled or failed embedding stored counts.
                void Take(CollectionEmbeddingResult embedded) => Done = before is null ? embedded : Add(before, embedded);
                try
                {
                    var embedded = await embedderAfter(CountOf(before), Take).RunAsync(page.CollectionId, page.RunId, cancellationToken);
                    Take(embedded);
                    Error = embedded.FirstError?.Code;
                }
                catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
                {
                    Error = ErrorOf(exception, cancellationToken);
                }
            }
            if (next is not null)
            {
                await next(page, cancellationToken);
            }
        }

        /// <summary>The passages an embedding is finished with.</summary>
        public static long CountOf(CollectionEmbeddingResult? embedded) =>
            embedded is null ? 0 : embedded.Embedded + embedded.Reused + embedded.Failed;

        /// <summary>Two embeddings of one run. A failed passage stays pending and the second one tries it again, so only its failures count.</summary>
        public static CollectionEmbeddingResult Add(CollectionEmbeddingResult first, CollectionEmbeddingResult? second) => second is null ? first : second with
        {
            Embedded = first.Embedded + second.Embedded,
            Reused = first.Reused + second.Reused,
            Tokens = first.Tokens + second.Tokens,
            Devices =
            [
                .. first.Devices.Concat(second.Devices).GroupBy(device => device.DeviceId, StringComparer.Ordinal).Select(group => group.Aggregate(
                    (one, other) => other with
                    {
                        Passages = one.Passages + other.Passages, Tokens = one.Tokens + other.Tokens, Busy = one.Busy + other.Busy,
                    })),
            ],
        };
    }

    /// <param name="provider">The provider.</param>
    /// <param name="store">The store.</param>
    /// <param name="progress">Shows the run, or null.</param>
    /// <param name="doneBefore">Passages the run embedded before.</param>
    /// <param name="stored">Set when this embeds a page and the run goes on.</param>
    private CollectionEmbedder Embedder(
        IEmbeddingProvider provider, IndexStoreBase store, IndexRunReporter? progress, long doneBefore, Action<CollectionEmbeddingResult>? stored) =>
        new(store, provider, new CollectionEmbedderOptions
        {
            Events = _options.Indexing.Runner.Events,
            TimeProvider = _options.Indexing.Runner.TimeProvider,
            AllowSpaceChange = _allowSpaceChange,
            Budget = _options.Indexing.Budget,
            Scheduler = _scheduler,
            Progress = progress,
            DoneBefore = doneBefore,
            MoreFollows = stored is not null,
            PageStored = stored,
        });

    /// <summary>The exception text may contain a path or a passage: only a code or the type is reported.</summary>
    private static string ErrorOf(Exception exception, CancellationToken cancellationToken) =>
        exception is OperationCanceledException && cancellationToken.IsCancellationRequested
            ? "Cancelled"
            : (exception as IEngineMessageException)?.ErrorCode ?? exception.GetType().Name;

    /// <summary>The documents are committed already: whatever happens here becomes a warning of the run.</summary>
    private async ValueTask<IndexRunResult> EmbedAsync(
        CollectionEmbedder embedder, string collectionId, IndexRunResult result, CancellationToken cancellationToken)
    {
        try
        {
            // On the thread pool: a local model may work synchronously.
            var embedded = await Task.Run(() => embedder.RunAsync(collectionId, result.Run.Id, cancellationToken), cancellationToken);
            return WithEmbeddings(result, embedded);
        }
        catch (Exception exception)
        {
            return result with { Warnings = [.. result.Warnings, Incomplete(ErrorOf(exception, cancellationToken))] };
        }
    }

    private static IndexRunResult WithEmbeddings(IndexRunResult result, CollectionEmbeddingResult embedded)
    {
        result = result with { Embeddings = embedded };
        return embedded.FirstError is { } error ? result with { Warnings = [.. result.Warnings, Incomplete(error.Code)] } : result;
    }

    private static EngineMessage Incomplete(string error) => EngineMessage.Create(EngineMessageCodes.EmbeddingIncomplete, ("Error", error));

    /// <summary>
    /// Builds the index of a collection again, next to the one in use, and swaps them when the new one is complete.
    /// <list type="bullet">
    /// <item>Searches use the old version until the swap (<see cref="SearchResult.State"/>), and then only the new one. The swap is one
    /// write in the store.</item>
    /// <item>It is one run in the journal and has the write lease until its end: other runs of the collection end Cancelled.</item>
    /// <item>Cancelled, failed or interrupted, it leaves the old version in use, and the next call goes on where it stopped.
    /// <see cref="RevertRebuildAsync"/> discards it instead.</item>
    /// <item>Facts of extractors and analyzers are made again. For every document whose content is the same, the facts the application wrote are
    /// copied, and so are the links it set; the other sets are pending (<see cref="RebuildResult.PendingFactSets"/>).</item>
    /// </list>
    /// </summary>
    /// <param name="collectionId">A collection of <see cref="SetCollection"/>.</param>
    /// <param name="storeId">Its store, with a <see cref="StoreSet"/>.</param>
    /// <param name="rebuild">Null: <see cref="EngineOptions.Rebuild"/>.</param>
    /// <param name="progress">Called on a thread-pool thread; the same steps go to the event sink.</param>
    /// <param name="cancellationToken">Cancels the rebuild before the swap.</param>
    public async ValueTask<RebuildResult> RebuildAsync(
        string collectionId,
        string? storeId = null,
        RebuildOptions? rebuild = null,
        IProgress<RebuildProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var collection = Find(collectionId, storeId);
        return await WithStoreAsync(
            storeId,
            (store, opened, token) => RunRebuildAsync(collection, store, opened, rebuild ?? _options.Rebuild, progress, token),
            cancellationToken);
    }

    /// <summary>
    /// Deletes the old version that <see cref="RebuildOptions.KeepPrevious"/> kept. Returns false when there is none. Fails with
    /// <see cref="EngineMessageCodes.IndexingElsewhere"/> while a run writes to the collection.
    /// </summary>
    public ValueTask<bool> ConfirmRebuildAsync(string collectionId, string? storeId = null, CancellationToken cancellationToken = default)
    {
        _ = Find(collectionId, storeId);
        return WithStoreAsync(storeId, (store, opened, token) => Rebuilder(store, opened).ConfirmAsync(collectionId, token), cancellationToken);
    }

    /// <summary>
    /// Takes a rebuild back: discards an unfinished one, otherwise puts the old version that <see cref="RebuildOptions.KeepPrevious"/>
    /// kept in use again. Returns false when there is neither. Fails with <see cref="EngineMessageCodes.IndexingElsewhere"/> while a run
    /// writes to the collection.
    /// </summary>
    public ValueTask<bool> RevertRebuildAsync(string collectionId, string? storeId = null, CancellationToken cancellationToken = default)
    {
        _ = Find(collectionId, storeId);
        return WithStoreAsync(storeId, (store, opened, token) => Rebuilder(store, opened).RevertAsync(collectionId, token), cancellationToken);
    }

    /// <summary>
    /// Where the passage of a stored reference is now. Passages move when a document changes or the collection is rebuilt
    /// (<see cref="IndexSwapped"/>).
    /// </summary>
    public ValueTask<PassageResolution> ResolvePassageAsync(
        PassageRef passage, string? storeId = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(passage);
        CollectionId.ThrowIfInvalid(passage.CollectionId);
        CheckStoreId(storeId);
        return WithStoreAsync(storeId, (store, _, token) => PassageResolver.ResolveAsync(store, passage, token), cancellationToken);
    }

    /// <summary>
    /// The collection id to read a collection's documents with, directly from the store (<see cref="IndexStoreBase.ListDocumentsAsync"/>):
    /// a rebuilt collection is stored under another id. It is valid until the next rebuild; never store it.
    /// </summary>
    public ValueTask<string> GetStoredCollectionIdAsync(
        string collectionId, string? storeId = null, CancellationToken cancellationToken = default)
    {
        CollectionId.ThrowIfInvalid(collectionId);
        CheckStoreId(storeId);
        return WithStoreAsync(storeId, (store, _, token) => CollectionVersions.ResolveAsync(store, collectionId, token), cancellationToken);
    }

    /// <summary>
    /// Reads lines of an indexed document from its source, for example a section (<see cref="DocumentSection.Lines"/>) or the surroundings of a
    /// passage (<see cref="DocumentChunk.Lines"/>). A large document is read only up to the last asked line. The source is read as it is now: when
    /// the document changed after the last run, the lines may no longer be those of its passages. Only documents of the index are read, so a key
    /// that the source selection or an ignore rule left out is never read.
    /// </summary>
    /// <param name="collectionId">A collection of <see cref="SetCollection"/>.</param>
    /// <param name="sourceId">One of its sources (<see cref="CollectionSource.Id"/>).</param>
    /// <param name="key">The key of the document in the source.</param>
    /// <param name="lines">1-based, inclusive; at most <see cref="SourceLines.MaxLines"/> lines.</param>
    /// <param name="storeId">Its store, with a <see cref="StoreSet"/>.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The lines, or null when the index has no such document.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The range starts before line 1, ends before it starts or is longer than <see cref="SourceLines.MaxLines"/>.</exception>
    /// <exception cref="ArgumentException">The collection is not set, or it has no source with this id.</exception>
    /// <exception cref="SourceReadException">
    /// The source cannot read the document (any more), or its content is no text (<see cref="EngineMessageCodes.DocumentNotText"/>).
    /// </exception>
    public ValueTask<SourceLines?> ReadLinesAsync(
        string collectionId, Guid sourceId, string key, LineRange lines, string? storeId = null, CancellationToken cancellationToken = default)
    {
        var collection = Find(collectionId, storeId);
        DocumentKey.ThrowIfInvalid(key);
        SourceLineReader.Check(lines);
        var source = collection.Sources.FirstOrDefault(candidate => candidate.Id == sourceId)
            ?? throw new ArgumentException("The collection has no source with this id.", nameof(sourceId));
        var bufferBytes = _options.Indexing.MaxBufferedBytes;
        return WithStoreAsync<SourceLines?>(
            storeId,
            async (store, _, token) =>
            {
                var storedId = await CollectionVersions.ResolveAsync(store, collectionId, token);
                if (await store.FindDocumentAsync(storedId, sourceId, key, token) is not { } document)
                {
                    return null;
                }
                var entry = new SourceEntry(key, document.ChangeToken) { Kind = document.Kind };
                return await SourceLineReader.ReadAsync(source.CreateConnector(), entry, lines, bufferBytes, token);
            },
            cancellationToken);
    }

    /// <summary>
    /// One page of the facts that match a query, in the order of their ids (<see cref="FactQuery.AfterId"/>). The ids of collections are those of
    /// the application, in the query, in the answer and in links, also after a rebuild. Give the collections the reader may see: a link that
    /// leads elsewhere is left out (<see cref="StoredFact.IsLinkHidden"/>). An index without facts gives an empty page.
    /// </summary>
    /// <param name="query">The conditions.</param>
    /// <param name="storeId">The store to ask, with a <see cref="StoreSet"/>.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <exception cref="ArgumentException">A condition is invalid, for example a kind that is too long or no collection.</exception>
    /// <exception cref="StoreFeatureNotSupportedException">The store keeps no facts (<see cref="StoreFeature.Facts"/>).</exception>
    public ValueTask<FactPage> FindFactsAsync(FactQuery query, string? storeId = null, CancellationToken cancellationToken = default)
    {
        CheckStoreId(storeId);
        return WithStoreAsync(storeId, (store, _, token) => FactReads.FindAsync(store, query, token), cancellationToken);
    }

    /// <summary>
    /// Follows relations from one or more things, level by level (<see cref="FactWalk"/>). The walk reads one state of a store with native read
    /// snapshots (<see cref="StoreCapabilities.ReadSnapshot"/>); with another store, writes during the walk may show in a part of it.
    /// </summary>
    /// <param name="walk">Where to start, what to follow and how far.</param>
    /// <param name="storeId">The store to ask, with a <see cref="StoreSet"/>.</param>
    /// <param name="cancellationToken">Cancels the walk.</param>
    /// <exception cref="ArgumentException">A value is out of its range, or a start is not in a collection of the filter.</exception>
    /// <exception cref="StoreFeatureNotSupportedException">The store keeps no facts (<see cref="StoreFeature.Facts"/>).</exception>
    public ValueTask<FactGraph> WalkFactsAsync(FactWalk walk, string? storeId = null, CancellationToken cancellationToken = default)
    {
        CheckStoreId(storeId);
        return WithStoreAsync(storeId, (store, _, token) => FactReads.WalkAsync(store, walk, token), cancellationToken);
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

    private CollectionSpec Find(string collectionId, string? storeId)
    {
        CollectionId.ThrowIfInvalid(collectionId);
        CheckStoreId(storeId);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _collections.GetValueOrDefault((storeId, collectionId))
                ?? throw new ArgumentException("The collection is not set.", nameof(collectionId));
        }
    }

    private CollectionRebuilder Rebuilder(IndexStoreBase store, EngineStoreOpenResult opened) =>
        new(store, opened, _journal, _options.Indexing, _scheduler);

    private async ValueTask<RebuildResult> RunRebuildAsync(
        CollectionSpec collection,
        IndexStoreBase store,
        EngineStoreOpenResult opened,
        RebuildOptions rebuild,
        IProgress<RebuildProgress>? progress,
        CancellationToken cancellationToken)
    {
        string[] others =
            [.. Collections.Where(other => other.StoreId == collection.StoreId && other.Id != collection.Id).Select(other => other.Id)];
        if (rebuild.Embeddings is null && _embeddings is not null)
        {
            rebuild = rebuild with { Embeddings = _embeddings, AllowSpaceChange = rebuild.AllowSpaceChange || _allowSpaceChange };
        }
        var rebuilder = Rebuilder(store, opened);
        var result = await rebuilder.RunAsync(collection.Id, collection.Sources, rebuild, others, progress, cancellationToken);
        if (opened.RebuildRequired && rebuilder.IsStoreCurrent)
        {
            _rebuildRequired = false;
            Stores?.MarkRebuilt(collection.StoreId!);
        }
        return result;
    }

    private ValueTask<T> WithStoreAsync<T>(
        string? storeId, Func<IndexStoreBase, EngineStoreOpenResult, CancellationToken, ValueTask<T>> work, CancellationToken cancellationToken) =>
        WorkAsync(
            async token =>
            {
                using var lease = Stores is null ? null : await Stores.OpenAsync(storeId!, token);
                return await work(lease?.Store ?? Store!, lease?.Opened ?? _opened!, token);
            },
            cancellationToken);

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
