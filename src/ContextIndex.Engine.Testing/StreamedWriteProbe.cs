// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Runtime.CompilerServices;
using ContextIndex.Engine;
using ContextIndex.Engine.Storage;

namespace ContextIndex.Engine.Testing;

/// <summary>What <see cref="StreamedWriteProbe"/> observed during one streamed write.</summary>
/// <param name="StreamedBytes">UTF-16 bytes of all chunk texts the stream produced.</param>
/// <param name="MaxRetainedGrowthBytes">Largest growth of the live managed heap (after a full collection) seen during the stream.</param>
/// <param name="EarlyChunksStillAlive">Chunks of the first half of the stream still reachable when the stream ended.</param>
/// <param name="EarlyChunksTracked">Chunks of the first half of the stream that were tracked.</param>
/// <param name="Result">What the store reported for the write.</param>
public sealed record StreamedWriteMeasurement(
    long StreamedBytes, long MaxRetainedGrowthBytes, int EarlyChunksStillAlive, int EarlyChunksTracked, UpsertResult Result)
{
    /// <summary>
    /// True when the write kept memory bounded: no chunk of the first half of the stream is still reachable at its end and the
    /// live heap grew by less than <paramref name="maxGrowthFraction"/> of the streamed bytes.
    /// </summary>
    public bool IsBounded(double maxGrowthFraction = 0.5) =>
        EarlyChunksStillAlive == 0 && MaxRetainedGrowthBytes < StreamedBytes * maxGrowthFraction;
}

/// <summary>
/// Measures whether a store's streamed write keeps memory bounded (OPTIONAL "streamed upsert with bounded memory"). The
/// stream produces large chunks lazily; while it runs the probe samples the live managed heap after full collections, and it keeps
/// weak references to chunks of the first half. A write that collects the chunks before storing them (the emulated default) keeps
/// them all reachable and its heap grows with the stream; a bounded write drops every chunk once it is written.
/// </summary>
public static class StreamedWriteProbe
{
    public static async Task<StreamedWriteMeasurement> MeasureAsync(
        IndexStoreBase store, IndexDocument document, int chunkCount, int chunkLength, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(document);
        ArgumentOutOfRangeException.ThrowIfLessThan(chunkCount, 10);
        ArgumentOutOfRangeException.ThrowIfLessThan(chunkLength, 1);
        var state = new ProbeState(chunkCount);
        var result = await store.UpsertStreamedDocumentAsync(document, ChunksAsync(state, chunkCount, chunkLength, cancellationToken), cancellationToken);
        return new StreamedWriteMeasurement(
            (long)chunkCount * chunkLength * sizeof(char), state.MaxGrowth, state.EarlyAlive, state.Early.Count, result);
    }

    private static async IAsyncEnumerable<DocumentChunk> ChunksAsync(
        ProbeState state, int chunkCount, int chunkLength, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var sampleEvery = Math.Max(1, chunkCount / 16);
        state.Baseline = LiveHeap();
        for (var i = 0; i < chunkCount; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (i > 0 && i % sampleEvery == 0)
            {
                state.Sample();
            }
            var chunk = new DocumentChunk(i, CreateText(i, chunkLength));
            if (i < chunkCount / 2 && i % sampleEvery == 1)
            {
                state.Early.Add(new WeakReference(chunk));
            }
            yield return chunk;
            await Task.Yield();
        }
        // The store has consumed every chunk but has not finished the write yet: a bounded write holds none of the early ones.
        state.Sample();
        state.EarlyAlive = state.Early.Count(reference => reference.IsAlive);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static string CreateText(int seed, int length) =>
        string.Create(length, seed, static (span, s) =>
        {
            for (var i = 0; i < span.Length; i++)
            {
                span[i] = (char)('a' + ((s + i) % 26));
            }
        });

    private static long LiveHeap() => GC.GetTotalMemory(forceFullCollection: true);

    private sealed class ProbeState(int chunkCount)
    {
        public List<WeakReference> Early { get; } = new(chunkCount / 16 + 1);

        public long Baseline { get; set; }

        public long MaxGrowth { get; private set; }

        public int EarlyAlive { get; set; }

        public void Sample() => MaxGrowth = Math.Max(MaxGrowth, LiveHeap() - Baseline);
    }
}
