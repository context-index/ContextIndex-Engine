// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using ContextIndex.Engine;
using ContextIndex.Engine.Storage;
using ContextIndex.Engine.Testing;
using ContextIndex.Engine.Vectors;

// Measures the in-memory vector path (design 3.4): load time, index memory (from its array sizes), and p50/p95 query latency with and without float32 re-rank.
// The vectors come from a synthetic store that generates them from the chunk id, so the store itself holds nothing; the numbers
// cover only the engine's index. They describe the machine they ran on and are not limits or promises. The first search of the
// first row also pays the JIT compilation of the search path.
var large = args.Contains("--large", StringComparer.Ordinal);
int[] counts = large ? [10_000, 100_000, 1_000_000] : [10_000, 100_000];
int[] dimensions = [384, 768, 1024];
const int Queries = 200;
const int Limit = 10;

Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
    $"Machine: {Environment.ProcessorCount} logical CPUs, {RuntimeInformation.OSDescription}, {RuntimeInformation.FrameworkDescription}, {RuntimeInformation.ProcessArchitecture}"));
Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
    $"Total RAM visible to .NET: {GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / (1024 * 1024)} MB; Release build: {!IsDebug()}"));
Console.WriteLine();
Console.WriteLine("| Chunks | Dimensions | First search incl. load (ms) | Index memory (MB) | p50 / p95 with re-rank (ms) | p50 / p95 int8 only (ms) |");
Console.WriteLine("|---:|---:|---:|---:|---:|---:|");
foreach (var count in counts)
{
    foreach (var dimension in dimensions)
    {
        if (count >= 1_000_000 && dimension > 384)
        {
            continue; // above about 400 MB of int8 data this machine's memory budget for the run is exceeded
        }
        Console.WriteLine(await MeasureAsync(count, dimension));
    }
}

static async Task<string> MeasureAsync(int count, int dimensions)
{
    await using var store = new SyntheticVectorStore(count, dimensions);
    await store.OpenAsync();
    var random = new Random(12345);
    var queries = Enumerable.Range(0, Queries).Select(_ => SyntheticVectorStore.RandomVector(random, dimensions)).ToArray();

    using var index = new InMemoryVectorIndex(store, "c", "m");
    var load = Stopwatch.StartNew();
    await index.SearchAsync(queries[0], Limit);
    load.Stop();
    var withRerank = await LatenciesAsync(index, queries);

    using var int8Only = new InMemoryVectorIndex(store, "c", "m", new InMemoryVectorIndexOptions { RerankFactor = 0 });
    await int8Only.SearchAsync(queries[0], Limit);
    var withoutRerank = await LatenciesAsync(int8Only, queries);

    return string.Create(CultureInfo.InvariantCulture,
        $"| {count:N0} | {dimensions} | {load.Elapsed.TotalMilliseconds:F0} | {index.LoadedBytes / 1048576.0:F1} | " +
        $"{withRerank.P50:F2} / {withRerank.P95:F2} | {withoutRerank.P50:F2} / {withoutRerank.P95:F2} |");
}

static async Task<(double P50, double P95)> LatenciesAsync(InMemoryVectorIndex index, float[][] queries)
{
    var times = new double[queries.Length];
    for (var i = 0; i < queries.Length; i++)
    {
        var watch = Stopwatch.StartNew();
        await index.SearchAsync(queries[i], Limit);
        times[i] = watch.Elapsed.TotalMilliseconds;
    }
    Array.Sort(times);
    return (times[times.Length / 2], times[(int)(times.Length * 0.95)]);
}

static bool IsDebug()
{
#if DEBUG
    return true;
#else
    return false;
#endif
}

/// <summary>
/// A store whose collection "c" holds <c>count</c> chunks with vectors of model "m" generated from the chunk id: nothing is kept,
/// so only the index's memory is measured. Bulk load and vector reads are declared native.
/// </summary>
internal sealed class SyntheticVectorStore(int count, int dimensions) : InMemoryIndexStore
{
    private static readonly Guid Source = Guid.Parse("5b8e1f3a-9c2d-4e7b-a6f0-1d3c5b7e9a01");

    public override StoreCapabilities Capabilities { get; } = StoreCapabilities.Defaults with
    {
        BulkVectorLoad = CapabilityLevel.Native,
        VectorRead = CapabilityLevel.Native,
        Generation = CapabilityLevel.Native,
    };

    public static float[] RandomVector(Random random, int dimensions)
    {
        var vector = new float[dimensions];
        for (var i = 0; i < vector.Length; i++)
        {
            vector[i] = (float)(random.NextDouble() * 2 - 1);
        }
        return vector;
    }

    protected override ValueTask<long> GetGenerationCoreAsync(string collectionId, CancellationToken cancellationToken) =>
        ValueTask.FromResult(1L);

    protected override ValueTask<PendingChunkPage> GetPendingEmbeddingsPageCoreAsync(
        string collectionId, string model, long? afterChunkId, int limit, CancellationToken cancellationToken) =>
        ValueTask.FromResult(new PendingChunkPage([], null));

    protected override ValueTask<VectorPage> ReadVectorsCoreAsync(
        string collectionId, string model, long? afterChunkId, int limit, CancellationToken cancellationToken)
    {
        var first = (afterChunkId ?? 0) + 1;
        var last = Math.Min(count, first + limit - 1);
        var items = new List<StoredVector>();
        for (var id = first; id <= last; id++)
        {
            items.Add(Vector(id));
        }
        return ValueTask.FromResult(new VectorPage(items, last < count ? last : null));
    }

    protected override async IAsyncEnumerable<StoredVector> LoadVectorsCoreAsync(
        string collectionId, string model, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await Task.Yield();
        for (long id = 1; id <= count; id++)
        {
            yield return Vector(id);
        }
    }

    protected override ValueTask<IReadOnlyList<StoredVector>> GetVectorsCoreAsync(
        string collectionId, string model, IReadOnlyList<long> chunkIds, CancellationToken cancellationToken) =>
        ValueTask.FromResult<IReadOnlyList<StoredVector>>([.. chunkIds.Where(id => id >= 1 && id <= count).Select(Vector)]);

    private StoredVector Vector(long chunkId) =>
        new(chunkId, chunkId, Source, DocumentKind.Text, null, RandomVector(new Random((int)chunkId), dimensions));
}
