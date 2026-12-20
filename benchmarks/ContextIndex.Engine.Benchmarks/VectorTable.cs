// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0
using System.Diagnostics;
using System.Globalization;
using ContextIndex.Engine.Vectors;

namespace ContextIndex.Engine.Benchmarks;

/// <summary>
/// The in-memory vector path alone (docs/MEASUREMENTS.md): load time, index memory from its array sizes, and p50/p95 latency with and
/// without float32 re-rank. The vectors are generated from the chunk id, so the store holds nothing. The first search of the first row
/// also pays the JIT compilation of the search path.
/// </summary>
internal static class VectorTable
{
    private const int Queries = 200;
    private const int Limit = 10;

    public static async Task RunAsync(bool large)
    {
        int[] counts = large ? [10_000, 100_000, 1_000_000] : [10_000, 100_000];
        int[] dimensions = [384, 768, 1024];
        Console.WriteLine(Machine.Summary);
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
    }

    private static async Task<string> MeasureAsync(int count, int dimensions)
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

    private static async Task<(double P50, double P95)> LatenciesAsync(InMemoryVectorIndex index, float[][] queries)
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
}
