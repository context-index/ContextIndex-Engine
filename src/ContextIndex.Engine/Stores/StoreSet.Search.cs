// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Collections.Concurrent;
using System.Globalization;
using ContextIndex.Engine.Events;
using ContextIndex.Engine.Searching;

namespace ContextIndex.Engine.Stores;

public sealed partial class StoreSet
{
    /// <summary>
    /// One search over several stores. Every store ranks its own passages; then
    /// <list type="bullet">
    /// <item>vector hits of the same embedding model are merged by their score, which is the order one store with all documents would
    /// give. Scores of different models are not comparable: each model has a ranking of its own, and
    /// <see cref="StoreSetSearchResult.VectorModels"/> names the models;</item>
    /// <item>keyword hits are merged into one ranking by their rank in their store, because keyword scores of different stores are not
    /// comparable: first the best hit of every store, then the second ones. Hits of the same rank are ordered by their score, which only
    /// roughly says which store matched better. The keyword search so weighs as much as in one store;</item>
    /// <item>both are fused as in <see cref="HybridSearcher"/>. Equal scores are ordered by store id, document id and chunk id, so the
    /// order of <paramref name="targets"/> does not matter.</item>
    /// </list>
    /// A store that cannot be opened or fails is listed in <see cref="StoreSetSearchResult.Failures"/>; the others still answer.
    /// </summary>
    /// <param name="query">The query. Its collections are searched in every target without collections of its own.</param>
    /// <param name="targets">The stores to search; null: every registered store.</param>
    /// <param name="cancellationToken">Cancels the whole search.</param>
    public async ValueTask<StoreSetSearchResult> SearchAsync(
        SearchQuery query, IReadOnlyList<StoreTarget>? targets = null, CancellationToken cancellationToken = default)
    {
        HybridSearcher.Validate(query);
        var started = _options.TimeProvider.GetTimestamp();
        var stores = ResolveTargets(query, targets);
        var candidates = HybridSearcher.CandidatesOf(query);
        var embedders = new SharedEmbedders(_options.EmbedderFor, cancellationToken);
        // Runs again as often as a version that was searched is replaced meanwhile, as HybridSearcher does.
        while (true)
        {
            var (result, swapped) = await SearchOnceAsync(query, stores, candidates, embedders, cancellationToken);
            if (!swapped)
            {
                _options.Events?.Publish(new StageMeasured(
                    EngineStage.Search, _options.TimeProvider.GetElapsedTime(started), result.Hits.Count, MeasuredUnit.Results));
                return result;
            }
        }
    }

    /// <summary>Returns also whether passages are missing because another version of a collection came into use.</summary>
    private async ValueTask<(StoreSetSearchResult Result, bool Swapped)> SearchOnceAsync(
        SearchQuery query, Target[] stores, int candidates, SharedEmbedders embedders, CancellationToken cancellationToken)
    {
        var failures = new ConcurrentDictionary<int, EngineMessage>();
        var rankings = new StoreRankings?[stores.Length];
        await ForEachStoreAsync(
            Enumerable.Range(0, stores.Length),
            failures,
            stores,
            async (store, lease) => rankings[store] = await lease.Searcher.RankAsync(
                query,
                stores[store].Filter,
                candidates,
                collectionId => embedders.For(stores[store].StoreId, collectionId),
                cancellationToken),
            cancellationToken);

        var ranked = RankFusion.Fuse(MergeKeywordRankings(rankings, candidates), MergeVectorRankings(rankings, candidates));
        if (query.GroupByDocument)
        {
            ranked = RankFusion.GroupByDocument(ranked);
        }
        var (hits, next, swapped) = await ReadPageAsync(ranked, stores, rankings, failures, query.Offset, query.Limit, cancellationToken);
        var semanticUsed = rankings.Any(ranking => ranking is { Vectors.Count: > 0 });
        var result = new StoreSetSearchResult(hits, query.Mode == SearchMode.Hybrid && !semanticUsed ? SearchMode.Keyword : query.Mode)
        {
            HasMore = next < ranked.Count,
            VectorModels =
            [
                .. rankings.SelectMany(ranking => ranking?.Vectors ?? []).Where(vectors => vectors.Hits.Count > 0)
                    .Select(vectors => vectors.Model).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal),
            ],
            Warnings = CombineWarnings(rankings),
            State = rankings.Any(ranking => ranking?.Scope.State == IndexState.Rebuilding) ? IndexState.Rebuilding : IndexState.Current,
            Failures =
            [
                .. failures.OrderBy(failure => failure.Key)
                    .Select(failure => new StoreSearchFailure(stores[failure.Key].StoreId, failure.Value)),
            ],
        };
        return (result, swapped);
    }

    /// <summary>The searched stores ordered by store id: an index into them breaks ties.</summary>
    private Target[] ResolveTargets(SearchQuery query, IReadOnlyList<StoreTarget>? targets)
    {
        string[] registered;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            registered = [.. _entries.Keys];
        }
        targets ??= [.. registered.Select(storeId => new StoreTarget(storeId))];
        var resolved = new SortedDictionary<string, Target>(StringComparer.Ordinal);
        foreach (var target in targets)
        {
            ArgumentNullException.ThrowIfNull(target, nameof(targets));
            ArgumentException.ThrowIfNullOrEmpty(target.StoreId, nameof(targets));
            if (target.CollectionIds is { Count: 0 })
            {
                throw new ArgumentException("A searched store needs at least one collection.", nameof(targets));
            }
            foreach (var collectionId in target.CollectionIds ?? [])
            {
                CollectionId.ThrowIfInvalid(collectionId);
            }
            var filter = HybridSearcher.FilterOf(query, target.CollectionIds ?? query.CollectionIds);
            if (!resolved.TryAdd(target.StoreId, new Target(target.StoreId, filter)))
            {
                throw new ArgumentException("A store can be a target only once.", nameof(targets));
            }
        }
        return [.. resolved.Values];
    }

    /// <summary>
    /// Runs <paramref name="work"/> for every store, at most <see cref="StoreSetOptions.MaxOpenStores"/> at once. Every task holds one
    /// lease only, so searches cannot block each other. A failing store is recorded and does not stop the others.
    /// </summary>
    private async Task ForEachStoreAsync(
        IEnumerable<int> indexes,
        ConcurrentDictionary<int, EngineMessage> failures,
        Target[] stores,
        Func<int, StoreLease, Task> work,
        CancellationToken cancellationToken)
    {
        var parallel = new ParallelOptions { MaxDegreeOfParallelism = _options.MaxOpenStores, CancellationToken = cancellationToken };
        await Parallel.ForEachAsync(indexes, parallel, async (store, _) =>
        {
            try
            {
                using var lease = await OpenAsync(stores[store].StoreId, cancellationToken);
                await work(store, lease);
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested && !Volatile.Read(ref _disposed))
            {
                // The exception text may contain a path or the query: only a code or the type is reported.
                failures[store] = exception is IEngineMessageException engine
                    ? engine.EngineMessage
                    : EngineMessage.Create(EngineMessageCodes.StoreFailed, ("Error", exception.GetType().Name));
            }
        });
    }

    /// <summary>
    /// The keyword ranking of all stores: by rank in the store, then by score. As many candidates as of one store, like the vector
    /// rankings. The best candidates of a search with more of them begin with the same ones, so pages fit together.
    /// </summary>
    private static List<(int Store, KeywordHit Hit)> MergeKeywordRankings(StoreRankings?[] rankings, int candidates) =>
    [
        .. rankings.SelectMany((ranking, store) => (ranking?.Keyword ?? []).Select((hit, rank) => (Rank: rank, Store: store, Hit: hit)))
            .OrderBy(entry => entry.Rank).ThenByDescending(entry => entry.Hit.Score).ThenBy(entry => entry.Store).ThenBy(entry => entry.Hit.ChunkId)
            .Take(candidates)
            .Select(entry => (entry.Store, entry.Hit)),
    ];

    /// <summary>One ranking per embedding model: the best candidates of all stores by their exact score.</summary>
    private static IEnumerable<IReadOnlyList<(int Store, VectorHit Hit)>> MergeVectorRankings(StoreRankings?[] rankings, int candidates)
    {
        var models = new SortedDictionary<string, List<(int Store, VectorHit Hit)>>(StringComparer.Ordinal);
        for (var store = 0; store < rankings.Length; store++)
        {
            foreach (var (model, hits) in rankings[store]?.Vectors ?? [])
            {
                if (!models.TryGetValue(model, out var merged))
                {
                    models[model] = merged = [];
                }
                foreach (var hit in hits)
                {
                    merged.Add((store, hit));
                }
            }
        }
        foreach (var merged in models.Values)
        {
            yield return
            [
                .. merged.OrderByDescending(entry => entry.Hit.Score).ThenBy(entry => entry.Store).ThenBy(entry => entry.Hit.ChunkId)
                    .Take(candidates),
            ];
        }
    }

    private static List<EngineMessage> CombineWarnings(StoreRankings?[] rankings)
    {
        var combined = new List<EngineMessage>();
        long withoutModel = 0;
        foreach (var warning in rankings.SelectMany(ranking => ranking?.Warnings ?? []))
        {
            if (warning.Code == EngineMessageCodes.SemanticSearchUnavailable)
            {
                withoutModel += long.Parse(warning.Args["Count"], CultureInfo.InvariantCulture);
            }
            else if (combined.TrueForAll(other => other.ToString() != warning.ToString()))
            {
                combined.Add(warning);
            }
        }
        if (withoutModel > 0)
        {
            combined.Insert(0, EngineMessage.Create(EngineMessageCodes.SemanticSearchUnavailable, ("Count", withoutModel)));
        }
        return combined;
    }

    /// <summary>As in <see cref="HybridSearcher"/>; the passages of a store that fails now are left out and the next ones move up.</summary>
    private async ValueTask<(List<StoreSetHit> Hits, int Next, bool Swapped)> ReadPageAsync(
        List<FusedHit> ranked,
        Target[] stores,
        StoreRankings?[] rankings,
        ConcurrentDictionary<int, EngineMessage> failures,
        int offset,
        int limit,
        CancellationToken cancellationToken)
    {
        var hits = new List<StoreSetHit>(limit);
        var next = offset;
        var swapped = false;
        while (hits.Count < limit && next < ranked.Count)
        {
            var batch = ranked.GetRange(next, Math.Min(limit - hits.Count, ranked.Count - next));
            next += batch.Count;
            var found = new ConcurrentDictionary<FusedHit, SearchHit>();
            int[] involved = [.. batch.Select(hit => hit.Store).Distinct().Where(store => !failures.ContainsKey(store))];
            await ForEachStoreAsync(
                involved,
                failures,
                stores,
                async (store, lease) =>
                {
                    var own = batch.FindAll(hit => hit.Store == store);
                    var scope = rankings[store]!.Scope;
                    var read = await lease.Searcher.ReadHitsAsync(own, stores[store].Filter, scope, ranked[0].Score, cancellationToken);
                    foreach (var (hit, passage) in read)
                    {
                        found[hit] = passage;
                    }
                    if (read.Count < own.Count && await scope.HasMovedAsync(lease.Store, cancellationToken))
                    {
                        Volatile.Write(ref swapped, true);
                    }
                },
                cancellationToken);
            foreach (var hit in batch)
            {
                if (found.TryGetValue(hit, out var passage))
                {
                    hits.Add(new StoreSetHit(stores[hit.Store].StoreId, passage));
                }
            }
        }
        return (hits, next, swapped);
    }

    private sealed record Target(string StoreId, SearchFilter Filter);

    /// <summary>Embeds the query once per model for all stores of one search.</summary>
    private sealed class SharedEmbedders(Func<string, string, QueryEmbedder?> embedderFor, CancellationToken cancellationToken)
    {
        private readonly ConcurrentDictionary<string, Lazy<Task<ReadOnlyMemory<float>>>> _vectors = new(StringComparer.Ordinal);

        public QueryEmbedder? For(string storeId, string collectionId)
        {
            if (embedderFor(storeId, collectionId) is not { } embedder)
            {
                return null;
            }
            return embedder with
            {
                EmbedAsync = (text, _) =>
                {
                    var vector = _vectors.GetOrAdd(embedder.Model, _ => new Lazy<Task<ReadOnlyMemory<float>>>(
                        async () => await embedder.EmbedAsync(text, cancellationToken)));
                    return new ValueTask<ReadOnlyMemory<float>>(vector.Value);
                },
            };
        }
    }
}
