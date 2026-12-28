// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Threading.Channels;
using ContextIndex.Engine.Embeddings;
using ContextIndex.Engine.Indexing;
using ContextIndex.Engine.Rebuilding;
using ContextIndex.Engine.Storage;

namespace ContextIndex.Engine.Stores;

/// <summary>
/// Copies collections from one index store into another, for example from a PostgreSQL index into an SQLite file that is then sealed
/// and signed. Nothing is chunked or embedded again.
/// </summary>
public static class CollectionCopy
{
    /// <summary>
    /// Copies what a search needs: the documents with their passages, vectors and facts, the graphs, the format of the index, and what the
    /// engine records about each collection (the version in use, the vector space, the sources). The copy is read with reads only, so the
    /// source may be open with <see cref="StoreOpenMode.ReadOnly"/>. Run journals, conversations and other meta data of the host stay behind.
    /// <para>
    /// With a source that has read snapshots (SQLite, PostgreSQL) all collections are of one moment. Of a rebuilt collection only the version
    /// in use is copied, under its stored id, with the record that leads searches to it. Documents and passages get new ids.
    /// </para>
    /// </summary>
    /// <param name="source">An open store. It is not changed.</param>
    /// <param name="target">
    /// A store open for writing that has no document in these collections. When the copy fails, it holds a part of it: use a new one.
    /// </param>
    /// <param name="collectionIds">The collections, by the ids the host searches with. Each needs at least one document.</param>
    /// <param name="metaKeys">
    /// Further meta keys of the source to copy, for example <c>engine.probe-vectors.</c> followed by the probe key of an ONNX provider.
    /// </param>
    /// <param name="cancellationToken">Ends the copy.</param>
    /// <exception cref="InvalidOperationException">
    /// A collection is empty in the source or not empty in the target, the source holds protected values and is not read through
    /// <see cref="ValueProtectingIndexStore"/>, or the target did not take everything.
    /// </exception>
    public static async ValueTask CopyAsync(
        IndexStoreBase source,
        IndexStoreBase target,
        IReadOnlyList<string> collectionIds,
        IReadOnlyList<string>? metaKeys = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(collectionIds);
        if (collectionIds.Count == 0)
        {
            throw new ArgumentException("Name at least one collection.", nameof(collectionIds));
        }
        foreach (var collectionId in collectionIds)
        {
            CollectionId.ThrowIfInvalid(collectionId);
        }
        if (!source.IsOpen || target.OpenMode != StoreOpenMode.ReadWrite)
        {
            throw new InvalidOperationException("The source has to be open, and the target open for writing.");
        }

        await using var snapshot = source.Capabilities.IsCallable(StoreFeature.ReadSnapshot)
            ? await source.BeginReadSnapshotAsync(collectionIds[0], cancellationToken)
            : null;
        var reader = snapshot?.Reader ?? source;
        // The stored values are bound to their index: copied as they are, nobody could read them.
        if (reader is not ValueProtectingIndexStore
            && await reader.GetMetaAsync(ValueProtectingIndexStore.KeyCheckMetaKey, cancellationToken) is not null)
        {
            throw new InvalidOperationException("The source holds protected values. Copy from a ValueProtectingIndexStore around it.");
        }

        // Everything that can be refused is refused before the first write.
        var plan = new List<(string Id, CollectionVersions? Versions, string StoredId, StoreStatistics Statistics)>();
        foreach (var collectionId in collectionIds.Distinct(StringComparer.Ordinal))
        {
            var versions = await CollectionVersions.ReadAsync(reader, collectionId, cancellationToken);
            var storedId = versions?.Live.StoredId ?? collectionId;
            var statistics = await reader.GetStatisticsAsync(storedId, cancellationToken);
            if (statistics.Documents == 0)
            {
                throw new InvalidOperationException($"The source has no document in the collection {collectionId}.");
            }
            if (statistics.Facts is null && reader.Capabilities.IsCallable(StoreFeature.Facts))
            {
                throw new InvalidOperationException("The source has facts of a newer engine, which this one cannot copy.");
            }
            if ((await target.ListDocumentsAsync(new DocumentListQuery(storedId) { Limit = 1 }, cancellationToken)).Items.Count > 0)
            {
                throw new InvalidOperationException($"The target already has documents in the collection {collectionId}.");
            }
            plan.Add((collectionId, versions, storedId, statistics));
        }

        var format = await reader.GetFormatFingerprintAsync(cancellationToken);
        if (format is not null)
        {
            if (await target.GetFormatFingerprintAsync(cancellationToken) is { } other && other != format)
            {
                throw new InvalidOperationException("The target has content of another engine format.");
            }
            await target.SetFormatFingerprintAsync(format, cancellationToken);
        }

        foreach (var (collectionId, versions, storedId, statistics) in plan)
        {
            await CopyDocumentsAsync(reader, target, storedId, cancellationToken);
            var copied = await target.GetStatisticsAsync(storedId, cancellationToken);
            if (copied.Documents != statistics.Documents || copied.Chunks != statistics.Chunks
                || (statistics.Vectors is { } vectors && copied.Vectors is { } copiedVectors && vectors != copiedVectors)
                || (statistics.Facts ?? 0) != (copied.Facts ?? 0))
            {
                throw new InvalidOperationException($"The copy of the collection {collectionId} is not complete.");
            }

            if (versions is not null)
            {
                // Only the version in use was copied, so only that one is recorded.
                await new CollectionVersions(versions.Live) { LastNumber = versions.LastNumber }
                    .WriteAsync(target, collectionId, cancellationToken);
            }
            await CopyMetaAsync(reader, target, VectorSpaceGuard.MetaKey(storedId), cancellationToken);
            await CopyMetaAsync(reader, target, CollectionSources.MetaKey(storedId), cancellationToken);
            if (reader.Capabilities.IsCallable(StoreFeature.Graph))
            {
                // A host may keep a graph under either id.
                foreach (var graphId in new[] { collectionId, storedId }.Distinct(StringComparer.Ordinal))
                {
                    var graph = await reader.GetGraphAsync(graphId, cancellationToken);
                    if (graph.Nodes.Count > 0 || graph.Edges.Count > 0)
                    {
                        await target.ReplaceGraphAsync(graphId, graph, cancellationToken);
                    }
                }
            }
        }

        foreach (var key in metaKeys ?? [])
        {
            await CopyMetaAsync(reader, target, key, cancellationToken);
        }
    }

    private static async ValueTask CopyMetaAsync(
        IndexStoreBase source, IndexStoreBase target, string key, CancellationToken cancellationToken)
    {
        if (await source.GetMetaAsync(key, cancellationToken) is { } value)
        {
            await target.SetMetaAsync(key, value, cancellationToken);
        }
    }

    private static async ValueTask CopyDocumentsAsync(
        IndexStoreBase source, IndexStoreBase target, string storedId, CancellationToken cancellationToken)
    {
        // A store pushes its export and pulls its import; a few documents wait between the two.
        var bridge = new Bridge();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var export = Task.Run(async () =>
        {
            try
            {
                await source.ExportAsync(storedId, bridge, stop.Token);
                bridge.Complete(null);
            }
            catch (Exception exception)
            {
                // Thrown again by the import, which reads from the bridge.
                bridge.Complete(exception);
            }
        }, CancellationToken.None);
        ImportResult result;
        try
        {
            result = await target.ImportAsync(bridge, cancellationToken);
        }
        finally
        {
            await stop.CancelAsync();
            await export;
        }
        if (result.Rejected.Count > 0)
        {
            // Without the keys of the documents, which can name people.
            throw new InvalidOperationException(
                $"The target refused {result.Rejected.Count} documents, the first with {result.Rejected[0].Reason.Code}.");
        }
    }

    private sealed class Bridge : IStoreExportWriter, IStoreImportReader
    {
        private readonly Channel<ExportedDocument> _channel = Channel.CreateBounded<ExportedDocument>(4);

        public ValueTask WriteAsync(ExportedDocument document, CancellationToken cancellationToken) =>
            _channel.Writer.WriteAsync(document, cancellationToken);

        public IAsyncEnumerable<ExportedDocument> ReadAsync(CancellationToken cancellationToken) =>
            _channel.Reader.ReadAllAsync(cancellationToken);

        public void Complete(Exception? exception) => _channel.Writer.TryComplete(exception);
    }
}
