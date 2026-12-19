// Copyright (c) 2026 Husam Ebish. All rights reserved. Licence terms to be added before the repository becomes public.

using ContextIndex.Engine.Events;
using ContextIndex.Engine.Runs;
using ContextIndex.Engine.Storage;

namespace ContextIndex.Engine.Indexing;

/// <summary>A document a connector offers: its key and its change token (null when the connector has none).</summary>
public sealed record SourceItem(string Key, string? ChangeToken);

/// <summary>The extracted form of a source item: the full text (hashed for <see cref="IndexDocument.ContentHash"/>) and its chunks.</summary>
public sealed record ExtractedDocument(string Kind, string Text, IReadOnlyList<DocumentChunk> Chunks)
{
    public string? Title { get; init; }

    public string? Language { get; init; }

    public IReadOnlyDictionary<string, string>? Attributes { get; init; }
}

/// <summary>Options of one synchronisation of a source.</summary>
public sealed record SyncOptions
{
    /// <summary>Fingerprint of the analyzer that extracts and chunks; a change forces re-chunking.</summary>
    public string? AnalyzerFingerprint { get; init; }

    /// <summary>Repair runs: read and hash every document even when its change token is unchanged.</summary>
    public bool IgnoreChangeTokens { get; init; }

    /// <summary>Delete stored documents the connector no longer offers.</summary>
    public bool RemoveMissing { get; init; } = true;

    /// <summary>Documents per store write.</summary>
    public int BatchSize { get; init; } = 64;

    /// <summary>
    /// Receives <see cref="StoreFeatureUnavailable"/> once per store when missing documents cannot be removed (sweep declared NoOp).
    /// </summary>
    public IEngineEventSink? Events { get; init; }

    /// <summary>
    /// The index run the synchronisation belongs to: its store writes are measured as <see cref="EngineStage.Write"/>, and
    /// <see cref="IndexRunner"/> publishes one <see cref="StageMeasured"/> for them when the run ends. Null: not measured.
    /// </summary>
    public IndexRunContext? Run { get; init; }
}

/// <summary>What a synchronisation did. <see cref="Extracted"/> counts calls of the extractor.</summary>
public sealed record SyncResult(
    int Skipped,
    int Extracted,
    int Unchanged,
    int RevisionsUpdated,
    int Reindexed,
    int Removed,
    IReadOnlyList<DocumentRejection> Rejected);

/// <summary>
/// Synchronises one source of a collection with a store using the skip rules of <see cref="DocumentChangeDetector"/>: unchanged
/// documents are skipped by change token first, then by content hash. Missing documents are removed through the store's sweep when
/// it supports one, otherwise by an explicit delete. Only optional store members whose capability allows the call are used.
/// </summary>
public static class SourceSynchronizer
{
    public static async ValueTask<SyncResult> SyncAsync(
        IndexStoreBase store,
        string collectionId,
        Guid sourceId,
        IAsyncEnumerable<SourceItem> items,
        Func<SourceItem, CancellationToken, ValueTask<ExtractedDocument>> extract,
        SyncOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(extract);
        CollectionId.ThrowIfInvalid(collectionId);
        options ??= new SyncOptions();
        ArgumentOutOfRangeException.ThrowIfLessThan(options.BatchSize, 1, nameof(options));

        var states = await store.GetDocumentStatesAsync(collectionId, sourceId, cancellationToken);
        var stored = new Dictionary<string, DocumentState>(states.Count, StringComparer.Ordinal);
        foreach (var state in states)
        {
            stored[state.Key] = state;
        }

        var sweepLevel = store.Capabilities.Sweep;
        var useSweep = options.RemoveMissing && sweepLevel is CapabilityLevel.Native or CapabilityLevel.Emulated;
        if (options.RemoveMissing && sweepLevel == CapabilityLevel.NoOp)
        {
            StoreFeatureNotices.ReportOnce(store, StoreFeature.Sweep, options.Events);
        }
        var run = useSweep ? await store.BeginRunAsync(collectionId, sourceId, cancellationToken) : null;

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var pendingSeen = new List<string>();
        var documents = new List<IndexDocument>();
        var revisions = new List<RevisionUpdate>();
        var rejected = new List<DocumentRejection>();
        int skipped = 0, extracted = 0, unchanged = 0, revisionsUpdated = 0, reindexed = 0;

        async ValueTask FlushAsync()
        {
            if (documents.Count + revisions.Count + pendingSeen.Count == 0)
            {
                return;
            }
            using var write = options.Run?.Measure(EngineStage.Write);
            if (documents.Count > 0)
            {
                var result = await store.UpsertDocumentsAsync(documents, cancellationToken);
                if (write is not null)
                {
                    write.Count = result.Written;
                }
                reindexed += result.Written;
                rejected.AddRange(result.Rejected);
                documents.Clear();
            }
            if (revisions.Count > 0)
            {
                revisionsUpdated += await store.UpdateRevisionsAsync(collectionId, revisions, cancellationToken);
                revisions.Clear();
            }
            if (run is not null && pendingSeen.Count > 0)
            {
                await store.MarkSeenAsync(run, pendingSeen, cancellationToken);
                pendingSeen.Clear();
            }
        }

        await foreach (var item in items.WithCancellation(cancellationToken))
        {
            if ((DocumentKey.Validate(item.Key) ?? ChangeToken.Validate(item.ChangeToken)) is { } reason)
            {
                rejected.Add(new DocumentRejection(collectionId, sourceId, item.Key, reason));
                continue;
            }
            if (!seen.Add(item.Key))
            {
                rejected.Add(new DocumentRejection(
                    collectionId, sourceId, item.Key, new EngineMessage(EngineMessageCodes.DuplicateKeyInBatch)));
                continue;
            }
            pendingSeen.Add(item.Key);
            stored.TryGetValue(item.Key, out var state);

            if (DocumentChangeDetector.CanSkipWithoutReading(
                    state, item.ChangeToken, options.AnalyzerFingerprint, options.IgnoreChangeTokens))
            {
                skipped++;
            }
            else
            {
                var document = await extract(item, cancellationToken);
                extracted++;
                var contentHash = ContentHash.Compute(document.Text);
                switch (DocumentChangeDetector.DecideAfterExtraction(state, item.ChangeToken, contentHash, options.AnalyzerFingerprint))
                {
                    case ContentDecision.Unchanged:
                        unchanged++;
                        break;
                    case ContentDecision.UpdateRevision:
                        revisions.Add(new RevisionUpdate(sourceId, item.Key, item.ChangeToken));
                        break;
                    default:
                        documents.Add(new IndexDocument
                        {
                            CollectionId = collectionId,
                            SourceId = sourceId,
                            Key = item.Key,
                            Kind = document.Kind,
                            ContentHash = contentHash,
                            ChangeToken = item.ChangeToken,
                            Title = document.Title,
                            Language = document.Language,
                            AnalyzerFingerprint = options.AnalyzerFingerprint,
                            Attributes = document.Attributes,
                            Chunks = document.Chunks,
                        });
                        break;
                }
            }

            if (documents.Count + revisions.Count + pendingSeen.Count >= options.BatchSize)
            {
                await FlushAsync();
            }
        }
        await FlushAsync();

        var removed = 0;
        if (run is not null)
        {
            using var write = options.Run?.Measure(EngineStage.Write);
            removed = await store.RemoveUnseenAsync(run, cancellationToken);
        }
        else if (options.RemoveMissing && sweepLevel == CapabilityLevel.NotSupported)
        {
            using var write = options.Run?.Measure(EngineStage.Write);
            var missing = stored.Keys.Where(key => !seen.Contains(key)).ToArray();
            removed = missing.Length == 0 ? 0 : await store.DeleteDocumentsAsync(collectionId, sourceId, missing, cancellationToken);
        }
        // Sweep NoOp: the store keeps missing documents by declaration.

        return new SyncResult(skipped, extracted, unchanged, revisionsUpdated, reindexed, removed, rejected);
    }
}
