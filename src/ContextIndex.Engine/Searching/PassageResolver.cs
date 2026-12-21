// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Rebuilding;
using ContextIndex.Engine.Storage;

namespace ContextIndex.Engine.Searching;

/// <summary>Finds the passage of a stored <see cref="PassageRef"/> again.</summary>
internal static class PassageResolver
{
    private const int PageSize = 200;

    public static async ValueTask<PassageResolution> ResolveAsync(
        IndexStoreBase store, PassageRef passage, CancellationToken cancellationToken)
    {
        // As a search: runs again as often as the version it looked in was replaced meanwhile (HybridSearcher.RankAsync).
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var scope = await CollectionScope.ReadAsync(store, [passage.CollectionId], cancellationToken);
            var ordinal = await FindAsync(store, scope.StoredIds[passage.CollectionId], passage, cancellationToken);
            if (ordinal is { } found)
            {
                return new PassageResolution(
                    found == passage.Ordinal ? PassageMatch.Exact : PassageMatch.Moved, passage with { Ordinal = found });
            }
            if (!await scope.HasMovedAsync(store, cancellationToken))
            {
                return new PassageResolution(PassageMatch.Missing, null);
            }
        }
    }

    /// <summary>The position of the text in its document, the nearest one when it occurs more than once.</summary>
    private static async ValueTask<int?> FindAsync(
        IndexStoreBase store, string storedId, PassageRef passage, CancellationToken cancellationToken)
    {
        if (await store.FindDocumentAsync(storedId, passage.SourceId, passage.DocumentKey, cancellationToken) is not { } document)
        {
            return null;
        }
        int? nearest = null;
        var from = 0;
        while (true)
        {
            var page = await store.GetDocumentChunkPageAsync(document.Id, from, PageSize, cancellationToken);
            foreach (var chunk in page.Where(chunk => chunk.TextHash == passage.TextHash))
            {
                if (nearest is null
                    || Math.Abs((long)chunk.Ordinal - passage.Ordinal) < Math.Abs((long)nearest.Value - passage.Ordinal))
                {
                    nearest = chunk.Ordinal;
                }
            }
            if (page.Count < PageSize || page[^1].Ordinal == int.MaxValue)
            {
                return nearest;
            }
            from = page[^1].Ordinal + 1;
        }
    }
}
