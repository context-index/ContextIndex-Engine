// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Rebuilding;
using ContextIndex.Engine.Storage;

namespace ContextIndex.Engine.Facts;

/// <summary>
/// Reads facts by the collection ids of the application. A rebuilt collection is stored under another id, while links name the id of the
/// application, so the store cannot compare the two.
/// </summary>
internal static class FactReads
{
    public static ValueTask<FactPage> FindAsync(IndexStoreBase store, FactQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var collectionIds = CollectionsOf(query.Filter, nameof(query));
        return ReadAsync(store, collectionIds, inSnapshot: false, (reader, scope) => FindAsync(reader, scope, query, cancellationToken), cancellationToken);
    }

    public static ValueTask<FactGraph> WalkAsync(IndexStoreBase store, FactWalk walk, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(walk);
        var collectionIds = CollectionsOf(walk.Filter, nameof(walk));
        FactWalker.Check(walk, collectionIds);
        return ReadAsync(
            store, collectionIds, inSnapshot: true, (reader, scope) => new FactWalker(reader, scope, walk).RunAsync(cancellationToken), cancellationToken);
    }

    /// <summary>One query in the versions of <paramref name="scope"/>, answered with the ids of the application.</summary>
    public static async ValueTask<FactPage> FindAsync(
        IndexStoreBase reader, CollectionScope scope, FactQuery query, CancellationToken cancellationToken)
    {
        var page = await reader.FindFactsAsync(
            query with
            {
                Filter = scope.Apply(query.Filter),
                Document = query.Document is { } document
                    ? document with { CollectionId = scope.StoredIds.GetValueOrDefault(document.CollectionId, document.CollectionId) }
                    : null,
                LinkScope = query.LinkScope ?? query.Filter.CollectionIds,
                // A link without a collection stays in the one of its fact, which the store knows by the stored id.
                LinkedCollectionIds = query.LinkedCollectionIds is { } linked
                    ? [.. linked.Concat(linked.Where(scope.StoredIds.ContainsKey).Select(id => scope.StoredIds[id])).Distinct(StringComparer.Ordinal)]
                    : null,
            },
            cancellationToken);
        return page with { Items = [.. page.Items.Select(item => item with { CollectionId = scope.CollectionOf(item.CollectionId) ?? item.CollectionId })] };
    }

    /// <summary>
    /// Reads in the versions in use, and again when another one came into use meanwhile: the old one may have been deleted under the read. A
    /// snapshot of the store makes several reads one state.
    /// </summary>
    private static async ValueTask<T> ReadAsync<T>(
        IndexStoreBase store,
        IReadOnlyList<string> collectionIds,
        bool inSnapshot,
        Func<IndexStoreBase, CollectionScope, ValueTask<T>> read,
        CancellationToken cancellationToken)
    {
        while (true)
        {
            await using var snapshot = inSnapshot && store.Capabilities.ReadSnapshot == CapabilityLevel.Native
                ? await store.BeginReadSnapshotAsync(collectionIds[0], cancellationToken)
                : null;
            var scope = await CollectionScope.ReadAsync(snapshot?.Reader ?? store, collectionIds, cancellationToken);
            var result = await read(snapshot?.Reader ?? store, scope);
            if (snapshot is not null || !await scope.HasMovedAsync(store, cancellationToken))
            {
                return result;
            }
        }
    }

    private static string[] CollectionsOf(SearchFilter filter, string parameter)
    {
        ArgumentNullException.ThrowIfNull(filter, parameter);
        ArgumentNullException.ThrowIfNull(filter.CollectionIds, parameter);
        if (filter.CollectionIds.Count == 0)
        {
            throw new ArgumentException("A read of facts needs at least one collection.", parameter);
        }
        foreach (var collectionId in filter.CollectionIds)
        {
            CollectionId.ThrowIfInvalid(collectionId);
        }
        return [.. filter.CollectionIds.Distinct(StringComparer.Ordinal)];
    }
}
