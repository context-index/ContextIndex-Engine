// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Text.Json;
using ContextIndex.Engine.Storage;

namespace ContextIndex.Engine.Indexing;

/// <summary>
/// Where an interrupted run of a source stopped (design 3.2), kept in the store's meta under <c>engine.run.&lt;source&gt;.checkpoint</c>.
/// It counts only for a run that would do the same work: same collection, same chunking, same kind of run.
/// </summary>
internal sealed record RunCheckpoint(string CollectionId, string Fingerprint, bool IgnoreChangeTokens, string Key)
{
    private static string MetaKey(Guid sourceId) => $"engine.run.{sourceId:D}.checkpoint";

    /// <summary>The stored checkpoint, also one of another kind of run; null when there is none or it is not readable.</summary>
    public static async ValueTask<RunCheckpoint?> ReadAsync(IndexStoreBase store, Guid sourceId, CancellationToken cancellationToken)
    {
        if (await store.GetMetaAsync(MetaKey(sourceId), cancellationToken) is not { } value)
        {
            return null;
        }
        try
        {
            return JsonSerializer.Deserialize<RunCheckpoint>(value);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public ValueTask WriteAsync(IndexStoreBase store, Guid sourceId, CancellationToken cancellationToken) =>
        store.SetMetaAsync(MetaKey(sourceId), JsonSerializer.Serialize(this), cancellationToken);

    public static ValueTask ClearAsync(IndexStoreBase store, Guid sourceId, CancellationToken cancellationToken) =>
        store.SetMetaAsync(MetaKey(sourceId), null, cancellationToken);
}
