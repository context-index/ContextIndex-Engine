// Copyright (c) 2026 Husam Ebish. All rights reserved. Licence terms to be added before the repository becomes public.

using System.Numerics;
using System.Runtime.InteropServices;
using ContextIndex.Engine.Storage;

namespace ContextIndex.Engine.Vectors;

/// <summary>
/// The engine's default vector search (design 3.4, decision 8): ranks the vectors of one collection and one model in memory.
/// Vectors are loaded lazily on the first search through <see cref="IndexStoreBase.LoadVectorsAsync"/>, normalised and kept as int8
/// with one scale per vector; a search scores every allowed vector with SIMD int8 dot products (approximate cosine similarity).
/// When the store's generation moved since the load, the next search reloads. Searches read an immutable snapshot without locks.
/// Not yet done (phase 1/2): float32 re-ranking of the best candidates, incremental refresh, idle and memory-pressure unloading
/// (only <see cref="Unload"/> exists) and the size limit measurements.
/// </summary>
public sealed class InMemoryVectorIndex : IDisposable
{
    private readonly IndexStoreBase _store;
    private readonly SemaphoreSlim _loadGate = new(1, 1);
    private Snapshot? _snapshot;

    public InMemoryVectorIndex(IndexStoreBase store, string collectionId, string model)
    {
        ArgumentNullException.ThrowIfNull(store);
        CollectionId.ThrowIfInvalid(collectionId);
        ArgumentException.ThrowIfNullOrEmpty(model);
        _store = store;
        Collection = collectionId;
        Model = model;
    }

    public string Collection { get; }

    public string Model { get; }

    /// <summary>Number of vectors in the loaded snapshot (0 before the first search).</summary>
    public int Count => Volatile.Read(ref _snapshot)?.Count ?? 0;

    /// <summary>Store generation the loaded snapshot belongs to, or null before the first search.</summary>
    public long? LoadedGeneration => Volatile.Read(ref _snapshot)?.Generation;

    /// <summary>Vectors skipped at load because their dimension differs from the first vector's.</summary>
    public int SkippedVectors => Volatile.Read(ref _snapshot)?.Skipped ?? 0;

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
        var snapshot = await GetCurrentSnapshotAsync(cancellationToken);
        if (snapshot.Count == 0)
        {
            return [];
        }
        if (query.Length != snapshot.Dimensions)
        {
            throw new ArgumentException(
                $"The query has {query.Length} dimensions; the vectors of model '{Model}' have {snapshot.Dimensions}.", nameof(query));
        }
        var quantizedQuery = new sbyte[snapshot.Dimensions];
        if (!Quantize(query.Span, quantizedQuery, out var queryScale))
        {
            return [];
        }
        return Rank(snapshot, quantizedQuery, queryScale, limit, CreatePredicate(filter), cancellationToken);
    }

    /// <summary>Drops the loaded vectors; the next search loads again.</summary>
    public void Unload() => Volatile.Write(ref _snapshot, null);

    public void Dispose() => _loadGate.Dispose();

    private async ValueTask<Snapshot> GetCurrentSnapshotAsync(CancellationToken cancellationToken)
    {
        var generation = await CurrentGenerationAsync(cancellationToken);
        var snapshot = Volatile.Read(ref _snapshot);
        if (snapshot is not null && (generation is null || snapshot.Generation == generation))
        {
            return snapshot;
        }
        await _loadGate.WaitAsync(cancellationToken);
        try
        {
            snapshot = Volatile.Read(ref _snapshot);
            if (snapshot is not null && (generation is null || snapshot.Generation == generation))
            {
                return snapshot;
            }
            // The generation is read before loading: a write during the load leaves a snapshot that is stale on the next search.
            snapshot = await LoadAsync(generation ?? 0, cancellationToken);
            Volatile.Write(ref _snapshot, snapshot);
            return snapshot;
        }
        finally
        {
            _loadGate.Release();
        }
    }

    private async ValueTask<long?> CurrentGenerationAsync(CancellationToken cancellationToken) =>
        _store.Capabilities.IsCallable(StoreFeature.Generation)
            ? await _store.GetGenerationAsync(Collection, cancellationToken)
            : null;

    private async ValueTask<Snapshot> LoadAsync(long generation, CancellationToken cancellationToken)
    {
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
            long? cursor = null;
            do
            {
                var page = await _store.ReadVectorsAsync(Collection, Model, cursor, 1_000, cancellationToken);
                foreach (var vector in page.Items)
                {
                    builder.Add(vector);
                }
                cursor = page.NextCursor;
            }
            while (cursor is not null);
        }
        return builder.Build(generation);
    }

    private static Func<Snapshot, int, bool>? CreatePredicate(SearchFilter? filter)
    {
        if (filter is null || (filter.SourceIds is null && filter.Kinds is null && filter.Languages is null))
        {
            return null;
        }
        var sources = filter.SourceIds is null ? null : new HashSet<Guid>(filter.SourceIds);
        var kinds = filter.Kinds is null ? null : new HashSet<string>(filter.Kinds, StringComparer.Ordinal);
        var languages = filter.Languages is null ? null : new HashSet<string>(filter.Languages, StringComparer.Ordinal);
        return (snapshot, i) =>
            (sources is null || sources.Contains(snapshot.SourceIds[i]))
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

    private sealed class Snapshot
    {
        public required long Generation { get; init; }

        public required int Dimensions { get; init; }

        public required int Count { get; init; }

        public required int Skipped { get; init; }

        public required sbyte[] Data { get; init; }

        public required float[] Scales { get; init; }

        public required long[] ChunkIds { get; init; }

        public required long[] DocumentIds { get; init; }

        public required Guid[] SourceIds { get; init; }

        public required string[] Kinds { get; init; }

        public required string?[] Languages { get; init; }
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
        private sbyte[] _buffer = [];

        public void Add(StoredVector vector)
        {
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

        public Snapshot Build(long generation) => new()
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
