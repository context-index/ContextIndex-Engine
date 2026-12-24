// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Analysis;
using ContextIndex.Engine.Embeddings;
using ContextIndex.Engine.Events;
using ContextIndex.Engine.Facts;
using ContextIndex.Engine.Indexing;
using ContextIndex.Engine.Rebuilding;
using ContextIndex.Engine.Runs;
using ContextIndex.Engine.Storage;
using ContextIndex.Engine.Text;

namespace ContextIndex.Engine;

/// <summary>
/// Builds the index of one collection in one call, for a build tool, a test or an index that ships with an application: sources,
/// analyzers, chunking, optional embeddings, store. For an index that is searched and kept up to date use <see cref="EngineBuilder"/>.
/// <para>The collection appears in searches when it is complete, also when the store has an older version of it
/// (<see cref="IndexEngine.RebuildAsync"/>). The same sources and settings give the same documents and passages in the same
/// order.</para>
/// </summary>
public sealed class IndexBuilder
{
    private readonly string _collectionId;
    private readonly EngineOptions _options;
    private readonly List<CollectionSource> _sources = [];
    private readonly List<IDocumentAnalyzer> _analyzers = [];
    private readonly List<IFactExtractor> _extractors = [];
    private ChunkerOptions? _chunking;
    private RebuildOptions _rebuild;
    private IndexStoreBase? _store;
    private IRunJournal _journal = new InMemoryRunJournal();
    private IWriteLease? _writeLease;
    private IEngineEventSink? _events;
    private bool _used;

    private IndexBuilder(string collectionId, EngineOptions options)
    {
        _collectionId = collectionId;
        _options = options;
        _rebuild = options.Rebuild;
    }

    /// <summary>Starts the composition. <paramref name="options"/> supplies what the other methods do not set.</summary>
    public static IndexBuilder Create(string collectionId, EngineOptions? options = null)
    {
        CollectionId.ThrowIfInvalid(collectionId);
        return new IndexBuilder(collectionId, options ?? new EngineOptions());
    }

    /// <summary>Adds a folder (<see cref="Files.FileSource"/>) or a connector (<see cref="ConnectorSource"/>).</summary>
    public IndexBuilder AddSource(CollectionSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        _sources.Add(source);
        return this;
    }

    /// <summary>Adds analyzers, as <see cref="EngineBuilder.AddAnalyzers"/> does.</summary>
    public IndexBuilder AddAnalyzers(IEnumerable<IDocumentAnalyzer> analyzers)
    {
        ArgumentNullException.ThrowIfNull(analyzers);
        _analyzers.AddRange(analyzers);
        return this;
    }

    /// <summary>Adds extractors of facts, as <see cref="EngineBuilder.AddFactExtractors"/> does.</summary>
    public IndexBuilder AddFactExtractors(IEnumerable<IFactExtractor> extractors)
    {
        ArgumentNullException.ThrowIfNull(extractors);
        _extractors.AddRange(extractors);
        return this;
    }

    /// <summary>Cuts the text of every source this way, in place of its own <see cref="CollectionSource.Chunking"/>.</summary>
    public IndexBuilder UseChunking(ChunkerOptions chunking)
    {
        ArgumentNullException.ThrowIfNull(chunking);
        _chunking = chunking;
        return this;
    }

    /// <summary>Gives every passage a vector. Without it the index is searched by words only. The provider stays the caller's.</summary>
    public IndexBuilder UseEmbeddings(IEmbeddingProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        _rebuild = _rebuild with { Embeddings = provider };
        return this;
    }

    /// <summary>The store, not yet open. The builder opens it; it stays open and the caller's, who disposes it.</summary>
    public IndexBuilder UseStore(IndexStoreBase store)
    {
        ArgumentNullException.ThrowIfNull(store);
        _store = store;
        return this;
    }

    /// <summary>Where the run is recorded. Default: nowhere after the build.</summary>
    public IndexBuilder UseRunJournal(IRunJournal journal)
    {
        ArgumentNullException.ThrowIfNull(journal);
        _journal = journal;
        return this;
    }

    /// <summary>Replaces <see cref="IndexPipelineOptions.WriteLease"/>.</summary>
    public IndexBuilder UseWriteLease(IWriteLease lease)
    {
        ArgumentNullException.ThrowIfNull(lease);
        _writeLease = lease;
        return this;
    }

    /// <summary>Receives the events of the build.</summary>
    public IndexBuilder UseEvents(IEngineEventSink events)
    {
        ArgumentNullException.ThrowIfNull(events);
        _events = events;
        return this;
    }

    /// <summary>
    /// Opens the store and builds the index. A store that cannot be opened throws; everything later is in the result. The index is
    /// complete and in use only when <see cref="RebuildResult.IsSwapped"/> is true. A build with the same store goes on where a cancelled
    /// or interrupted one stopped. A builder builds once.
    /// </summary>
    /// <param name="progress">Called on a thread-pool thread.</param>
    /// <param name="cancellationToken">Cancels the build; an older version of the index stays in use.</param>
    public async ValueTask<RebuildResult> BuildAsync(
        IProgress<RebuildProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        IndexPipeline.Validate(_sources);
        if (_used || _store is null)
        {
            throw new InvalidOperationException("An index builder needs a store and builds once.");
        }
        _used = true;
        var indexing = _options.Indexing with
        {
            Analyzers = [.. _options.Indexing.Analyzers, .. _analyzers],
            FactExtractors = [.. _options.Indexing.FactExtractors, .. _extractors],
            WriteLease = _writeLease ?? _options.Indexing.WriteLease,
            Runner = _options.Indexing.Runner with { Events = _events ?? _options.Indexing.Runner.Events },
        };
        IndexPipeline.CheckFactProducers(indexing);
        var opened = await EngineStoreOpener.OpenAsync(_store, null, indexing.Runner.Events, cancellationToken);
        await new IndexRunner(_journal, indexing.Runner).RecoverStaleRunsAsync(cancellationToken);
        IReadOnlyList<CollectionSource> sources =
            _chunking is null ? _sources : [.. _sources.Select(source => source with { Chunking = _chunking })];
        return await new CollectionRebuilder(_store, opened, _journal, indexing)
            .RunAsync(_collectionId, sources, _rebuild, [], progress, cancellationToken);
    }
}
