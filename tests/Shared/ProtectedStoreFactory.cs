// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Storage;

namespace ContextIndex.Engine.Testing;

/// <summary>
/// Creates <see cref="ValueProtectingIndexStore"/>s over the stores of another factory, so the shared tests run against protected stores.
/// The keys are fixed test values, not secrets.
/// </summary>
public class ProtectedStoreFactory<TInner> : IStoreFactory
    where TInner : IStoreFactory, new()
{
    /// <summary>The key of every store of the factory.</summary>
    public static byte[] TestKey { get; } = [.. Enumerable.Range(1, AesGcmStoreValueCodec.KeySize).Select(i => (byte)i)];

    /// <summary>Another key, for the tests of a wrong key.</summary>
    public static byte[] OtherKey { get; } = [.. Enumerable.Range(101, AesGcmStoreValueCodec.KeySize).Select(i => (byte)i)];

    private readonly AesGcmStoreValueCodec _codec = new(TestKey);

    /// <summary>The factory of the stores below the decorators.</summary>
    public TInner Inner { get; } = new();

    /// <summary>The codec of the decorators.</summary>
    public IStoreValueCodec Codec => _codec;

    /// <summary>The options of every store of the factory.</summary>
    public virtual ValueProtectionOptions Options => ValueProtectionOptions.Default;

    /// <summary>The token of a word says nothing about its beginning; an index in memory has the words.</summary>
    public bool FindsWordsByPrefix => Inner is IMemoryKeywordStoreFactory;

    public IndexStoreBase Create(string storage) => Create(storage, _codec);

    /// <summary>A protected store on the same storage with another codec.</summary>
    public IndexStoreBase Create(string storage, IStoreValueCodec codec) => Create(storage, codec, Options);

    /// <summary>A protected store on the same storage with another codec and other options.</summary>
    public IndexStoreBase Create(string storage, IStoreValueCodec codec, ValueProtectionOptions options) =>
        new ValueProtectingIndexStore(Inner.Create(storage), codec) { Options = options };

    public ValueTask<bool> MarkSchemaOutdatedAsync(string storage, CancellationToken cancellationToken) =>
        Inner.MarkSchemaOutdatedAsync(storage, cancellationToken);

    public async ValueTask DisposeAsync()
    {
        await Inner.DisposeAsync();
        _codec.Dispose();
        GC.SuppressFinalize(this);
    }
}

/// <summary>As <see cref="ProtectedStoreFactory{TInner}"/>, with every option on: vectors, meta values and document keys are protected too.</summary>
public sealed class FullyProtectedStoreFactory<TInner> : ProtectedStoreFactory<TInner>
    where TInner : IStoreFactory, new()
{
    public static ValueProtectionOptions Everything { get; } = new() { ProtectVectors = true, ProtectMetaValues = true, ProtectDocumentKeys = true };

    public override ValueProtectionOptions Options => Everything;
}

/// <summary>As <see cref="ProtectedStoreFactory{TInner}"/>, with titles and headings encrypted with a random nonce.</summary>
public sealed class RandomizedHeadingsStoreFactory<TInner> : ProtectedStoreFactory<TInner>
    where TInner : IStoreFactory, new()
{
    public override ValueProtectionOptions Options => new() { RandomizeTitlesAndHeadings = true };
}

/// <summary>A factory of stores that keep their keyword index in memory.</summary>
public interface IMemoryKeywordStoreFactory : IStoreFactory;

/// <summary>Known vectors for the tests of protected stores.</summary>
internal static class KnownVectors
{
    /// <summary>Stores one vector per pending passage of a collection, in the order of the passage ids.</summary>
    public static async Task EmbedAsync(IndexStoreBase store, string collectionId, string model, params float[][] vectors)
    {
        var pending = (await store.GetPendingEmbeddingsPageAsync(collectionId, model, null, 100, TestContext.Current.CancellationToken)).Items;
        Assert.Equal(vectors.Length, pending.Count);
        await store.StoreEmbeddingsAsync(
            collectionId, model, [.. pending.Select((item, i) => new ChunkEmbedding(item.ChunkId, vectors[i]))], TestContext.Current.CancellationToken);
    }
}
