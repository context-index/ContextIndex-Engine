// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Runtime.ExceptionServices;
using ContextIndex.Engine.Embeddings;
using ContextIndex.Engine.Events;
using ContextIndex.Engine.Indexing;
using ContextIndex.Engine.Runs;
using ContextIndex.Engine.Sources;
using ContextIndex.Engine.Storage;

namespace ContextIndex.Engine.Rebuilding;

/// <summary>
/// Builds a new version of a collection next to the one in use and swaps them when the new one is complete
/// (<see cref="CollectionVersions"/>). It has the write lease from the first to the last step.
/// </summary>
internal sealed class CollectionRebuilder(
    IndexStoreBase store, EngineStoreOpenResult opened, IRunJournal journal, IndexPipelineOptions options, IEmbeddingScheduler? scheduler = null)
{
    private readonly IndexPipeline _pipeline = new(store, opened, journal, options);
    private readonly IEngineEventSink? _events = options.Runner.Events;

    /// <summary>True when the last rebuild left the whole store in the engine's format.</summary>
    public bool IsStoreCurrent { get; private set; }

    /// <param name="collectionId">The collection.</param>
    /// <param name="sources">All its sources.</param>
    /// <param name="rebuild">Options of the rebuild.</param>
    /// <param name="otherCollections">The other collections the host has in the store: when all are current, the store is.</param>
    /// <param name="progress">Called on a thread-pool thread.</param>
    /// <param name="cancellationToken">Ends the run before the swap; what was built stays for the next rebuild.</param>
    public async ValueTask<RebuildResult> RunAsync(
        string collectionId,
        IReadOnlyList<CollectionSource> sources,
        RebuildOptions rebuild,
        IReadOnlyList<string> otherCollections,
        IProgress<RebuildProgress>? progress,
        CancellationToken cancellationToken)
    {
        var swapped = false;
        CollectionEmbeddingResult? embedded = null;
        long pendingFacts = 0;
        Exception? cleanupException = null;
        var run = await _pipeline.RunAsync(
            collectionId,
            sources,
            async (reports, context, token) =>
            {
                void Report(RebuildPhase phase, long done = 0, long? total = null, Guid? sourceId = null)
                {
                    var step = new RebuildProgress(collectionId, phase)
                    {
                        RunId = context.RunId, InstanceId = opened.Info.InstanceId, SourceId = sourceId, Done = done, Total = total,
                    };
                    _events?.Publish(step);
                    progress?.Report(step);
                }

                if (rebuild.Embeddings is not null)
                {
                    context.Progress?.Expect(EngineStage.Embed);
                }
                await using var lease = await _pipeline.AcquireAsync(collectionId, token);
                var versions = await PrepareAsync(collectionId, rebuild, token);
                var building = versions.Building!;
                Report(RebuildPhase.Documents);
                await _pipeline.SyncSourcesAsync(
                    collectionId,
                    building.StoredId,
                    sources,
                    new IndexRunOptions { ListsFromFirstPage = true },
                    new DocumentProgress(step => Report(RebuildPhase.Documents, step.Processed, step.Total, step.SourceId)),
                    reports,
                    context,
                    token);
                if (rebuild.Embeddings is { } provider)
                {
                    Report(RebuildPhase.Embeddings);
                    using var measured = context.MeasureTime(EngineStage.Embed, showsWorker: false);
                    var embedder = new CollectionEmbedder(store, provider, new CollectionEmbedderOptions
                    {
                        // Equal text has equal vectors only within one engine format.
                        ReuseStoredVectors = IndexPipeline.IsCurrent(versions),
                        Budget = options.Budget,
                        Scheduler = scheduler,
                        PoolEvents = _events,
                        Progress = context.Progress,
                        PageStored = result =>
                        {
                            measured.Count = result.Embedded;
                            Report(RebuildPhase.Embeddings, result.Embedded + result.Reused);
                        },
                    });
                    embedded = await embedder.RunAsync(building.StoredId, context.RunId, token);
                }
                Report(RebuildPhase.Validation);
                await ValidateAsync(versions, reports, rebuild, embedded, token);
                // As late as possible: what the application writes to the old version after this is pending in the new one.
                pendingFacts = await new FactSetCopier(store, _pipeline.FactVersions, options.BatchSize, _events)
                    .RunAsync(versions.Live.StoredId, building.StoredId, [.. sources.Select(source => source.Id)], token);
                token.ThrowIfCancellationRequested();

                // From here on without the token: the run must know on which side of the swap it ended.
                versions = await SwapAsync(collectionId, versions.Swap(rebuild.KeepPrevious));
                swapped = true;
                try
                {
                    _events?.Publish(new IndexSwapped(collectionId, IsReverted: false) { InstanceId = opened.Info.InstanceId });
                    Report(RebuildPhase.Cleanup);
                    await CollectionVersions.RemoveObsoleteAsync(store, collectionId, versions, token);
                    IsStoreCurrent = await MarkStoreAsync(otherCollections, token);
                }
                catch (Exception exception)
                {
                    cleanupException = exception;
                }
            },
            rebuild.Monitor,
            null,
            cancellationToken);
        return new RebuildResult(run) { IsSwapped = swapped, Embeddings = embedded, PendingFactSets = pendingFacts, CleanupException = cleanupException };
    }

    /// <summary>
    /// Deletes a collection's content under its current stored id, with the write lease held from before the stored id is resolved
    /// until after the delete (and the purge, when asked for): a rebuild step that starts concurrently either acquires the lease
    /// first and finishes, or waits and sees the collection already gone, never a resolve or a purge racing a swap.
    /// </summary>
    /// <param name="collectionId">The collection.</param>
    /// <param name="purgeVersions">True: also deletes the version-tracking record, and every version it still names, with
    /// <see cref="CollectionVersions.PurgeAsync"/>.</param>
    /// <param name="cancellationToken">Cancels the delete.</param>
    public async ValueTask RemoveAsync(string collectionId, bool purgeVersions, CancellationToken cancellationToken)
    {
        await using var lease = await _pipeline.AcquireAsync(collectionId, cancellationToken);
        var storedId = await CollectionVersions.ResolveAsync(store, collectionId, cancellationToken);
        await store.DeleteCollectionAsync(storedId, cancellationToken);
        if (purgeVersions)
        {
            await CollectionVersions.PurgeAsync(store, collectionId, cancellationToken);
        }
    }

    /// <summary>Deletes the version a rebuild replaced and kept. Returns false when there is none.</summary>
    public async ValueTask<bool> ConfirmAsync(string collectionId, CancellationToken cancellationToken)
    {
        await using var lease = await _pipeline.AcquireAsync(collectionId, cancellationToken);
        var versions = await CollectionVersions.ReadOrDefaultAsync(store, collectionId, cancellationToken);
        var confirms = versions.Previous is not null;
        if (confirms)
        {
            versions = versions.Confirm();
            await versions.WriteAsync(store, collectionId, cancellationToken);
        }
        await CollectionVersions.RemoveObsoleteAsync(store, collectionId, versions, cancellationToken);
        return confirms;
    }

    /// <summary>Discards an unfinished rebuild, otherwise goes back to the kept version. Returns false when there is neither.</summary>
    public async ValueTask<bool> RevertAsync(string collectionId, CancellationToken cancellationToken)
    {
        await using var lease = await _pipeline.AcquireAsync(collectionId, cancellationToken);
        var versions = await CollectionVersions.ReadOrDefaultAsync(store, collectionId, cancellationToken);
        var discards = versions.Building is not null;
        var reverts = !discards && versions.Previous is not null;
        if (discards)
        {
            versions = versions.DiscardBuilding();
            await versions.WriteAsync(store, collectionId, cancellationToken);
        }
        else if (reverts)
        {
            versions = await SwapAsync(collectionId, versions.Revert());
            _events?.Publish(new IndexSwapped(collectionId, IsReverted: true) { InstanceId = opened.Info.InstanceId });
        }
        await CollectionVersions.RemoveObsoleteAsync(store, collectionId, versions, cancellationToken);
        return discards || reverts;
    }

    /// <summary>Records the version to build: the one an interrupted rebuild left, or a new one.</summary>
    private async ValueTask<CollectionVersions> PrepareAsync(
        string collectionId, RebuildOptions rebuild, CancellationToken cancellationToken)
    {
        var versions = await CollectionVersions.ReadOrDefaultAsync(store, collectionId, cancellationToken);
        var space = rebuild.Embeddings?.Space.Id;
        if (!rebuild.AllowSpaceChange
            && await VectorSpaceGuard.ReadStoredAsync(store, versions.Live.StoredId, cancellationToken) is { } current
            && current != space)
        {
            throw new EmbeddingException(EngineMessage.Create(
                EngineMessageCodes.VectorSpaceMismatch, ("Stored", current), ("Requested", space ?? "none")));
        }
        if (versions.Building is { } left
            && (left.Format != EngineFormat.Current
                || (await VectorSpaceGuard.ReadStoredAsync(store, left.StoredId, cancellationToken) is { } started && started != space)))
        {
            versions = versions.DiscardBuilding();
        }
        if (versions.Building is null)
        {
            versions = versions.StartBuilding(collectionId);
            await versions.WriteAsync(store, collectionId, cancellationToken);
        }
        return await CollectionVersions.RemoveObsoleteAsync(store, collectionId, versions, cancellationToken);
    }

    /// <summary>Throws when a search in the new version would miss something the old one has.</summary>
    private async ValueTask ValidateAsync(
        CollectionVersions versions,
        IndexPipeline.RunReports reports,
        RebuildOptions rebuild,
        CollectionEmbeddingResult? embedded,
        CancellationToken cancellationToken)
    {
        if (reports.Sources.Exists(source => !source.IsComplete))
        {
            throw new RebuildException(new EngineMessage(EngineMessageCodes.RebuildSourceIncomplete));
        }
        var storedId = versions.Building!.StoredId;
        long lost = 0, unread = 0;
        foreach (var source in reports.Sources)
        {
            var documents = source.Documents;
            var expected = documents.Skipped + documents.Unchanged + documents.RevisionsUpdated + documents.Reindexed;
            var states = await store.GetDocumentStatesAsync(storedId, source.SourceId, cancellationToken);
            lost += Math.Max(0, expected - states.Count);
            var built = states.Select(state => state.Key).ToHashSet(StringComparer.Ordinal);
            var skipped = source.Skipped.Where(entry => entry.Reason != SourceSkipReason.Link).Select(entry => entry.Key);
            foreach (var key in documents.Unread.Concat(skipped).Where(key => !built.Contains(key) && DocumentKey.IsValid(key)))
            {
                unread += await store.FindDocumentAsync(versions.Live.StoredId, source.SourceId, key, cancellationToken) is null ? 0 : 1;
            }
        }
        long withoutVector = 0;
        if (rebuild.Embeddings is { } provider)
        {
            var pending = await store.GetPendingEmbeddingsPageAsync(storedId, provider.Space.Id, null, 1, cancellationToken);
            withoutVector = pending.Items.Count == 0 ? 0 : Math.Max(1, embedded!.Failed);
        }
        // What the store lost is never acceptable; what the sources or the model did not deliver is the host's decision.
        var storeFailed = lost > 0 || (withoutVector > 0 && embedded!.Failed == 0);
        if (storeFailed || (!rebuild.AllowMissingContent && unread + withoutVector > 0))
        {
            throw new RebuildException(EngineMessage.Create(
                EngineMessageCodes.RebuildIncomplete, ("Documents", lost + unread), ("Passages", withoutVector)));
        }
    }

    /// <summary>
    /// Writes the new state and reads it back. Only what the store returns counts: a write can arrive although it reported a failure.
    /// </summary>
    private async ValueTask<CollectionVersions> SwapAsync(string collectionId, CollectionVersions versions)
    {
        Exception? failure = null;
        try
        {
            await versions.WriteAsync(store, collectionId, CancellationToken.None);
        }
        catch (Exception exception)
        {
            failure = exception;
        }
        var stored = await CollectionVersions.ReadOrDefaultAsync(store, collectionId, CancellationToken.None);
        if (stored.Live != versions.Live)
        {
            if (failure is not null)
            {
                ExceptionDispatchInfo.Throw(failure);
            }
            throw new StoreFailureException(EngineMessage.Create(EngineMessageCodes.StoreFailed, ("Error", "SwapNotStored")));
        }
        return stored;
    }

    /// <summary>
    /// Gives the store the engine's format when every collection of the host has it. A collection the host did not name is safe: it
    /// states its own format, and its runs still ask for a rebuild.
    /// </summary>
    private async ValueTask<bool> MarkStoreAsync(IReadOnlyList<string> otherCollections, CancellationToken cancellationToken)
    {
        if (await store.GetFormatFingerprintAsync(cancellationToken) == EngineFormat.Current)
        {
            return true;
        }
        foreach (var other in otherCollections)
        {
            if (!IndexPipeline.IsCurrent(await CollectionVersions.ReadOrDefaultAsync(store, other, cancellationToken)))
            {
                return false;
            }
        }
        await store.SetFormatFingerprintAsync(EngineFormat.Current, cancellationToken);
        return true;
    }

    private sealed class DocumentProgress(Action<IndexProgress> report) : IProgress<IndexProgress>
    {
        public void Report(IndexProgress value) => report(value);
    }
}
