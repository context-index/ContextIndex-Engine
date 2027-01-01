// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Embeddings;
using ContextIndex.Engine.Events;
using ContextIndex.Engine.Rebuilding;
using ContextIndex.Engine.Storage;
using ContextIndex.Engine.Text;
using ContextIndex.Engine.Vectors;

namespace ContextIndex.Engine.Searching;

/// <summary>Embeds queries with one model. <paramref name="Model"/> is the name the store keeps the passage vectors under.</summary>
/// <param name="Model">The name the store keeps the passage vectors under.</param>
/// <param name="EmbedAsync">Embeds a query text; the vectors must come from the same model as the passage vectors.</param>
public sealed record QueryEmbedder(string Model, Func<string, CancellationToken, ValueTask<ReadOnlyMemory<float>>> EmbedAsync);

/// <summary>Options of <see cref="HybridSearcher"/>.</summary>
public sealed record HybridSearchOptions
{
    /// <summary>The embedding model of a collection, or null when it has none. Default: no collection has one.</summary>
    public Func<string, QueryEmbedder?> EmbedderFor { get; init; } = static _ => null;

    /// <summary>
    /// Turns the query into keyword terms. It must normalise words like the indexed <see cref="DocumentChunk.SearchText"/>. The default
    /// removes Arabic marks (<see cref="KeywordText"/>) and splits the text into words.
    /// </summary>
    public Func<string, IReadOnlyList<string>> KeywordTerms { get; init; } =
        static text => QueryTerms.Split(KeywordText.Normalize(text));

    /// <summary>
    /// The beginnings of words to search for besides <see cref="KeywordTerms"/> (<see cref="KeywordQuery.PrefixTerms"/>), for example the last
    /// word while the user still types it. They need the same normalisation. Default: none.
    /// </summary>
    public Func<string, IReadOnlyList<string>> KeywordPrefixTerms { get; init; } = static _ => [];

    /// <summary>
    /// Whether common words of a query are left out of the keyword search, unless it has no others. True (default): a hybrid search
    /// leaves out words that are in more than a tenth of the passages (<see cref="KeywordQuery.LeaveOutCommonTerms"/>), and every search those
    /// of <see cref="IsCommonTerm"/>. False: every word is searched.
    /// </summary>
    public bool LeaveOutCommonTerms { get; init; } = true;

    /// <summary>
    /// Says of a term of <see cref="KeywordTerms"/> that it is common, for example with a list of stop words of the application. It gets the
    /// term as <see cref="KeywordTerms"/> returned it: by default in the case the user typed. Such a term is left out of every keyword and
    /// hybrid search, also where the store would not find it common; when all terms are common and there are no
    /// <see cref="KeywordPrefixTerms"/>, all are searched. It is not asked about beginnings of words. Not used when
    /// <see cref="LeaveOutCommonTerms"/> is false. Default: null, no such words. The engine has no list of its own.
    /// </summary>
    public Func<string, bool>? IsCommonTerm { get; init; }

    /// <summary>Options of the in-memory vector indexes (stores without native vector search).</summary>
    public InMemoryVectorIndexOptions VectorIndex { get; init; } = InMemoryVectorIndexOptions.Default;

    /// <summary>The in-memory vector indexes are registered here, so they unload when idle or under memory pressure.</summary>
    public VectorIndexTrimmer? Trimmer { get; init; }

    /// <summary>Receives one <see cref="StageMeasured"/> per answered search.</summary>
    public IEngineEventSink? Events { get; init; }

    /// <summary>The clock; replaced in tests.</summary>
    public TimeProvider TimeProvider { get; init; } = TimeProvider.System;
}

/// <summary>
/// Keyword, semantic and hybrid search over one store.
/// <list type="bullet">
/// <item>Both searches run at the same time and are fused by rank (reciprocal rank fusion). Collections with different embedding
/// models are ranked per model, because their vector scores are not comparable.</item>
/// <item>A hybrid search leaves out words that are in more than a tenth of the passages (<see cref="KeywordQuery.LeaveOutCommonTerms"/>),
/// unless the query has no others or some passages can be found by keywords only. <see cref="HybridSearchOptions.LeaveOutCommonTerms"/>
/// turns it off, <see cref="HybridSearchOptions.IsCommonTerm"/> adds words of the application.</item>
/// <item>The order is stable: equal scores are ordered by document id, then by passage id, and inside the keyword and the vector ranking by
/// passage id. The same index and query always give the same order, whatever the order of the collections.</item>
/// <item>Vectors are ranked by the store when <see cref="StoreFeature.VectorSearch"/> is callable, otherwise in memory
/// (<see cref="InMemoryVectorIndex"/>).</item>
/// <item>A missing model or a failing embedder does not fail the search: the result has a warning, and a hybrid search uses
/// keywords only.</item>
/// <item>A collection that is being rebuilt is searched in its old version until the new one is complete. A search during which the
/// version changes runs again in the version in use then, as often as that happens, so it never mixes two versions and never answers
/// from one that was deleted under it.</item>
/// <item>A passage that was deleted or no longer passes the filter when its text is read is left out; the next one moves up.</item>
/// </list>
/// </summary>
public sealed class HybridSearcher : IDisposable
{
    /// <summary>Most candidates each ranking contributes.</summary>
    private const int MaxCandidates = 600;

    private readonly IndexStoreBase _store;
    private readonly HybridSearchOptions _options;
    private readonly Lock _gate = new();
    private readonly Dictionary<(string Collection, string Model), InMemoryVectorIndex> _indexes = [];

    /// <summary>The version of every searched collection, as the last search found it.</summary>
    private readonly Dictionary<string, string> _versions = new(StringComparer.Ordinal);
    private bool _disposed;

    /// <summary>Creates a searcher over an open store. The store is not disposed with it.</summary>
    public HybridSearcher(IndexStoreBase store, HybridSearchOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        _store = store;
        _options = options ?? new HybridSearchOptions();
    }

    /// <summary>Answers a query. A failing semantic search becomes a warning of the result; the keyword hits are still returned.</summary>
    public async ValueTask<SearchResult> SearchAsync(SearchQuery query, CancellationToken cancellationToken = default)
    {
        Validate(query);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed), this);
        var started = _options.TimeProvider.GetTimestamp();
        var filter = FilterOf(query, query.CollectionIds);
        while (true)
        {
            var (result, swapped) = await SearchOnceAsync(query, filter, cancellationToken);
            if (!swapped)
            {
                _options.Events?.Publish(new StageMeasured(
                    EngineStage.Search, _options.TimeProvider.GetElapsedTime(started), result.Hits.Count, MeasuredUnit.Results));
                return result;
            }
        }
    }

    /// <summary>
    /// Returns also whether passages are missing because another version of a collection came into use; then the search runs again, as
    /// often as that happens (see the remarks of <c>RankAsync</c>).
    /// </summary>
    private async ValueTask<(SearchResult Result, bool Swapped)> SearchOnceAsync(
        SearchQuery query, SearchFilter filter, CancellationToken cancellationToken)
    {
        var rankings = await RankAsync(query, filter, CandidatesOf(query), _options.EmbedderFor, cancellationToken);
        var (keyword, vectors, warnings) = rankings;
        var ranked = RankFusion.Fuse([.. keyword.Select(hit => (0, hit))], vectors.Select(ranking => (IReadOnlyList<(int, VectorHit)>)[.. ranking.Hits.Select(hit => (0, hit))]));
        if (query.GroupByDocument)
        {
            ranked = RankFusion.GroupByDocument(ranked);
        }
        var (hits, next, missing) = await ReadPageAsync(ranked, filter, rankings.Scope, query.Offset, query.Limit, cancellationToken);
        var result = new SearchResult(hits, query.Mode == SearchMode.Hybrid && vectors.Count == 0 ? SearchMode.Keyword : query.Mode)
        {
            HasMore = next < ranked.Count,
            Warnings = warnings,
            State = rankings.Scope.State,
        };
        return (result, missing && await rankings.Scope.HasMovedAsync(_store, cancellationToken));
    }

    internal static SearchFilter FilterOf(SearchQuery query, IReadOnlyList<string> collectionIds) =>
        new([.. collectionIds.Distinct(StringComparer.Ordinal)])
        {
            SourceIds = query.SourceIds,
            Kinds = query.Kinds,
            Languages = query.Languages,
            KeyPrefix = query.KeyPrefix,
            KeyPrefixRecursive = query.KeyPrefixRecursive,
        };

    /// <summary>How many candidates each ranking contributes to a page.</summary>
    internal static int CandidatesOf(SearchQuery query) => Math.Min(MaxCandidates, (query.Offset + query.Limit) * 4 + 20);

    /// <summary>
    /// The rankings of this store before they are fused, all from versions that were still in use when the ranking ended. The query is
    /// valid.
    /// </summary>
    /// <remarks>
    /// A version that was replaced meanwhile may have been deleted under the search, and its ranking would be empty or short, so the
    /// ranking runs again in the version in use now. There is no fixed number of attempts: on a busy computer several rebuilds can finish
    /// during one search, and giving up after a few attempts answered from a deleted version as if it were complete. Each further
    /// attempt follows a swap that happened during the previous one, so there are at most as many as swaps.
    /// </remarks>
    internal async ValueTask<StoreRankings> RankAsync(
        SearchQuery query, SearchFilter filter, int candidates, Func<string, QueryEmbedder?> embedderFor, CancellationToken cancellationToken)
    {
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var scope = await CollectionScope.ReadAsync(_store, filter.CollectionIds, cancellationToken);
            ForgetReplacedVersions(scope);
            var rankings = await RankAsync(query, filter, scope, candidates, embedderFor, cancellationToken);
            if (!await scope.HasMovedAsync(_store, cancellationToken))
            {
                return rankings;
            }
        }
    }

    private async ValueTask<StoreRankings> RankAsync(
        SearchQuery query,
        SearchFilter filter,
        CollectionScope scope,
        int candidates,
        Func<string, QueryEmbedder?> embedderFor,
        CancellationToken cancellationToken)
    {
        // A passage with only common words of the query would be moved above one that is found by its meaning alone.
        var withoutCommon = _options.LeaveOutCommonTerms && query.Mode == SearchMode.Hybrid && filter.CollectionIds.All(collectionId => embedderFor(collectionId) is not null);
        // Each search starts on its own thread-pool task: stores and local models may work synchronously.
        var keywordTask = query.Mode == SearchMode.Semantic
            ? Task.FromResult<IReadOnlyList<KeywordHit>>([])
            : Task.Run(() => KeywordSearchAsync(query, scope.Apply(filter), candidates, withoutCommon, cancellationToken), cancellationToken);
        var semanticTask = query.Mode == SearchMode.Keyword
            ? Task.FromResult(StoreRankings.None)
            : Task.Run(() => SemanticSearchAsync(query.Text, filter, scope, candidates, embedderFor, cancellationToken), cancellationToken);
        await Task.WhenAll(keywordTask, semanticTask);
        var (keyword, semantic) = (await keywordTask, await semanticTask);
        if (withoutCommon && (semantic.Warnings.Count > 0 || semantic.Vectors.Any(ranking => ranking.Hits.Count == 0)))
        {
            // Some passages cannot be found by meaning (a failing model, no vectors yet): every word counts for them.
            keyword = await KeywordSearchAsync(query, scope.Apply(filter), candidates, withoutCommon: false, cancellationToken);
        }
        return semantic with { Keyword = keyword, Scope = scope };
    }

    /// <summary>Releases the in-memory vector indexes.</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            Volatile.Write(ref _disposed, true);
            foreach (var index in _indexes.Values)
            {
                _options.Trimmer?.Unregister(index);
                index.Unload();
                index.Dispose();
            }
            _indexes.Clear();
        }
    }

    internal static void Validate(SearchQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentException.ThrowIfNullOrWhiteSpace(query.Text, nameof(query));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(query.Text.Length, SearchQuery.MaxTextLength, nameof(query));
        ArgumentNullException.ThrowIfNull(query.CollectionIds, nameof(query));
        if (query.CollectionIds.Count == 0)
        {
            throw new ArgumentException("A search needs at least one collection.", nameof(query));
        }
        foreach (var collectionId in query.CollectionIds)
        {
            CollectionId.ThrowIfInvalid(collectionId);
        }
        if (query.KeyPrefix is not null)
        {
            DocumentKey.ThrowIfInvalid(query.KeyPrefix);
        }
        foreach (var kind in query.Kinds ?? [])
        {
            if (DocumentKind.Validate(kind) is { } reason)
            {
                throw new EngineValidationException(reason);
            }
        }
        if (!Enum.IsDefined(query.Mode))
        {
            throw new ArgumentOutOfRangeException(nameof(query), query.Mode, "Unknown search mode.");
        }
        ArgumentOutOfRangeException.ThrowIfNegative(query.Offset, nameof(query));
        ArgumentOutOfRangeException.ThrowIfLessThan(query.Limit, 1, nameof(query));
        ArgumentOutOfRangeException.ThrowIfGreaterThan((long)query.Offset + query.Limit, SearchQuery.MaxWindow, nameof(query));
    }

    private async Task<IReadOnlyList<KeywordHit>> KeywordSearchAsync(
        SearchQuery query, SearchFilter filter, int limit, bool withoutCommon, CancellationToken cancellationToken) =>
        await _store.KeywordSearchAsync(
            CreateKeywordQuery(query.Text, filter) with
            {
                Language = query.TextLanguage,
                Limit = limit,
                LeaveOutCommonTerms = withoutCommon,
            },
            cancellationToken);

    private KeywordQuery CreateKeywordQuery(string text, SearchFilter filter)
    {
        var terms = _options.KeywordTerms(text);
        var prefixTerms = _options.KeywordPrefixTerms(text);
        if (_options is { LeaveOutCommonTerms: true, IsCommonTerm: { } isCommon })
        {
            IReadOnlyList<string> others = [.. terms.Where(term => !isCommon(term))];
            // A beginning without a word (the text ends with a space) finds nothing: it is no reason to leave out all terms.
            terms = others.Count > 0 || prefixTerms.Any(term => QueryTerms.Split(term).Count > 0) ? others : terms;
        }
        return new KeywordQuery(text, terms, filter) { PrefixTerms = prefixTerms };
    }

    private async Task<StoreRankings> SemanticSearchAsync(
        string text,
        SearchFilter filter,
        CollectionScope scope,
        int limit,
        Func<string, QueryEmbedder?> embedderFor,
        CancellationToken cancellationToken)
    {
        var warnings = new List<EngineMessage>();
        // Ordered by model: the order of the rankings never depends on the order of the collections.
        var models = new SortedDictionary<string, (QueryEmbedder Embedder, List<string> Collections)>(StringComparer.Ordinal);
        var withoutModel = 0;
        foreach (var collectionId in filter.CollectionIds)
        {
            if (embedderFor(collectionId) is not { } embedder)
            {
                withoutModel++;
                continue;
            }
            // Vectors of another model would just not be found: say so instead of answering with nothing.
            if (await VectorSpaceGuard.ReadStoredAsync(_store, scope.StoredIds[collectionId], cancellationToken) is { } stored && stored != embedder.Model)
            {
                warnings.Add(EngineMessage.Create(
                    EngineMessageCodes.SemanticSearchFailed, ("Model", embedder.Model), ("Error", EngineMessageCodes.VectorSpaceMismatch)));
                continue;
            }
            if (!models.TryGetValue(embedder.Model, out var group))
            {
                models[embedder.Model] = group = (embedder, []);
            }
            group.Collections.Add(scope.StoredIds[collectionId]);
        }
        if (withoutModel > 0)
        {
            warnings.Add(EngineMessage.Create(EngineMessageCodes.SemanticSearchUnavailable, ("Count", withoutModel)));
        }

        var rankings = new List<(string Model, IReadOnlyList<VectorHit> Hits)>();
        foreach (var (model, (embedder, collections)) in models)
        {
            try
            {
                var vector = await embedder.EmbedAsync(text, cancellationToken);
                rankings.Add((model, await RankVectorsAsync(
                    new VectorQuery(model, vector, limit, filter with { CollectionIds = collections }), cancellationToken)));
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested && exception is StoreFailureException or EmbeddingException or not IEngineMessageException)
            {
                // The exception text may contain a path or the query: only its type is reported.
                warnings.Add(EngineMessage.Create(
                    EngineMessageCodes.SemanticSearchFailed, ("Model", model), ("Error", (exception as IEngineMessageException)?.ErrorCode ?? exception.GetType().Name)));
            }
        }
        return new StoreRankings([], rankings, warnings);
    }

    private async ValueTask<IReadOnlyList<VectorHit>> RankVectorsAsync(VectorQuery query, CancellationToken cancellationToken)
    {
        if (_store.Capabilities.IsCallable(StoreFeature.VectorSearch))
        {
            return await _store.SearchVectorsAsync(query, cancellationToken);
        }
        var hits = new List<VectorHit>();
        foreach (var collectionId in query.Filter.CollectionIds)
        {
            hits.AddRange(await IndexOf(collectionId, query.Model).SearchAsync(query.Vector, query.Limit, query.Filter, cancellationToken));
        }
        return [.. hits.OrderByDescending(hit => hit.Score).ThenBy(hit => hit.ChunkId).Take(query.Limit)];
    }

    /// <summary>Releases the vectors of versions that are no longer in use.</summary>
    private void ForgetReplacedVersions(CollectionScope scope)
    {
        lock (_gate)
        {
            foreach (var (collectionId, storedId) in scope.StoredIds)
            {
                _versions[collectionId] = storedId;
            }
            foreach (var key in _indexes.Keys.Where(key => !_versions.ContainsValue(key.Collection)).ToArray())
            {
                _indexes.Remove(key, out var index);
                _options.Trimmer?.Unregister(index!);
                index!.Retire();
            }
        }
    }

    private InMemoryVectorIndex IndexOf(string collectionId, string model)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!_indexes.TryGetValue((collectionId, model), out var index))
            {
                _indexes[(collectionId, model)] = index = new InMemoryVectorIndex(_store, collectionId, model, _options.VectorIndex);
                _options.Trimmer?.Register(index);
            }
            return index;
        }
    }

    /// <summary>
    /// Reads up to <paramref name="limit"/> passages from rank <paramref name="offset"/> on. Returns also the rank after the last one
    /// used, and whether a passage was gone.
    /// </summary>
    private async ValueTask<(List<SearchHit> Hits, int Next, bool Missing)> ReadPageAsync(
        List<FusedHit> ranked, SearchFilter filter, CollectionScope scope, int offset, int limit, CancellationToken cancellationToken)
    {
        var hits = new List<SearchHit>(limit);
        var next = offset;
        var missing = false;
        while (hits.Count < limit && next < ranked.Count)
        {
            var batch = ranked.GetRange(next, Math.Min(limit - hits.Count, ranked.Count - next));
            next += batch.Count;
            var read = await ReadHitsAsync(batch, filter, scope, ranked[0].Score, cancellationToken);
            missing |= read.Count < batch.Count;
            hits.AddRange(read.Select(hit => hit.Passage));
        }
        return (hits, next, missing);
    }

    /// <summary>Reads the passages of <paramref name="batch"/>, in its order, without those that are gone or no longer pass the filter.</summary>
    internal async ValueTask<List<(FusedHit Hit, SearchHit Passage)>> ReadHitsAsync(
        List<FusedHit> batch, SearchFilter filter, CollectionScope scope, double bestScore, CancellationToken cancellationToken)
    {
        var chunks = (await _store.GetChunksAsync([.. batch.Select(hit => hit.ChunkId)], cancellationToken))
            .ToDictionary(chunk => chunk.Id);
        var documents = (await _store.GetDocumentsAsync([.. batch.Select(hit => hit.DocumentId).Distinct()], cancellationToken))
            .ToDictionary(document => document.Id);
        var passages = new List<(FusedHit, SearchHit)>(batch.Count);
        foreach (var hit in batch)
        {
            if (chunks.TryGetValue(hit.ChunkId, out var chunk)
                && documents.TryGetValue(hit.DocumentId, out var document)
                && chunk.DocumentId == document.Id
                && scope.CollectionOf(document.CollectionId) is { } collectionId
                && Passes(document with { CollectionId = collectionId }, filter))
            {
                passages.Add((hit, CreateHit(hit, chunk, document with { CollectionId = collectionId }, bestScore)));
            }
        }
        return passages;
    }

    /// <summary>Checked again on the document read last: nothing outside the filter is returned, whatever the store found.</summary>
    private static bool Passes(StoredDocument document, SearchFilter filter) =>
        filter.CollectionIds.Contains(document.CollectionId, StringComparer.Ordinal)
        && (filter.SourceIds is null || filter.SourceIds.Contains(document.SourceId))
        && (filter.KeyPrefix is null || DocumentKey.MatchesPrefix(document.Key, filter.KeyPrefix, filter.KeyPrefixRecursive))
        && (filter.Kinds is null || filter.Kinds.Contains(document.Kind, StringComparer.Ordinal))
        && (filter.Languages is null
            || (document.Language is { } language && filter.Languages.Contains(language, StringComparer.Ordinal)));

    private static SearchHit CreateHit(FusedHit hit, StoredChunk chunk, StoredDocument document, double bestScore)
    {
        var passage = new PassageRef(document.CollectionId, document.SourceId, document.Key, chunk.Ordinal, chunk.TextHash);
        var citation = new Citation(passage, document.Kind)
        {
            Title = document.Title,
            HeadingPath = chunk.HeadingPath,
            Lines = chunk.Lines,
            Page = chunk.Page,
        };
        return new SearchHit(citation, chunk.Text)
        {
            DocumentId = document.Id,
            ChunkId = chunk.Id,
            Score = hit.Score / bestScore,
            MatchedBy = (hit.KeywordScore, hit.VectorScore) switch
            {
                (not null, not null) => SearchMode.Hybrid,
                (not null, null) => SearchMode.Keyword,
                _ => SearchMode.Semantic,
            },
            KeywordScore = hit.KeywordScore,
            VectorScore = hit.VectorScore,
            OtherMatchesInDocument = hit.OtherMatches,
            PagesWithoutTextLayer = document.PagesWithoutTextLayer,
        };
    }
}

/// <summary>What one store found: its keyword ranking and one vector ranking per embedding model.</summary>
internal sealed record StoreRankings(
    IReadOnlyList<KeywordHit> Keyword,
    IReadOnlyList<(string Model, IReadOnlyList<VectorHit> Hits)> Vectors,
    IReadOnlyList<EngineMessage> Warnings)
{
    public static readonly StoreRankings None = new([], [], []);

    /// <summary>The versions of the collections that were searched; their passages are read from the same ones.</summary>
    public CollectionScope Scope { get; init; } = CollectionScope.Empty;
}
