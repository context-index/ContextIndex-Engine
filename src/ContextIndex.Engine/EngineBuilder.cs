// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Analysis;
using ContextIndex.Engine.Embeddings;
using ContextIndex.Engine.Events;
using ContextIndex.Engine.Facts;
using ContextIndex.Engine.Indexing;
using ContextIndex.Engine.Rebuilding;
using ContextIndex.Engine.Resources;
using ContextIndex.Engine.Runs;
using ContextIndex.Engine.Searching;
using ContextIndex.Engine.Storage;
using ContextIndex.Engine.Stores;

namespace ContextIndex.Engine;

/// <summary>Options of an <see cref="IndexEngine"/>.</summary>
public sealed record EngineOptions
{
    /// <summary>Options of the index runs.</summary>
    public IndexPipelineOptions Indexing { get; init; } = new();

    /// <summary>
    /// Options of the search in the store of <see cref="EngineBuilder.UseStore"/>. A <see cref="StoreSet"/> has its own
    /// (<see cref="StoreSetOptions"/>).
    /// </summary>
    public HybridSearchOptions Search { get; init; } = new();

    /// <summary>When and how collections are rebuilt (<see cref="IndexEngine.RebuildAsync"/>).</summary>
    public RebuildOptions Rebuild { get; init; } = new();
}

/// <summary>
/// Composes an <see cref="IndexEngine"/>: one store (<see cref="UseStore"/>) or several (<see cref="UseStores"/>), and the
/// host's ports. A builder opens one engine.
/// </summary>
public sealed class EngineBuilder
{
    private readonly EngineOptions _options;
    private IndexStoreBase? _store;
    private StoreOpenMode _mode;
    private StoreUpgradePolicy _policy = StoreUpgradePolicy.AllowUpgrades;
    private StoreSet? _stores;
    private IRunJournal _journal = new InMemoryRunJournal();
    private IWriteLease? _writeLease;
    private IEngineEventSink? _events;
    private IResourceBudget? _budget;
    private readonly List<IDocumentAnalyzer> _analyzers = [];
    private readonly List<IFactExtractor> _extractors = [];
    private IEmbeddingProvider? _embeddings;
    private bool _allowSpaceChange;
    private IEmbeddingScheduler? _scheduler;
    private bool _used;

    private EngineBuilder(EngineOptions options) => _options = options;

    /// <summary>Starts the composition of an engine.</summary>
    public static EngineBuilder Create(EngineOptions? options = null) => new(options ?? new EngineOptions());

    /// <summary>
    /// The store of the index, not yet open. The engine opens it and disposes it.
    /// </summary>
    /// <param name="store">The store.</param>
    /// <param name="mode"><see cref="StoreOpenMode.ReadOnly"/> implies <see cref="StoreUpgradePolicy.NoUpgrades"/>, whatever <paramref name="policy"/> is.</param>
    /// <param name="policy">Whether the store may create or reset its schema. Default: <see cref="StoreUpgradePolicy.AllowUpgrades"/>.</param>
    public EngineBuilder UseStore(IndexStoreBase store, StoreOpenMode mode = StoreOpenMode.ReadWrite, StoreUpgradePolicy policy = StoreUpgradePolicy.AllowUpgrades)
    {
        ArgumentNullException.ThrowIfNull(store);
        _store = store;
        _mode = mode;
        _policy = policy;
        return this;
    }

    /// <summary>Several stores, for example one per subject. The engine disposes the set.</summary>
    public EngineBuilder UseStores(StoreSet stores)
    {
        ArgumentNullException.ThrowIfNull(stores);
        _stores = stores;
        return this;
    }

    /// <summary>Where the index runs are recorded. Default: in memory, so the history ends with the engine.</summary>
    public EngineBuilder UseRunJournal(IRunJournal journal)
    {
        ArgumentNullException.ThrowIfNull(journal);
        _journal = journal;
        return this;
    }

    /// <summary>
    /// Adds analyzers to <see cref="IndexPipelineOptions.Analyzers"/>, for example <c>DocumentAnalyzers.Default</c> of the package
    /// <c>ContextIndex.Engine.Analyzers.Documents</c>. An analyzer added later replaces an earlier one for the kinds both read.
    /// </summary>
    public EngineBuilder AddAnalyzers(IEnumerable<IDocumentAnalyzer> analyzers)
    {
        ArgumentNullException.ThrowIfNull(analyzers);
        _analyzers.AddRange(analyzers);
        return this;
    }

    /// <summary>
    /// Adds extractors to <see cref="IndexPipelineOptions.FactExtractors"/>: the index runs store the facts they find with the documents
    /// (<see cref="IndexEngine.FindFactsAsync"/>). Every extractor needs an id of its own.
    /// </summary>
    public EngineBuilder AddFactExtractors(IEnumerable<IFactExtractor> extractors)
    {
        ArgumentNullException.ThrowIfNull(extractors);
        _extractors.AddRange(extractors);
        return this;
    }

    /// <summary>Replaces <see cref="IndexPipelineOptions.WriteLease"/>.</summary>
    public EngineBuilder UseWriteLease(IWriteLease lease)
    {
        ArgumentNullException.ThrowIfNull(lease);
        _writeLease = lease;
        return this;
    }

    /// <summary>
    /// Receives the events of the engine. A <see cref="StoreSet"/> reports opening and searching to
    /// <see cref="StoreSetOptions.Events"/>.
    /// </summary>
    public EngineBuilder UseEvents(IEngineEventSink events)
    {
        ArgumentNullException.ThrowIfNull(events);
        _events = events;
        return this;
    }

    /// <summary>
    /// Replaces <see cref="IndexPipelineOptions.Budget"/>: limits and pauses the index runs, and pauses the embedding after them and in a
    /// rebuild. An embedding provider gets its limits through its own options; give it the same budget.
    /// </summary>
    public EngineBuilder UseResourceBudget(IResourceBudget budget)
    {
        ArgumentNullException.ThrowIfNull(budget);
        _budget = budget;
        return this;
    }

    /// <summary>
    /// Turns on search by meaning; without it the engine searches by words only.
    /// <list type="bullet">
    /// <item><see cref="IndexEngine.SyncAsync"/> gives the pending passages their vectors after a completed run. When that fails, the run
    /// stays completed: the result has the warning <see cref="EngineMessageCodes.EmbeddingIncomplete"/>, the passages stay pending, and the
    /// next call tries them again.</item>
    /// <item>The search in the store of <see cref="UseStore"/> embeds queries with the provider (it replaces
    /// <see cref="HybridSearchOptions.EmbedderFor"/>). A <see cref="StoreSet"/> has its own <see cref="StoreSetOptions.EmbedderFor"/>.</item>
    /// </list>
    /// </summary>
    /// <param name="provider">The model. It stays the caller's: dispose it after the engine.</param>
    /// <param name="allowSpaceChange">See <see cref="CollectionEmbedderOptions.AllowSpaceChange"/>.</param>
    public EngineBuilder UseEmbeddings(IEmbeddingProvider provider, bool allowSpaceChange = false)
    {
        ArgumentNullException.ThrowIfNull(provider);
        CollectionEmbedder.ThrowIfOtherFormat(provider);
        _embeddings = provider;
        _allowSpaceChange = allowSpaceChange;
        return this;
    }

    /// <summary>
    /// Spreads the embedding after a run and in a rebuild over several devices (<see cref="CollectionEmbedderOptions.Scheduler"/>). It needs a provider
    /// that can open them (<see cref="IEmbeddingPoolSource"/>), such as <c>OnnxEmbeddingProvider</c>; another one works as before. Queries do not
    /// use the pool. Without this call there is none.
    /// </summary>
    public EngineBuilder UseEmbeddingScheduler(IEmbeddingScheduler scheduler)
    {
        ArgumentNullException.ThrowIfNull(scheduler);
        _scheduler = scheduler;
        return this;
    }

    /// <summary>
    /// Opens the store and marks the runs a dead process left behind as interrupted. The stores of a set open when they are needed.
    /// When this fails, the store is disposed.
    /// </summary>
    /// <exception cref="ArgumentException">Two producers of facts have the same id, or an id or a version of one is invalid.</exception>
    public async ValueTask<IndexEngine> OpenAsync(CancellationToken cancellationToken = default)
    {
        if (_used || (_store is null) == (_stores is null))
        {
            throw new InvalidOperationException("An engine needs either one store or a store set, and a builder opens one engine.");
        }
        _used = true;
        var options = _options with
        {
            Indexing = _options.Indexing with
            {
                Analyzers = [.. _options.Indexing.Analyzers, .. _analyzers],
                FactExtractors = [.. _options.Indexing.FactExtractors, .. _extractors],
                WriteLease = _writeLease ?? _options.Indexing.WriteLease,
                Budget = _budget ?? _options.Indexing.Budget,
                Runner = _options.Indexing.Runner with { Events = _events ?? _options.Indexing.Runner.Events },
            },
            Search = _options.Search with { Events = _events ?? _options.Search.Events },
        };
        if (_embeddings is not null)
        {
            var embedder = _embeddings.ToQueryEmbedder();
            options = options with { Search = options.Search with { EmbedderFor = _ => embedder } };
        }
        try
        {
            IndexPipeline.CheckFactProducers(options.Indexing);
            var opened = _store is null
                ? null
                : await EngineStoreOpener.OpenAsync(
                    _store, new EngineStoreOpenOptions { Mode = _mode, Policy = _policy }, options.Indexing.Runner.Events, cancellationToken);
            await new IndexRunner(_journal, options.Indexing.Runner).RecoverStaleRunsAsync(cancellationToken);
            return new IndexEngine(options, _store, opened, _stores, _journal, _embeddings, _allowSpaceChange, _scheduler);
        }
        catch
        {
            if (_store is not null)
            {
                await _store.DisposeAsync();
            }
            throw;
        }
    }
}
