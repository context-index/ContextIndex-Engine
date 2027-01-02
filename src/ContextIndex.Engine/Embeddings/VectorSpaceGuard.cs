// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Rebuilding;
using ContextIndex.Engine.Storage;

namespace ContextIndex.Engine.Embeddings;

/// <summary>
/// Remembers in the store which <see cref="VectorSpace"/> a collection uses, so that a changed model is noticed instead of leaving a
/// collection half embedded with each model.
/// </summary>
public static class VectorSpaceGuard
{
    internal static string MetaKey(string collectionId) => IndexStoreBase.VectorSpaceMetaKeyPrefix + collectionId;

    /// <summary>The id of the space of a collection, or null when none is recorded.</summary>
    public static async ValueTask<string?> ReadAsync(
        IndexStoreBase store, string collectionId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(store);
        CollectionId.ThrowIfInvalid(collectionId);
        return await ReadStoredAsync(
            store, await CollectionVersions.ResolveAsync(store, collectionId, cancellationToken), cancellationToken);
    }

    /// <summary>The space of one version of a collection (<see cref="CollectionVersion.StoredId"/>).</summary>
    internal static ValueTask<string?> ReadStoredAsync(IndexStoreBase store, string storedId, CancellationToken cancellationToken) =>
        store.GetMetaAsync(MetaKey(storedId), cancellationToken);

    internal static ValueTask ClearAsync(IndexStoreBase store, string storedId, CancellationToken cancellationToken) =>
        store.SetMetaAsync(MetaKey(storedId), null, cancellationToken);

    /// <summary>
    /// Throws <see cref="EmbeddingException"/> with <see cref="EngineMessageCodes.VectorSpaceMismatch"/> when the collection uses another
    /// space. A collection without a recorded space passes.
    /// </summary>
    public static async ValueTask CheckAsync(
        IndexStoreBase store, string collectionId, VectorSpace space, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(space);
        if (await ReadAsync(store, collectionId, cancellationToken) is { } stored && stored != space.Id)
        {
            throw new EmbeddingException(EngineMessage.Create(
                EngineMessageCodes.VectorSpaceMismatch, ("Stored", stored), ("Requested", space.Id)));
        }
    }

    /// <summary>
    /// Records the space of a collection from what the application itself knows about its vectors, for example after an import, and never in place
    /// of another one. Call it before the first run or search that uses the vectors.
    /// </summary>
    /// <returns>True when it was recorded; false when the same space was recorded already.</returns>
    /// <exception cref="EmbeddingException">
    /// <see cref="EngineMessageCodes.VectorSpaceMismatch"/>: another space is recorded. Nothing was changed.
    /// </exception>
    public static async ValueTask<bool> ImportAsync(
        IndexStoreBase store, string collectionId, VectorSpace space, CancellationToken cancellationToken = default)
    {
        await CheckAsync(store, collectionId, space, cancellationToken);
        if (await ReadAsync(store, collectionId, cancellationToken) is not null)
        {
            return false;
        }
        await RecordAsync(store, collectionId, space, cancellationToken);
        return true;
    }

    /// <summary>
    /// Records the space of a collection, also in place of another one. Passages without a vector of the new space are then pending;
    /// vectors of the old one stay until <see cref="IndexStoreBase.PruneEmbeddingsAsync"/> removes them.
    /// </summary>
    public static async ValueTask RecordAsync(
        IndexStoreBase store, string collectionId, VectorSpace space, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(space);
        CollectionId.ThrowIfInvalid(collectionId);
        var storedId = await CollectionVersions.ResolveAsync(store, collectionId, cancellationToken);
        await store.SetMetaAsync(MetaKey(storedId), space.Id, cancellationToken);
    }
}
