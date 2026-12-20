// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0
using System.Runtime.CompilerServices;
using ContextIndex.Engine.Storage;
using ContextIndex.Engine.Testing;

namespace ContextIndex.Engine.Benchmarks;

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
