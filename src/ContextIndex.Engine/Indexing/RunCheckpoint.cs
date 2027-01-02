// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Text.Json;
using System.Text.Json.Serialization;
using ContextIndex.Engine.Storage;

namespace ContextIndex.Engine.Indexing;

/// <summary>
/// Where an interrupted run of a source stopped, kept in the store's meta under <see cref="IndexStoreBase.RunCheckpointMetaKey"/>, one
/// per collection and source: two collections that happen to share a source id each keep their own checkpoint.
/// It counts only for a run that would do the same work: same collection, same chunking, same kind of run.
/// </summary>
internal sealed record RunCheckpoint(string CollectionId, string Fingerprint, bool IgnoreChangeTokens, string Key)
{
    /// <summary>The next page of a source that is listed page by page; <see cref="Key"/> is then empty. Null for every other source.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Cursor { get; init; }

    /// <summary>With <see cref="Cursor"/>: how many documents of the pages before it the store had.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int Documents { get; init; }

    /// <summary>
    /// With <see cref="Cursor"/>: the id of the store's native sweep run the pages before it marked seen, so a resumed run can continue
    /// it (<see cref="IndexStoreBase.ContinueRunAsync"/>) and remove what neither half of the listing offers, without listing the pages
    /// before the cursor again. Null: there was none, or the store's sweep is not native.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? SweepRunId { get; init; }

    /// <summary>
    /// With <see cref="Cursor"/>: true once a page of this run, in this resume or an earlier one, had a problem or an unread part
    /// (<see cref="Sources.SourcePage.Problems"/>, <see cref="Sources.SourcePage.UnreadParts"/>). It stays true across every later
    /// resume of the same run, also one whose own pages are free of problems: that resume never revisits the page that had one, so it
    /// must not trust <see cref="IndexStoreBase.RemoveUnseenAsync"/> for what <see cref="SweepRunId"/> continues either -- the same as
    /// when the sweep run is no longer the latest, it falls back to a full listing.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool HadProblems { get; init; }

    /// <summary>The stored checkpoint, also one of another kind of run; null when there is none or it is not readable.</summary>
    public static async ValueTask<RunCheckpoint?> ReadAsync(
        IndexStoreBase store, string collectionId, Guid sourceId, CancellationToken cancellationToken)
    {
        if (await store.GetMetaAsync(IndexStoreBase.RunCheckpointMetaKey(collectionId, sourceId), cancellationToken) is not { } value)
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

    public ValueTask WriteAsync(IndexStoreBase store, string collectionId, Guid sourceId, CancellationToken cancellationToken) =>
        store.SetMetaAsync(IndexStoreBase.RunCheckpointMetaKey(collectionId, sourceId), JsonSerializer.Serialize(this), cancellationToken);

    public static ValueTask ClearAsync(IndexStoreBase store, string collectionId, Guid sourceId, CancellationToken cancellationToken) =>
        store.SetMetaAsync(IndexStoreBase.RunCheckpointMetaKey(collectionId, sourceId), null, cancellationToken);
}
