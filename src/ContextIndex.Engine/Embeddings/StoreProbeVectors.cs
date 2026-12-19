// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Buffers.Binary;
using ContextIndex.Engine.Storage;

namespace ContextIndex.Engine.Embeddings;

/// <summary>
/// Keeps probe vectors in the meta data of an index store, next to the vectors they belong to. The store stays the caller's; it must be open
/// when the model is loaded. A read-only store keeps what it has.
/// </summary>
public sealed class StoreProbeVectors : IProbeVectorStore
{
    private readonly IndexStoreBase _store;

    /// <summary>Creates it over a store, which need not be open yet.</summary>
    public StoreProbeVectors(IndexStoreBase store)
    {
        ArgumentNullException.ThrowIfNull(store);
        _store = store;
    }

    /// <summary>The stored vectors, or null when there are none or they are damaged.</summary>
    public async ValueTask<IReadOnlyList<ReadOnlyMemory<float>>?> ReadAsync(string key, CancellationToken cancellationToken = default)
    {
        if (await _store.GetMetaAsync(MetaKey(key), cancellationToken) is not { Length: > 0 } value)
        {
            return null;
        }
        var vectors = new List<ReadOnlyMemory<float>>();
        foreach (var part in value.Split(';'))
        {
            var bytes = new byte[part.Length];
            if (!Convert.TryFromBase64String(part, bytes, out var length) || length == 0 || length % sizeof(float) != 0)
            {
                return null;
            }
            var vector = new float[length / sizeof(float)];
            for (var i = 0; i < vector.Length; i++)
            {
                vector[i] = BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(i * sizeof(float)));
            }
            vectors.Add(vector);
        }
        return vectors;
    }

    /// <inheritdoc/>
    public ValueTask SaveAsync(string key, IReadOnlyList<ReadOnlyMemory<float>> vectors, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(vectors);
        return _store.SetMetaAsync(MetaKey(key), string.Join(';', vectors.Select(Encode)), cancellationToken);
    }

    /// <summary>
    /// Forgets the vectors of a key. A host does it when it embeds the whole index again on purpose with a device that was refused.
    /// </summary>
    public ValueTask RemoveAsync(string key, CancellationToken cancellationToken = default) =>
        _store.SetMetaAsync(MetaKey(key), null, cancellationToken);

    private static string MetaKey(string key)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        return $"engine.probe-vectors.{key}";
    }

    private static string Encode(ReadOnlyMemory<float> vector)
    {
        var bytes = new byte[vector.Length * sizeof(float)];
        for (var i = 0; i < vector.Length; i++)
        {
            BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(i * sizeof(float)), vector.Span[i]);
        }
        return Convert.ToBase64String(bytes);
    }
}
