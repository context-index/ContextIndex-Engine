// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine;
using ContextIndex.Engine.Storage;
using ContextIndex.Engine.Vectors;
using Xunit;

namespace ContextIndex.Engine.Testing;

/// <summary>Creates stores for the contract tests. The same storage name gives a new store instance on the same storage (reopen).</summary>
public interface IStoreFactory : IAsyncDisposable
{
    IndexStoreBase Create(string storage);

    /// <summary>
    /// Makes the stored schema look outdated in a way the store cannot convert, so that the next open with
    /// <see cref="StoreUpgradePolicy.AllowUpgrades"/> resets the storage. Stores on the storage may be open. Returns false when the storage cannot be reset (the reset tests then do nothing).
    /// </summary>
    ValueTask<bool> MarkSchemaOutdatedAsync(string storage, CancellationToken cancellationToken) => ValueTask.FromResult(false);

    /// <summary>
    /// Whether the stores find words by their beginning (<see cref="KeywordQuery.PrefixTerms"/>). A store that keeps only keyed tokens of the
    /// words cannot, and says false: the tests then check that it finds the whole word.
    /// </summary>
    bool FindsWordsByPrefix => true;
}

/// <summary>Shared helpers of the store contract tests.</summary>
public abstract class StoreTestBase<TFactory> : IAsyncDisposable
    where TFactory : IStoreFactory, new()
{
    protected static readonly Guid SourceA = Guid.Parse("0f4f3c4e-55a1-4c56-9d1e-3b0a8b7f0a01");
    protected static readonly Guid SourceB = Guid.Parse("0f4f3c4e-55a1-4c56-9d1e-3b0a8b7f0a02");
    protected const string CollectionA = "collection-a";
    protected const string CollectionB = "collection-b";
    protected const string Model = "test-model";

    private readonly List<IndexStoreBase> _stores = [];

    protected TFactory Factory { get; } = new();

    protected static CancellationToken Ct => TestContext.Current.CancellationToken;

    protected IndexStoreBase CreateStore(string storage = "main")
    {
        var store = Factory.Create(storage);
        _stores.Add(store);
        return store;
    }

    protected async Task<IndexStoreBase> OpenStoreAsync(string storage = "main", StoreOpenMode mode = StoreOpenMode.ReadWrite)
    {
        var store = CreateStore(storage);
        await store.OpenAsync(mode, StoreUpgradePolicy.AllowUpgrades, Ct);
        return store;
    }

    protected static IndexDocument Doc(
        string key,
        string[] chunkTexts,
        string collectionId = CollectionA,
        Guid? sourceId = null,
        string kind = DocumentKind.Text,
        string? token = null,
        string? language = null,
        string? fingerprint = "analyzer-1") =>
        new()
        {
            CollectionId = collectionId,
            SourceId = sourceId ?? SourceA,
            Key = key,
            Kind = kind,
            ChangeToken = token,
            Language = language,
            AnalyzerFingerprint = fingerprint,
            ContentHash = ContentHash.Compute(string.Join('\n', chunkTexts)),
            Chunks = [.. chunkTexts.Select((text, i) => new DocumentChunk(i, text))],
        };

    protected static IndexDocument Doc(string key) => Doc(key, ["content"]);

    protected static IndexDocument Doc(string key, string text) => Doc(key, [text]);

    protected static async Task<UpsertResult> WriteAsync(IndexStoreBase store, params IndexDocument[] documents)
    {
        var result = await store.UpsertDocumentsAsync(documents, Ct);
        Assert.Empty(result.Rejected);
        return result;
    }

    protected static async Task<List<StoredDocument>> ListAllAsync(IndexStoreBase store, DocumentListQuery query)
    {
        var all = new List<StoredDocument>();
        long? cursor = null;
        do
        {
            var page = await store.ListDocumentsAsync(query with { AfterId = cursor }, Ct);
            all.AddRange(page.Items);
            cursor = page.NextCursor;
        }
        while (cursor is not null);
        return all;
    }

    protected static async Task<List<StoredChunk>> ChunksOfAsync(IndexStoreBase store, long documentId) =>
        [.. await store.GetDocumentChunkPageAsync(documentId, 0, IndexStoreBase.MaxListLimit, Ct)];

    protected static float[] Vector(int seed, int dimensions = 8)
    {
        var random = new Random(seed);
        return [.. Enumerable.Range(0, dimensions).Select(_ => (float)(random.NextDouble() * 2 - 1))];
    }

    protected static async Task EmbedAllAsync(IndexStoreBase store, string collectionId = CollectionA, int dimensions = 8)
    {
        long? cursor = null;
        do
        {
            var page = await store.GetPendingEmbeddingsPageAsync(collectionId, Model, cursor, 100, Ct);
            await store.StoreEmbeddingsAsync(collectionId, Model,
                [.. page.Items.Select(p => new ChunkEmbedding(p.ChunkId, Vector((int)p.ChunkId, dimensions)))], Ct);
            cursor = page.NextCursor;
        }
        while (cursor is not null);
    }

    /// <summary>Stores one vector per pending chunk, in the order of the chunk ids.</summary>
    private protected static async Task EmbedInOrderAsync(IndexStoreBase store, params float[][] vectors)
    {
        var pending = (await store.GetPendingEmbeddingsPageAsync(CollectionA, Model, null, 100, Ct)).Items;
        Assert.Equal(vectors.Length, pending.Count);
        await store.StoreEmbeddingsAsync(
            CollectionA, Model, [.. pending.Select((p, i) => new ChunkEmbedding(p.ChunkId, vectors[i]))], Ct);
    }

    protected static async Task<IReadOnlyList<VectorHit>> VectorSearchAsync(IndexStoreBase store, float[] vector, SearchFilter filter)
    {
        if (store.Capabilities.IsCallable(StoreFeature.VectorSearch))
        {
            return await store.SearchVectorsAsync(new VectorQuery(Model, vector, 10, filter), Ct);
        }
        using var index = new InMemoryVectorIndex(store, filter.CollectionIds[0], Model);
        return await index.SearchAsync(vector, 10, filter, Ct);
    }

    protected static async IAsyncEnumerable<DocumentChunk> AsyncChunks(params string[] texts)
    {
        for (var i = 0; i < texts.Length; i++)
        {
            await Task.Yield();
            yield return new DocumentChunk(i, texts[i]);
        }
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var store in _stores)
        {
            await store.DisposeAsync();
        }
        await Factory.DisposeAsync();
        GC.SuppressFinalize(this);
    }
}
