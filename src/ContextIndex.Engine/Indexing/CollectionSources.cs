// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Text.Json;
using ContextIndex.Engine.Storage;

namespace ContextIndex.Engine.Indexing;

/// <summary>
/// The sources that may have documents in a collection, kept in the store's meta under <c>engine.collection.&lt;id&gt;.sources</c>. The
/// store is the only place that still knows a source the host no longer lists.
/// </summary>
internal static class CollectionSources
{
    internal static string MetaKey(string collectionId) => IndexStoreBase.CollectionSourcesMetaKey(collectionId);

    /// <summary>The remembered ids; empty when there are none or they are not readable (nothing is removed then).</summary>
    public static async ValueTask<IReadOnlyList<Guid>> ReadAsync(
        IndexStoreBase store, string collectionId, CancellationToken cancellationToken)
    {
        if (await store.GetMetaAsync(MetaKey(collectionId), cancellationToken) is not { } value)
        {
            return [];
        }
        try
        {
            return JsonSerializer.Deserialize<Guid[]>(value) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    public static ValueTask WriteAsync(
        IndexStoreBase store, string collectionId, IEnumerable<Guid> sources, CancellationToken cancellationToken) =>
        store.SetMetaAsync(MetaKey(collectionId), JsonSerializer.Serialize(sources.Order()), cancellationToken);

    public static ValueTask ClearAsync(IndexStoreBase store, string collectionId, CancellationToken cancellationToken) =>
        store.SetMetaAsync(MetaKey(collectionId), null, cancellationToken);
}
