// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Text.Json;
using ContextIndex.Engine.Events;
using ContextIndex.Engine.Storage;

namespace ContextIndex.Engine.Rebuilding;

/// <summary>One version of a collection's index.</summary>
/// <param name="StoredId">The collection id its documents have in the store.</param>
/// <param name="Format">The engine format it was built with.</param>
internal sealed record CollectionVersion(string StoredId, string? Format);

/// <summary>
/// The versions of a collection, kept as one value in the store's meta under <c>engine.collection.&lt;id&gt;.versions</c>. Every step of
/// a rebuild is one write of this value, so a crash leaves the state before or after the step and never one between them. A collection
/// without a value has one version, stored under its own id. The holder of the write lease changes it.
/// </summary>
/// <param name="Live">What searches use.</param>
internal sealed record CollectionVersions(CollectionVersion Live)
{
    /// <summary>An unfinished rebuild. It is recorded before its first document, so nothing of it can be left behind unnoticed.</summary>
    public CollectionVersion? Building { get; init; }

    /// <summary>The version before <see cref="Live"/>, kept until the host confirms the rebuild.</summary>
    public CollectionVersion? Previous { get; init; }

    /// <summary>Stored ids whose content is to be deleted.</summary>
    public IReadOnlyList<string> Obsolete { get; init; } = [];

    /// <summary>The number of the last version that was started; a number is never used twice.</summary>
    public long LastNumber { get; init; }

    private static string MetaKey(string collectionId) => IndexStoreBase.CollectionVersionsMetaKey(collectionId);

    /// <summary>The recorded versions, or null. A value that is not readable fails: guessing could show an unfinished index.</summary>
    public static async ValueTask<CollectionVersions?> ReadAsync(
        IndexStoreBase store, string collectionId, CancellationToken cancellationToken)
    {
        if (await store.GetMetaAsync(MetaKey(collectionId), cancellationToken) is not { } value)
        {
            return null;
        }
        try
        {
            if (JsonSerializer.Deserialize<CollectionVersions>(value) is { Live.StoredId: not null, Obsolete: not null } versions)
            {
                return versions;
            }
        }
        catch (JsonException)
        {
            // Reported below: the text of the exception may contain an id.
        }
        throw new StoreFailureException(new EngineMessage(EngineMessageCodes.StoreDamaged));
    }

    /// <summary>As <see cref="ReadAsync"/>; without a recorded value the collection has the format of the store.</summary>
    public static async ValueTask<CollectionVersions> ReadOrDefaultAsync(
        IndexStoreBase store, string collectionId, CancellationToken cancellationToken) =>
        await ReadAsync(store, collectionId, cancellationToken)
            ?? new CollectionVersions(new CollectionVersion(collectionId, await store.GetFormatFingerprintAsync(cancellationToken)));

    /// <summary>The id the documents of a collection are stored under.</summary>
    public static async ValueTask<string> ResolveAsync(IndexStoreBase store, string collectionId, CancellationToken cancellationToken) =>
        (await ReadAsync(store, collectionId, cancellationToken))?.Live.StoredId ?? collectionId;

    public ValueTask WriteAsync(IndexStoreBase store, string collectionId, CancellationToken cancellationToken) =>
        store.SetMetaAsync(MetaKey(collectionId), JsonSerializer.Serialize(this), cancellationToken);

    /// <summary>With a new, empty version to build.</summary>
    public CollectionVersions StartBuilding(string collectionId)
    {
        // The collection id itself may already have the greatest length, so its hash stands for it.
        var storedId = $"engine.version.{ContentHash.Compute(collectionId)}.{LastNumber + 1}";
        return this with { Building = new CollectionVersion(storedId, EngineFormat.Current), LastNumber = LastNumber + 1 };
    }

    public CollectionVersions DiscardBuilding() =>
        Building is null ? this : this with { Building = null, Obsolete = [.. Obsolete, Building.StoredId] };

    /// <summary>Puts the built version in use. An earlier rebuild that was never confirmed does not become the previous version.</summary>
    public CollectionVersions Swap(bool keepPrevious)
    {
        var kept = keepPrevious ? Previous ?? Live : null;
        return this with
        {
            Live = Building!,
            Building = null,
            Previous = kept,
            Obsolete = [.. Obsolete, .. new[] { Live, Previous }.Where(version => version is not null && version != kept).Select(version => version!.StoredId)],
        };
    }

    public CollectionVersions Confirm() =>
        Previous is null ? this : this with { Previous = null, Obsolete = [.. Obsolete, Previous.StoredId] };

    public CollectionVersions Revert() =>
        Previous is null ? this : this with { Live = Previous, Previous = null, Obsolete = [.. Obsolete, Live.StoredId] };

    /// <summary>
    /// Deletes the obsolete versions. It starts from what the store says now, so a swap that did not arrive there deletes nothing.
    /// </summary>
    public static async ValueTask<CollectionVersions> RemoveObsoleteAsync(
        IndexStoreBase store, string collectionId, CollectionVersions versions, CancellationToken cancellationToken)
    {
        if (versions.Obsolete.Count == 0)
        {
            return versions;
        }
        versions = await ReadOrDefaultAsync(store, collectionId, cancellationToken);
        foreach (var storedId in versions.Obsolete)
        {
            await store.DeleteCollectionAsync(storedId, cancellationToken);
            await Indexing.CollectionSources.ClearAsync(store, storedId, cancellationToken);
            await Embeddings.VectorSpaceGuard.ClearAsync(store, storedId, cancellationToken);
            versions = versions with { Obsolete = [.. versions.Obsolete.Where(other => other != storedId)] };
            await versions.WriteAsync(store, collectionId, cancellationToken);
        }
        return versions;
    }

    /// <summary>
    /// Deletes every version this record still names (an unfinished rebuild, a kept previous version, anything
    /// <see cref="RemoveObsoleteAsync"/> did not yet clean up) and then the record itself, so the write counter resets. Call only
    /// after the live version's own content is already gone (<see cref="IndexStoreBase.DeleteCollectionAsync"/>): normal removal
    /// never does this, because a collection recreated under the same id must not reuse a stored id of one just removed.
    /// </summary>
    public static async ValueTask PurgeAsync(IndexStoreBase store, string collectionId, CancellationToken cancellationToken)
    {
        if (await ReadAsync(store, collectionId, cancellationToken) is { } versions)
        {
            var storedIds = new[] { versions.Building?.StoredId, versions.Previous?.StoredId }.Concat(versions.Obsolete)
                .Where(storedId => storedId is not null).Distinct(StringComparer.Ordinal);
            foreach (var storedId in storedIds)
            {
                await store.DeleteCollectionAsync(storedId!, cancellationToken);
                await Indexing.CollectionSources.ClearAsync(store, storedId!, cancellationToken);
                await Embeddings.VectorSpaceGuard.ClearAsync(store, storedId!, cancellationToken);
            }
        }
        await store.SetMetaAsync(MetaKey(collectionId), null, cancellationToken);
    }
}

/// <summary>The stored ids of the collections of one search. All its steps use the same versions.</summary>
internal sealed class CollectionScope
{
    public static readonly CollectionScope Empty = new([], IndexState.Current);

    private readonly Dictionary<string, string> _storedIds;
    private readonly Dictionary<string, string> _collectionIds;

    private CollectionScope(Dictionary<string, string> storedIds, IndexState state)
    {
        _storedIds = storedIds;
        _collectionIds = storedIds.ToDictionary(pair => pair.Value, pair => pair.Key, StringComparer.Ordinal);
        State = state;
    }

    public IndexState State { get; }

    /// <summary>Stored id by collection id.</summary>
    public IReadOnlyDictionary<string, string> StoredIds => _storedIds;

    public static async ValueTask<CollectionScope> ReadAsync(
        IndexStoreBase store, IReadOnlyList<string> collectionIds, CancellationToken cancellationToken)
    {
        var storedIds = new Dictionary<string, string>(StringComparer.Ordinal);
        var state = IndexState.Current;
        foreach (var collectionId in collectionIds)
        {
            var versions = await CollectionVersions.ReadAsync(store, collectionId, cancellationToken);
            storedIds[collectionId] = versions?.Live.StoredId ?? collectionId;
            state = versions?.Building is null ? state : IndexState.Rebuilding;
        }
        return new CollectionScope(storedIds, state);
    }

    /// <summary>The filter of a query as the store understands it.</summary>
    public SearchFilter Apply(SearchFilter filter) => filter with { CollectionIds = [.. filter.CollectionIds.Select(id => _storedIds[id])] };

    /// <summary>The collection id of a stored id, or null when the search does not cover it.</summary>
    public string? CollectionOf(string storedId) => _collectionIds.GetValueOrDefault(storedId);

    /// <summary>Whether another version of a collection is in use now: what this scope found may be deleted.</summary>
    public async ValueTask<bool> HasMovedAsync(IndexStoreBase store, CancellationToken cancellationToken)
    {
        foreach (var (collectionId, storedId) in _storedIds)
        {
            if (await CollectionVersions.ResolveAsync(store, collectionId, cancellationToken) != storedId)
            {
                return true;
            }
        }
        return false;
    }
}
