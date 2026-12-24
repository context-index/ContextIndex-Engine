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

    /// <summary>The token of a word says nothing about its beginning.</summary>
    public bool FindsWordsByPrefix => false;

    public IndexStoreBase Create(string storage) => new ValueProtectingIndexStore(Inner.Create(storage), _codec);

    /// <summary>A protected store on the same storage with another codec.</summary>
    public IndexStoreBase Create(string storage, IStoreValueCodec codec) => new ValueProtectingIndexStore(Inner.Create(storage), codec);

    public ValueTask<bool> MarkSchemaOutdatedAsync(string storage, CancellationToken cancellationToken) =>
        Inner.MarkSchemaOutdatedAsync(storage, cancellationToken);

    public async ValueTask DisposeAsync()
    {
        await Inner.DisposeAsync();
        _codec.Dispose();
        GC.SuppressFinalize(this);
    }
}
