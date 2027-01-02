// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Numerics;
using System.Runtime.InteropServices;
using ContextIndex.Engine.Events;
using ContextIndex.Engine.Storage;

namespace ContextIndex.Engine.Vectors;

/// <summary>Options of <see cref="InMemoryVectorIndex"/>.</summary>
public sealed record InMemoryVectorIndexOptions
{
    /// <summary>The default options.</summary>
    public static InMemoryVectorIndexOptions Default { get; } = new();

    /// <summary>
    /// Candidates re-ranked with float32 vectors per requested hit. The int8 ranking picks
    /// <c>max(limit × RerankFactor, MinRerankCandidates)</c> candidates; 0 turns re-ranking off.
    /// </summary>
    public int RerankFactor { get; init; } = 4;

    /// <summary>Smallest number of candidates that are re-ranked.</summary>
    public int MinRerankCandidates { get; init; } = 32;

    /// <summary>Time without a search after which <see cref="InMemoryVectorIndex.UnloadIfIdle"/> drops the vectors.</summary>
    public TimeSpan IdleTimeout { get; init; } = TimeSpan.FromMinutes(10);

    /// <summary>The clock; replaced in tests.</summary>
    public TimeProvider TimeProvider { get; init; } = TimeProvider.System;

    /// <summary>
    /// After this many incremental refreshes the next refresh is a full load. It bounds how long a change that adds no vector is
    /// missed when no re-ranked candidate reveals it (a document rewritten with the same content but another kind or language).
    /// </summary>
    public int FullReloadAfterRefreshes { get; init; } = 64;

    /// <summary>
    /// Receives <see cref="StoreFeatureUnavailable"/> once per store when a feature the index would use is off: reading vectors by
    /// chunk id (no re-rank) or the generation counter (the index then cannot see the store's changes until it is unloaded).
    /// </summary>
    public IEngineEventSink? Events { get; init; }

    /// <summary>A memory limit shared with other indexes; null: no limit.</summary>
    public VectorMemoryBudget? Budget { get; init; }
}

/// <summary>Why vector indexes are asked to release memory.</summary>
public enum VectorIndexTrimReason
{
    /// <summary>Only indexes unused for their idle timeout unload.</summary>
    Idle,

    /// <summary>The process is under memory pressure: every index unloads.</summary>
    MemoryPressure,
}

/// <summary>
/// The engine's default vector search: ranks the vectors of one collection and one model in memory.
/// <list type="bullet">
/// <item>Vectors are loaded lazily on the first search (<see cref="IndexStoreBase.LoadVectorsAsync"/>, or paged reads), normalised
/// and kept as int8 with one scale per vector; a search scores every allowed vector with SIMD int8 dot products.</item>
/// <item>The best candidates are re-ranked with their float32 vectors (<see cref="IndexStoreBase.GetVectorsAsync"/>, optional
/// feature <see cref="StoreFeature.VectorRead"/>), so returned scores are exact cosine similarities.</item>
/// <item>When the store's generation moved, the next search refreshes incrementally: it reads only the vectors after the highest
/// loaded chunk id (stores never reuse chunk ids). It reloads fully when a vector may have been stored for a lower chunk id (a
/// chunk below the highest loaded id was still pending at the last refresh, or the generation moved during it), when re-ranking
/// finds a candidate deleted or changed (its document, kind or language; the search then runs once more), after
/// <see cref="InMemoryVectorIndexOptions.FullReloadAfterRefreshes"/> refreshes, and when the store cannot read vectors by chunk
/// id.</item>
/// <item><see cref="UnloadIfIdle"/>, <see cref="Trim"/> and <see cref="VectorIndexTrimmer"/> drop the vectors after an idle time or
/// under memory pressure; the next search loads again.</item>
/// </list>
/// Searches read an immutable snapshot without locks; loads and refreshes are serialised.
/// </summary>
public sealed class InMemoryVectorIndex : IDisposable
{
    private const int PageSize = 1_000;

    private readonly IndexStoreBase _store;
    private readonly InMemoryVectorIndexOptions _options;
    private readonly SemaphoreSlim _loadGate = new(1, 1);
    private Snapshot? _snapshot;
    private long _lastUsedUtcTicks;
    private int _fullLoads;
    private int _incrementalRefreshes;
    private volatile bool _disposed;

    /// <summary>Creates an index for one collection and one embedding model. The vectors are loaded by the first search.</summary>
    public InMemoryVectorIndex(IndexStoreBase store, string collectionId, string model, InMemoryVectorIndexOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        CollectionId.ThrowIfInvalid(collectionId);
        ArgumentException.ThrowIfNullOrEmpty(model);
        options ??= InMemoryVectorIndexOptions.Default;
        ArgumentOutOfRangeException.ThrowIfNegative(options.RerankFactor, nameof(options));
        ArgumentOutOfRangeException.ThrowIfNegative(options.MinRerankCandidates, nameof(options));
        ArgumentOutOfRangeException.ThrowIfLessThan(options.IdleTimeout, TimeSpan.Zero, nameof(options));
        ArgumentOutOfRangeException.ThrowIfNegative(options.FullReloadAfterRefreshes, nameof(options));
        ArgumentNullException.ThrowIfNull(options.TimeProvider, nameof(options));
        _store = store;
        _options = options;
        Collection = collectionId;
        Model = model;
        Touch();
    }

    /// <summary>The collection the index covers.</summary>
    public string Collection { get; }

    /// <summary>The embedding model the index covers.</summary>
    public string Model { get; }

    /// <summary>Number of vectors in the loaded snapshot (0 when nothing is loaded).</summary>
    public int Count => Volatile.Read(ref _snapshot)?.Count ?? 0;

    /// <summary>True while vectors are loaded.</summary>
    public bool IsLoaded => Volatile.Read(ref _snapshot) is not null;

    /// <summary>Store generation the loaded snapshot belongs to, or null when nothing is loaded.</summary>
    public long? LoadedGeneration => Volatile.Read(ref _snapshot)?.Generation;

    /// <summary>Vectors skipped at load because their dimension differs from the first vector's.</summary>
    public int SkippedVectors => Volatile.Read(ref _snapshot)?.Skipped ?? 0;

    /// <summary>Approximate managed memory of the loaded snapshot in bytes (0 when nothing is loaded).</summary>
    public long LoadedBytes => Volatile.Read(ref _snapshot)?.ApproximateBytes ?? 0;

    /// <summary>Full loads since construction (diagnostics and tests).</summary>
    public int FullLoads => Volatile.Read(ref _fullLoads);

    /// <summary>Incremental refreshes since construction (diagnostics and tests).</summary>
    public int IncrementalRefreshes => Volatile.Read(ref _incrementalRefreshes);

    /// <summary>
    /// The best <paramref name="limit"/> vectors for <paramref name="query"/> that pass <paramref name="filter"/> (the collection is
    /// fixed by this index; <see cref="SearchFilter.CollectionIds"/> is ignored). Highest score first, ties by chunk id.
    /// </summary>
    public async ValueTask<IReadOnlyList<VectorHit>> SearchAsync(
        ReadOnlyMemory<float> query, int limit, SearchFilter? filter = null, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        if (query.IsEmpty)
        {
            throw new ArgumentException("The query vector is empty.", nameof(query));
        }
        Touch();
        _options.Budget?.Touch(this);
        // The snapshot has no keys: the store says which documents have the prefix.
        HashSet<long>? prefixed = null;
        if (filter?.KeyPrefix is { } keyPrefix)
        {
            prefixed = [.. await _store.FindDocumentIdsAsync(Collection, keyPrefix, filter.KeyPrefixRecursive, cancellationToken)];
            if (prefixed.Count == 0)
            {
                return [];
            }
        }
        var predicate = CreatePredicate(filter, prefixed);
        var rerank = _options.RerankFactor > 0 && _store.Capabilities.IsCallable(StoreFeature.VectorRead);
        if (_options.RerankFactor > 0 && !rerank)
        {
            StoreFeatureNotices.ReportOnce(_store, StoreFeature.VectorRead, _options.Events);
        }
        if (!_store.Capabilities.IsCallable(StoreFeature.Generation))
        {
            StoreFeatureNotices.ReportOnce(_store, StoreFeature.Generation, _options.Events);
        }
        for (var attempt = 0; ; attempt++)
        {
            var snapshot = await GetCurrentSnapshotAsync(cancellationToken);
            if (snapshot.Count == 0)
            {
                return [];
            }
            if (query.Length != snapshot.Dimensions)
            {
                throw new ArgumentException(
                    $"The query has {query.Length} dimensions; the vectors of the index have {snapshot.Dimensions}.", nameof(query));
            }
            var quantizedQuery = new sbyte[snapshot.Dimensions];
            if (!Quantize(query.Span, quantizedQuery, out var queryScale))
            {
                return [];
            }
            var candidates = rerank ? Math.Max(limit * _options.RerankFactor, Math.Max(limit, _options.MinRerankCandidates)) : limit;
            var ranked = Rank(snapshot, quantizedQuery, queryScale, candidates, predicate, cancellationToken);
            if (!rerank)
            {
                return ranked.Count > limit ? ranked[..limit] : ranked;
            }
            var reranked = await RerankAsync(snapshot, query, ranked, limit, cancellationToken);
            if (reranked is not null || attempt > 0)
            {
                return reranked ?? [];
            }
            // A candidate was deleted or changed since the load: reload fully and search once more.
            Interlocked.CompareExchange(ref _snapshot, snapshot with { NeedsFullReload = true }, snapshot);
        }
    }

    /// <summary>Drops the loaded vectors; the next search loads again.</summary>
    public void Unload() => Publish(null);

    /// <summary>Drops the loaded vectors when no search ran for <see cref="InMemoryVectorIndexOptions.IdleTimeout"/>.</summary>
    public bool UnloadIfIdle()
    {
        if (!IsLoaded)
        {
            return false;
        }
        var idleFor = _options.TimeProvider.GetUtcNow().UtcTicks - Volatile.Read(ref _lastUsedUtcTicks);
        if (idleFor < _options.IdleTimeout.Ticks)
        {
            return false;
        }
        Unload();
        return true;
    }

    /// <summary>Releases memory for <paramref name="reason"/>; returns true when the vectors were dropped.</summary>
    public bool Trim(VectorIndexTrimReason reason)
    {
        if (reason == VectorIndexTrimReason.Idle)
        {
            return UnloadIfIdle();
        }
        var loaded = IsLoaded;
        Unload();
        return loaded;
    }

    /// <summary>Releases the vectors.</summary>
    public void Dispose()
    {
        _disposed = true;
        _loadGate.Dispose();
        Unload();
    }

    /// <summary>As <see cref="Dispose"/>, but searches that still use the index can end.</summary>
    internal void Retire()
    {
        _disposed = true;
        Unload();
    }

    /// <summary>Called by the budget, which holds its lock and does the counting.</summary>
    internal void Drop() => Volatile.Write(ref _snapshot, null);

    private void Publish(Snapshot? next)
    {
        if (_options.Budget is { } budget)
        {
            // A load that ends after Dispose must not stay in the budget.
            budget.Update(this, _disposed ? 0 : next?.ApproximateBytes ?? 0, () => Volatile.Write(ref _snapshot, _disposed ? null : next));
        }
        else
        {
            Volatile.Write(ref _snapshot, next);
        }
    }

    private void Touch() => Volatile.Write(ref _lastUsedUtcTicks, _options.TimeProvider.GetUtcNow().UtcTicks);

    private async ValueTask<Snapshot> GetCurrentSnapshotAsync(CancellationToken cancellationToken)
    {
        var generation = await CurrentGenerationAsync(cancellationToken);
        var snapshot = Volatile.Read(ref _snapshot);
        if (IsCurrent(snapshot, generation))
        {
            return snapshot!;
        }
        await _loadGate.WaitAsync(cancellationToken);
        try
        {
            snapshot = Volatile.Read(ref _snapshot);
            if (IsCurrent(snapshot, generation))
            {
                return snapshot!;
            }
            var canRefresh = snapshot is not null && !snapshot.NeedsFullReload && !snapshot.MayHaveGaps && generation is not null
                && snapshot.RefreshesSinceLoad < _options.FullReloadAfterRefreshes
                && _store.Capabilities.IsCallable(StoreFeature.VectorRead);
            Snapshot next;
            if (canRefresh)
            {
                next = await RefreshAsync(snapshot!, generation!.Value, cancellationToken);
                Interlocked.Increment(ref _incrementalRefreshes);
            }
            else
            {
                next = await LoadAsync(generation ?? 0, cancellationToken);
                Interlocked.Increment(ref _fullLoads);
            }
            Publish(next);
            return next;
        }
        finally
        {
            _loadGate.Release();
        }
    }

    private static bool IsCurrent(Snapshot? snapshot, long? generation) =>
        snapshot is not null && !snapshot.NeedsFullReload && (generation is null || snapshot.Generation == generation);

    private async ValueTask<long?> CurrentGenerationAsync(CancellationToken cancellationToken) =>
        _store.Capabilities.IsCallable(StoreFeature.Generation)
            ? await _store.GetGenerationAsync(Collection, cancellationToken)
            : null;

    private async ValueTask<Snapshot> LoadAsync(long generation, CancellationToken cancellationToken)
    {
        // Pending chunks are read first: a chunk that is pending now and gets its vector during the load may lie below the highest
        // loaded id; the snapshot then forces a full reload at the next generation change.
        var firstPending = await FirstPendingChunkIdAsync(cancellationToken);
        var builder = new SnapshotBuilder();
        if (_store.Capabilities.IsCallable(StoreFeature.BulkVectorLoad))
        {
            await foreach (var vector in _store.LoadVectorsAsync(Collection, Model, cancellationToken))
            {
                builder.Add(vector);
            }
        }
        else
        {
            await ReadPagesAsync(builder, afterChunkId: null, cancellationToken);
        }
        return builder.Build(generation, firstPending, await MovedDuringAsync(generation, cancellationToken));
    }

    private async ValueTask<Snapshot> RefreshAsync(Snapshot previous, long generation, CancellationToken cancellationToken)
    {
        var firstPending = await FirstPendingChunkIdAsync(cancellationToken);
        var builder = new SnapshotBuilder(previous);
        await ReadPagesAsync(builder, previous.MaxChunkId, cancellationToken);
        return builder.Build(generation, firstPending, await MovedDuringAsync(generation, cancellationToken)) with
        {
            RefreshesSinceLoad = previous.RefreshesSinceLoad + 1,
        };
    }

    private async ValueTask ReadPagesAsync(SnapshotBuilder builder, long? afterChunkId, CancellationToken cancellationToken)
    {
        var cursor = afterChunkId;
        do
        {
            var page = await _store.ReadVectorsAsync(Collection, Model, cursor, PageSize, cancellationToken);
            foreach (var vector in page.Items)
            {
                builder.Add(vector);
            }
            cursor = page.NextCursor;
        }
        while (cursor is not null);
    }

    private async ValueTask<long?> FirstPendingChunkIdAsync(CancellationToken cancellationToken)
    {
        var page = await _store.GetPendingEmbeddingsPageAsync(Collection, Model, afterChunkId: null, limit: 1, cancellationToken);
        return page.Items.Count == 0 ? null : page.Items[0].ChunkId;
    }

    private async ValueTask<bool> MovedDuringAsync(long generation, CancellationToken cancellationToken) =>
        await CurrentGenerationAsync(cancellationToken) is { } now && now != generation;

    /// <summary>
    /// Scores <paramref name="ranked"/> with their float32 vectors. Returns null when a candidate no longer exists or its document,
    /// kind or language changed since the snapshot was loaded.
    /// </summary>
    private async ValueTask<List<VectorHit>?> RerankAsync(
        Snapshot snapshot, ReadOnlyMemory<float> query, List<VectorHit> ranked, int limit, CancellationToken cancellationToken)
    {
        if (ranked.Count == 0)
        {
            return ranked;
        }
        var stored = await _store.GetVectorsAsync(Collection, Model, [.. ranked.Select(hit => hit.ChunkId)], cancellationToken);
        var byId = new Dictionary<long, StoredVector>(stored.Count);
        foreach (var vector in stored)
        {
            byId[vector.ChunkId] = vector;
        }
        var queryNorm = Norm(query.Span);
        var hits = new List<VectorHit>(ranked.Count);
        foreach (var candidate in ranked)
        {
            if (!byId.TryGetValue(candidate.ChunkId, out var vector) || !snapshot.Matches(candidate.ChunkId, vector))
            {
                return null;
            }
            if (vector.Vector.Length != query.Length)
            {
                continue;
            }
            var norm = Norm(vector.Vector.Span);
            if (norm == 0 || queryNorm == 0)
            {
                continue;
            }
            var score = DotFloat(query.Span, vector.Vector.Span) / (queryNorm * norm);
            hits.Add(new VectorHit(candidate.ChunkId, vector.DocumentId, vector.SourceId, vector.Kind, score));
        }
        hits.Sort(static (x, y) => y.Score != x.Score ? y.Score.CompareTo(x.Score) : x.ChunkId.CompareTo(y.ChunkId));
        return hits.Count > limit ? hits[..limit] : hits;
    }

    private static Func<Snapshot, int, bool>? CreatePredicate(SearchFilter? filter, HashSet<long>? documentIds)
    {
        if (filter is null || (filter.SourceIds is null && filter.Kinds is null && filter.Languages is null && documentIds is null))
        {
            return null;
        }
        var sources = filter.SourceIds is null ? null : new HashSet<Guid>(filter.SourceIds);
        var kinds = filter.Kinds is null ? null : new HashSet<string>(filter.Kinds, StringComparer.Ordinal);
        var languages = filter.Languages is null ? null : new HashSet<string>(filter.Languages, StringComparer.Ordinal);
        return (snapshot, i) =>
            (documentIds is null || documentIds.Contains(snapshot.DocumentIds[i]))
            && (sources is null || sources.Contains(snapshot.SourceIds[i]))
            && (kinds is null || kinds.Contains(snapshot.Kinds[i]))
            && (languages is null || (snapshot.Languages[i] is { } language && languages.Contains(language)));
    }

    private static List<VectorHit> Rank(
        Snapshot snapshot, sbyte[] query, float queryScale, int limit, Func<Snapshot, int, bool>? predicate,
        CancellationToken cancellationToken)
    {
        // Min-heap of the best hits so far: the root is the worst kept hit (lowest score, then highest chunk id).
        var heap = new PriorityQueue<int, (float Score, long ChunkId)>(limit + 1, WorstFirst.Instance);
        var dimensions = snapshot.Dimensions;
        var data = snapshot.Data;
        for (var i = 0; i < snapshot.Count; i++)
        {
            if ((i & 4095) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }
            if (predicate is not null && !predicate(snapshot, i))
            {
                continue;
            }
            var score = Dot(query, data.AsSpan(i * dimensions, dimensions)) * queryScale * snapshot.Scales[i];
            var key = (score, snapshot.ChunkIds[i]);
            if (heap.Count < limit)
            {
                heap.Enqueue(i, key);
            }
            else if (heap.TryPeek(out _, out var worst) && WorstFirst.Instance.Compare(key, worst) > 0)
            {
                heap.DequeueEnqueue(i, key);
            }
        }
        var hits = new List<VectorHit>(heap.Count);
        while (heap.TryDequeue(out var index, out var key))
        {
            hits.Add(new VectorHit(
                snapshot.ChunkIds[index], snapshot.DocumentIds[index], snapshot.SourceIds[index], snapshot.Kinds[index], key.Score));
        }
        hits.Reverse();
        return hits;
    }

    /// <summary>Normalises <paramref name="vector"/> to unit length and quantises it to int8 in [-127, 127].</summary>
    internal static bool Quantize(ReadOnlySpan<float> vector, Span<sbyte> target, out float scale)
    {
        double sumOfSquares = 0;
        foreach (var value in vector)
        {
            if (!float.IsFinite(value))
            {
                scale = 0;
                return false;
            }
            sumOfSquares += (double)value * value;
        }
        var norm = Math.Sqrt(sumOfSquares);
        if (norm == 0)
        {
            scale = 0;
            return false;
        }
        double maxAbs = 0;
        foreach (var value in vector)
        {
            maxAbs = Math.Max(maxAbs, Math.Abs(value / norm));
        }
        var step = maxAbs / 127.0;
        for (var i = 0; i < vector.Length; i++)
        {
            target[i] = (sbyte)Math.Clamp(Math.Round(vector[i] / norm / step), -127, 127);
        }
        scale = (float)step;
        return true;
    }

    /// <summary>Dot product of two int8 vectors with SIMD widening (products fit in 16 bits because values are in [-127, 127]).</summary>
    internal static int Dot(ReadOnlySpan<sbyte> left, ReadOnlySpan<sbyte> right)
    {
        var i = 0;
        var sum = 0;
        if (Vector.IsHardwareAccelerated && left.Length >= Vector<sbyte>.Count)
        {
            var accumulator = Vector<int>.Zero;
            var width = Vector<sbyte>.Count;
            for (; i <= left.Length - width; i += width)
            {
                Vector.Widen(new Vector<sbyte>(left[i..]), out Vector<short> leftLow, out Vector<short> leftHigh);
                Vector.Widen(new Vector<sbyte>(right[i..]), out Vector<short> rightLow, out Vector<short> rightHigh);
                Vector.Widen(leftLow * rightLow, out Vector<int> p0, out Vector<int> p1);
                Vector.Widen(leftHigh * rightHigh, out Vector<int> p2, out Vector<int> p3);
                accumulator += p0 + p1 + p2 + p3;
            }
            sum = Vector.Sum(accumulator);
        }
        for (; i < left.Length; i++)
        {
            sum += left[i] * right[i];
        }
        return sum;
    }

    /// <summary>Dot product of two float32 vectors in double precision.</summary>
    internal static double DotFloat(ReadOnlySpan<float> left, ReadOnlySpan<float> right)
    {
        double sum = 0;
        for (var i = 0; i < left.Length; i++)
        {
            sum += (double)left[i] * right[i];
        }
        return sum;
    }

    private static double Norm(ReadOnlySpan<float> vector) => Math.Sqrt(DotFloat(vector, vector));

    private sealed class WorstFirst : IComparer<(float Score, long ChunkId)>
    {
        public static readonly WorstFirst Instance = new();

        /// <summary>Negative when <paramref name="x"/> is worse than <paramref name="y"/>.</summary>
        public int Compare((float Score, long ChunkId) x, (float Score, long ChunkId) y)
        {
            var byScore = x.Score.CompareTo(y.Score);
            return byScore != 0 ? byScore : y.ChunkId.CompareTo(x.ChunkId);
        }
    }

    private sealed record Snapshot
    {
        public required long Generation { get; init; }

        public required int Dimensions { get; init; }

        public required int Count { get; init; }

        public required int Skipped { get; init; }

        public required sbyte[] Data { get; init; }

        public required float[] Scales { get; init; }

        /// <summary>Ascending (vectors arrive ordered by chunk id), so a candidate is found by binary search.</summary>
        public required long[] ChunkIds { get; init; }

        public required long[] DocumentIds { get; init; }

        public required Guid[] SourceIds { get; init; }

        public required string[] Kinds { get; init; }

        public required string?[] Languages { get; init; }

        /// <summary>The highest loaded chunk id, or null when nothing was loaded.</summary>
        public required long? MaxChunkId { get; init; }

        /// <summary>A vector may later be stored for a chunk id below <see cref="MaxChunkId"/>: refresh by a full load.</summary>
        public required bool MayHaveGaps { get; init; }

        /// <summary>Re-ranking found a deleted or changed candidate: the next search loads fully.</summary>
        public bool NeedsFullReload { get; init; }

        public int RefreshesSinceLoad { get; init; }

        public long ApproximateBytes =>
            Data.LongLength + Scales.LongLength * sizeof(float) + ChunkIds.LongLength * sizeof(long) * 2
            + SourceIds.LongLength * 16 + Kinds.LongLength * IntPtr.Size * 2;

        /// <summary>True when <paramref name="stored"/> still has the document, kind and language this snapshot holds.</summary>
        public bool Matches(long chunkId, StoredVector stored)
        {
            var i = Array.BinarySearch(ChunkIds, 0, Count, chunkId);
            return i >= 0
                && DocumentIds[i] == stored.DocumentId
                && SourceIds[i] == stored.SourceId
                && string.Equals(Kinds[i], stored.Kind, StringComparison.Ordinal)
                && string.Equals(Languages[i], stored.Language, StringComparison.Ordinal);
        }
    }

    private sealed class SnapshotBuilder
    {
        private readonly List<sbyte> _data = [];
        private readonly List<float> _scales = [];
        private readonly List<long> _chunkIds = [];
        private readonly List<long> _documentIds = [];
        private readonly List<Guid> _sourceIds = [];
        private readonly List<string> _kinds = [];
        private readonly List<string?> _languages = [];
        private readonly Dictionary<string, string> _strings = new(StringComparer.Ordinal);
        private int _dimensions;
        private int _skipped;
        private long? _maxChunkId;
        private sbyte[] _buffer = [];

        public SnapshotBuilder()
        {
        }

        /// <summary>Starts from <paramref name="previous"/> (incremental refresh: new vectors are appended).</summary>
        public SnapshotBuilder(Snapshot previous)
        {
            _dimensions = previous.Dimensions;
            _buffer = new sbyte[_dimensions];
            _skipped = previous.Skipped;
            _maxChunkId = previous.MaxChunkId;
            _data.AddRange(previous.Data);
            _scales.AddRange(previous.Scales);
            _chunkIds.AddRange(previous.ChunkIds);
            _documentIds.AddRange(previous.DocumentIds);
            _sourceIds.AddRange(previous.SourceIds);
            foreach (var kind in previous.Kinds)
            {
                _kinds.Add(Intern(kind));
            }
            foreach (var language in previous.Languages)
            {
                _languages.Add(language is null ? null : Intern(language));
            }
        }

        public void Add(StoredVector vector)
        {
            if (_maxChunkId is { } max && vector.ChunkId <= max)
            {
                return;
            }
            _maxChunkId = vector.ChunkId;
            if (_dimensions == 0)
            {
                _dimensions = vector.Vector.Length;
                _buffer = new sbyte[_dimensions];
            }
            if (vector.Vector.Length != _dimensions || !Quantize(vector.Vector.Span, _buffer, out var scale))
            {
                _skipped++;
                return;
            }
            _data.AddRange(_buffer);
            _scales.Add(scale);
            _chunkIds.Add(vector.ChunkId);
            _documentIds.Add(vector.DocumentId);
            _sourceIds.Add(vector.SourceId);
            _kinds.Add(Intern(vector.Kind));
            _languages.Add(vector.Language is null ? null : Intern(vector.Language));
        }

        public Snapshot Build(long generation, long? firstPendingChunkId, bool generationMovedDuringBuild) => new()
        {
            Generation = generation,
            Dimensions = _dimensions,
            Count = _scales.Count,
            Skipped = _skipped,
            Data = [.. CollectionsMarshal.AsSpan(_data)],
            Scales = [.. _scales],
            ChunkIds = [.. _chunkIds],
            DocumentIds = [.. _documentIds],
            SourceIds = [.. _sourceIds],
            Kinds = [.. _kinds],
            Languages = [.. _languages],
            MaxChunkId = _maxChunkId,
            MayHaveGaps = generationMovedDuringBuild
                || (firstPendingChunkId is { } pending && _maxChunkId is { } max && pending < max),
        };

        private string Intern(string value)
        {
            if (!_strings.TryGetValue(value, out var interned))
            {
                _strings[value] = interned = value;
            }
            return interned;
        }
    }
}

/// <summary>
/// Releases the memory of registered <see cref="InMemoryVectorIndex"/>es: on every tick of its timer it unloads idle
/// indexes, and every index when the process is under memory pressure (the GC's memory load reached its high-load threshold, or the
/// host's own signal). Hosts may also call <see cref="Trim"/> from their own memory notifications.
/// </summary>
public sealed class VectorIndexTrimmer : IDisposable
{
    private readonly Lock _gate = new();
    private readonly List<InMemoryVectorIndex> _indexes = [];
    private readonly Func<bool> _isUnderMemoryPressure;
    private ITimer? _timer;

    /// <summary>Creates a trimmer; it unloads the registered indexes when memory is short.</summary>
    /// <param name="isUnderMemoryPressure">The host's pressure signal; default: the GC reports a memory load at or above its high threshold.</param>
    public VectorIndexTrimmer(Func<bool>? isUnderMemoryPressure = null) =>
        _isUnderMemoryPressure = isUnderMemoryPressure ?? IsGcMemoryLoadHigh;

    /// <summary>Adds an index to the ones that are unloaded.</summary>
    public void Register(InMemoryVectorIndex index)
    {
        ArgumentNullException.ThrowIfNull(index);
        lock (_gate)
        {
            if (!_indexes.Contains(index))
            {
                _indexes.Add(index);
            }
        }
    }

    /// <summary>Removes an index.</summary>
    public void Unregister(InMemoryVectorIndex index)
    {
        lock (_gate)
        {
            _indexes.Remove(index);
        }
    }

    /// <summary>Asks every registered index to release memory for <paramref name="reason"/>; returns how many unloaded.</summary>
    public int Trim(VectorIndexTrimReason reason)
    {
        InMemoryVectorIndex[] indexes;
        lock (_gate)
        {
            indexes = [.. _indexes];
        }
        return indexes.Count(index => index.Trim(reason));
    }

    /// <summary>One periodic check: memory pressure unloads everything, otherwise idle indexes unload.</summary>
    public int Tick() => Trim(_isUnderMemoryPressure() ? VectorIndexTrimReason.MemoryPressure : VectorIndexTrimReason.Idle);

    /// <summary>Runs <see cref="Tick"/> every <paramref name="period"/> until disposed.</summary>
    public void Start(TimeSpan period, TimeProvider? timeProvider = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(period, TimeSpan.Zero);
        lock (_gate)
        {
            _timer?.Dispose();
            _timer = (timeProvider ?? TimeProvider.System).CreateTimer(_ => Tick(), null, period, period);
        }
    }

    /// <summary>Stops the timer. The registered indexes are not disposed.</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            _timer?.Dispose();
            _timer = null;
            _indexes.Clear();
        }
    }

    private static bool IsGcMemoryLoadHigh()
    {
        var info = GC.GetGCMemoryInfo();
        return info.HighMemoryLoadThresholdBytes > 0 && info.MemoryLoadBytes >= info.HighMemoryLoadThresholdBytes;
    }
}
