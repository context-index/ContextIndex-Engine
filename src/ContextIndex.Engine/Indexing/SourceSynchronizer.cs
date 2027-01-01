// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Events;
using ContextIndex.Engine.Facts;
using ContextIndex.Engine.Runs;
using ContextIndex.Engine.Sources;
using ContextIndex.Engine.Storage;

namespace ContextIndex.Engine.Indexing;

/// <summary>A document a connector offers: its key and its change token (null when the connector has none).</summary>
/// <param name="Key">The document key within the source.</param>
/// <param name="ChangeToken">The change token, or null when the connector has none.</param>
public sealed record SourceItem(string Key, string? ChangeToken);

/// <summary>The extracted form of a source item: the full text (hashed for <see cref="IndexDocument.ContentHash"/>) and its chunks.</summary>
/// <param name="Kind">The kind of the document (for example <c>markdown</c>).</param>
/// <param name="Text">The full text.</param>
/// <param name="Chunks">The passages the text was cut into.</param>
public sealed record ExtractedDocument(string Kind, string Text, IReadOnlyList<DocumentChunk> Chunks)
{
    /// <summary>Title to show, or null.</summary>
    public string? Title { get; init; }

    /// <summary>Language of the document, or null when unknown.</summary>
    public string? Language { get; init; }

    /// <summary>Values to store with the document.</summary>
    public IReadOnlyDictionary<string, string>? Attributes { get; init; }

    /// <summary><see cref="Engine.ContentHash"/> of the text when <see cref="Text"/> does not hold it; null: it is computed.</summary>
    internal string? ContentHash { get; init; }

    /// <summary>Reads the chunks while they are written, for a document too large for memory; <see cref="Chunks"/> is then empty.</summary>
    internal Func<CancellationToken, IAsyncEnumerable<DocumentChunk>>? StreamedChunks { get; init; }

    /// <summary>Makes the facts of the document; null: nobody does.</summary>
    internal DocumentFactReader? Facts { get; init; }

    /// <summary>Why the document has no text to index. It is rejected, and an older version in the store is removed.</summary>
    internal EngineMessage? Refusal { get; init; }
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
    /// <see cref="IndexRunner"/> publishes one <see cref="StageMeasured"/> for them when the run ends. Every finished document is reported to its
    /// <see cref="IndexRunContext.Progress"/> (<see cref="EngineStage.Parse"/>). Null: not measured.
    /// </summary>
    public IndexRunContext? Run { get; init; }

    /// <summary>The fingerprint of one document, when the documents have different analyzers; null: <see cref="AnalyzerFingerprint"/>.</summary>
    internal Func<string, string>? FingerprintOf { get; init; }

    /// <summary>The facts the run makes; null: none.</summary>
    internal FactRenewal? Facts { get; init; }

    /// <summary>Stored documents to keep although the source does not offer them.</summary>
    internal IEnumerable<string> KeepKeys { get; init; } = [];

    /// <summary>Asked after the last item: whether a stored document the source did not offer stays. Null: none does.</summary>
    internal Func<string, bool>? KeepsMissing { get; init; }

    /// <summary>Asked after the last item: whether <see cref="RemoveMissing"/> still holds. Null: it does.</summary>
    internal Func<bool>? MayRemove { get; init; }

    /// <summary>Called for every null among the items, when everything before it is committed.</summary>
    internal Func<SyncCommit, CancellationToken, ValueTask>? PageCommitted { get; init; }

    /// <summary>The last key an interrupted run of the same kind committed; the items must be ordered by key (ordinal).</summary>
    internal string? ResumeAfterKey { get; init; }

    /// <summary>
    /// The id of a native sweep run to continue (<see cref="IndexStoreBase.ContinueRunAsync"/>) instead of beginning a new one; what it
    /// already marked seen still counts towards <see cref="RemoveMissing"/>. Null: begins a new run, as always.
    /// </summary>
    internal long? ContinueSweepRunId { get; init; }

    /// <summary>Called after every commit.</summary>
    internal Func<SyncCommit, CancellationToken, ValueTask>? Committed { get; init; }

    /// <summary>Waited for before every item; when it does not complete at once, the batch is committed first.</summary>
    internal Func<CancellationToken, ValueTask>? Pause { get; init; }

    /// <summary>A batch is written when its passages reach this many characters, so that its memory does not depend on the batch size.</summary>
    internal long MaxBatchCharacters { get; init; } = SourceSynchronizer.MaxBatchCharacters;
}

/// <summary>What has been committed so far. <paramref name="LastKey"/> is the last key all of whose predecessors are done.</summary>
internal sealed record SyncCommit(SyncResult Result, int Processed, string? LastKey);

/// <summary>What a synchronisation did. <see cref="Extracted"/> counts calls of the extractor.</summary>
/// <param name="Skipped">Documents that were not read because their change token and analyzer fingerprint were those of the stored version.</param>
/// <param name="Extracted">Documents the extractor read.</param>
/// <param name="Unchanged">Read documents whose content and change token were those of the stored version, so no passage was written.</param>
/// <param name="RevisionsUpdated">Read documents whose content was unchanged but whose change token differed; only the token was stored (and facts that were missing).</param>
/// <param name="Reindexed">Documents that were written to the store.</param>
/// <param name="Removed">Documents removed because the source no longer offers them.</param>
/// <param name="Rejected">Documents that were refused, with the reason.</param>
public sealed record SyncResult(
    int Skipped,
    int Extracted,
    int Unchanged,
    int RevisionsUpdated,
    int Reindexed,
    int Removed,
    IReadOnlyList<DocumentRejection> Rejected)
{
    /// <summary>The part of <see cref="Skipped"/> that was not read again because an interrupted run had committed it.</summary>
    public int Resumed { get; init; }

    /// <summary>
    /// Sets of facts that were written, one for each document and producer (<see cref="IndexPipelineOptions.FactExtractors"/>), also empty ones and
    /// those that only say why there are no facts.
    /// </summary>
    public int FactSets { get; init; }

    /// <summary>
    /// Documents whose facts could not be made, once for each producer, with the reason. Their text is indexed. After
    /// <see cref="EngineMessageCodes.FactsFailed"/> and <see cref="EngineMessageCodes.FactsTimeout"/> the next run tries again; after every
    /// other reason only when the document or the version of the producer has changed.
    /// </summary>
    public IReadOnlyList<DocumentRejection> FactProblems { get; init; } = [];

    /// <summary>Documents that could not be read and whose older version, if there is one, stays.</summary>
    internal IReadOnlyList<string> Unread { get; init; } = [];

    /// <summary>The id of the native sweep run this synchronisation used, if any; a later run can continue it (<see cref="SyncOptions.ContinueSweepRunId"/>).</summary>
    internal long? SweepRunId { get; init; }

    /// <summary>Of <see cref="Reindexed"/>: documents the source did not have before.</summary>
    public int Added { get; init; }

    /// <summary>Of <see cref="Reindexed"/>: documents that replaced an earlier version.</summary>
    public int Changed { get; init; }

    /// <summary>Passages written for the documents of <see cref="Reindexed"/>; a renewal that only writes facts and the token writes none.</summary>
    public int PassagesWritten { get; init; }
}

/// <summary>
/// Synchronises one source of a collection with a store using the skip rules of <see cref="DocumentChangeDetector"/>: unchanged
/// documents are skipped by change token first, then by content hash. Missing documents are removed through the store's sweep when
/// it supports one, otherwise by an explicit delete. Only optional store members whose capability allows the call are used.
/// <para>A <see cref="SourceReadException"/> of the extractor rejects only its document: what the store has of it stays until the
/// document can be read again or is no longer offered. Every other exception ends the synchronisation.</para>
/// <para>A document whose facts are missing or have another version is read although it is unchanged. When its content is the stored one,
/// only the facts are written: passages and vectors stay.</para>
/// </summary>
public static class SourceSynchronizer
{
    /// <summary>The default of <see cref="SyncOptions.MaxBatchCharacters"/>.</summary>
    internal const long MaxBatchCharacters = 4_000_000;

    /// <summary>Documents that are marked as still existing in one call after the last item.</summary>
    private const int MaxKeptKeys = 1_000;

    /// <summary>Brings the documents of one source in the store up to date.</summary>
    public static ValueTask<SyncResult> SyncAsync(
        IndexStoreBase store,
        string collectionId,
        Guid sourceId,
        IAsyncEnumerable<SourceItem> items,
        Func<SourceItem, CancellationToken, ValueTask<ExtractedDocument>> extract,
        SyncOptions? options = null,
        CancellationToken cancellationToken = default) =>
        SyncPagesAsync(store, collectionId, sourceId, items, extract, options, cancellationToken);

    /// <summary>As <see cref="SyncAsync"/>. A null among the items ends a page: what came before is committed, also when the batch is not full.</summary>
    internal static async ValueTask<SyncResult> SyncPagesAsync(
        IndexStoreBase store,
        string collectionId,
        Guid sourceId,
        IAsyncEnumerable<SourceItem?> items,
        Func<SourceItem, CancellationToken, ValueTask<ExtractedDocument>> extract,
        SyncOptions? options,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(extract);
        CollectionId.ThrowIfInvalid(collectionId);
        options ??= new SyncOptions();
        ArgumentOutOfRangeException.ThrowIfLessThan(options.BatchSize, 1, nameof(options));
        ArgumentOutOfRangeException.ThrowIfLessThan(options.MaxBatchCharacters, 1, nameof(options));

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
        var continueId = options.ContinueSweepRunId;
        var run = useSweep
            ? continueId is { } id
                ? await store.ContinueRunAsync(collectionId, sourceId, id, cancellationToken)
                : await store.BeginRunAsync(collectionId, sourceId, cancellationToken)
            : null;
        // A store that cannot truly continue a run is free to begin a new one instead (IndexStoreBase.ContinueRunAsync); that new run
        // has not seen the pages before the resumed cursor, so removing what it did not see would delete documents this call never
        // revisited. Only a genuine continuation, confirmed by its id, may still remove what the source no longer offers.
        var sweepContinued = continueId is null || run?.RunId == continueId;

        var offered = new HashSet<string>(StringComparer.Ordinal);
        var kept = new HashSet<string>(StringComparer.Ordinal);
        var pendingKept = new List<string>();
        var documents = new List<(IndexDocument Document, bool IsNew)>();
        var revisions = new List<RevisionUpdate>();
        // Unchanged documents with new facts. Those of a streamed document are written alone, because its passages are not in memory.
        var renewals = new List<(IndexDocument Document, bool HasNewToken)>();
        var streamedRenewals = new List<FactSetWrite>();
        var factProblems = new List<DocumentRejection>();
        var factSets = 0;
        var rejected = new List<DocumentRejection>();
        var unread = new List<string>();
        int skipped = 0, resumed = 0, extracted = 0, unchanged = 0, revisionsUpdated = 0, reindexed = 0, added = 0, changed = 0, processed = 0, pending = 0;
        var passagesWritten = 0;
        long batchCharacters = 0;
        string? lastKey = null;

        SyncResult Result(int removed) =>
            new(skipped, extracted, unchanged, revisionsUpdated, reindexed, removed, rejected)
            {
                Resumed = resumed, Unread = unread, FactSets = factSets, FactProblems = factProblems,
                SweepRunId = run?.RunId, Added = added, Changed = changed, PassagesWritten = passagesWritten,
            };

        void Keep(string key)
        {
            if (kept.Add(key))
            {
                pendingKept.Add(key);
            }
        }

        void Reject(string key, EngineMessage reason) => rejected.Add(new DocumentRejection(collectionId, sourceId, key, reason));

        void CountFacts(IEnumerable<IndexDocument> written, IReadOnlyList<DocumentRejection> refused)
        {
            var keys = refused.Select(rejection => rejection.Key).ToHashSet(StringComparer.Ordinal);
            factSets += written.Where(document => !keys.Contains(document.Key)).Sum(document => document.FactSets?.Count ?? 0);
        }

        void CountReindexed(IEnumerable<(IndexDocument Document, bool IsNew, int Passages)> written, IReadOnlyList<DocumentRejection> refused)
        {
            var keys = refused.Select(rejection => rejection.Key).ToHashSet(StringComparer.Ordinal);
            foreach (var (document, isNew, passages) in written.Where(item => !keys.Contains(item.Document.Key)))
            {
                if (isNew)
                {
                    added++;
                }
                else
                {
                    changed++;
                }
                passagesWritten += passages;
            }
        }

        async ValueTask FlushAsync()
        {
            if (pending == 0)
            {
                return;
            }
            if (documents.Count + renewals.Count + streamedRenewals.Count + revisions.Count + pendingKept.Count > 0)
            {
                using var write = options.Run?.Measure(EngineStage.Write);
                if (documents.Count > 0)
                {
                    var result = await store.UpsertDocumentsAsync([.. documents.Select(item => item.Document)], cancellationToken);
                    if (write is not null)
                    {
                        write.Count = result.Written;
                    }
                    reindexed += result.Written;
                    rejected.AddRange(result.Rejected);
                    CountFacts(documents.Select(item => item.Document), result.Rejected);
                    CountReindexed(documents.Select(item => (item.Document, item.IsNew, item.Document.Chunks.Count)), result.Rejected);
                    documents.Clear();
                }
                if (renewals.Count > 0)
                {
                    // The content is the stored one: the store keeps the passages with their vectors and writes the facts and the token.
                    IndexDocument[] renewed = [.. renewals.Select(renewal => renewal.Document)];
                    var result = await store.UpsertDocumentsAsync(renewed, cancellationToken);
                    if (write is not null)
                    {
                        write.Count += result.Written;
                    }
                    rejected.AddRange(result.Rejected);
                    CountFacts(renewed, result.Rejected);
                    revisionsUpdated += renewals.Count(renewal => renewal.HasNewToken);
                    renewals.Clear();
                }
                if (streamedRenewals.Count > 0)
                {
                    var result = await store.ReplaceFactSetsAsync(collectionId, streamedRenewals, cancellationToken);
                    factSets += result.Written;
                    factProblems.AddRange(result.Rejected);
                    streamedRenewals.Clear();
                }
                batchCharacters = 0;
                if (revisions.Count > 0)
                {
                    revisionsUpdated += await store.UpdateRevisionsAsync(collectionId, revisions, cancellationToken);
                    revisions.Clear();
                }
                if (run is not null && pendingKept.Count > 0)
                {
                    await store.MarkSeenAsync(run, pendingKept, cancellationToken);
                }
                pendingKept.Clear();
            }
            pending = 0;
            if (options.Committed is not null)
            {
                await options.Committed(new SyncCommit(Result(0), processed, lastKey), cancellationToken);
            }
        }

        async ValueTask WriteStreamedAsync(
            IndexDocument document, bool isNew, Func<CancellationToken, IAsyncEnumerable<DocumentChunk>> chunks)
        {
            // The batch first: documents are committed in the order they are offered.
            await FlushAsync();
            using var write = options.Run?.Measure(EngineStage.Write);
            UpsertResult result;
            var passages = 0;
            if (store.Capabilities.IsCallable(StoreFeature.StreamedWrite))
            {
                result = await store.UpsertStreamedDocumentAsync(document, Counted(), cancellationToken);
            }
            else
            {
                var collected = new List<DocumentChunk>();
                await foreach (var chunk in chunks(cancellationToken).WithCancellation(cancellationToken))
                {
                    collected.Add(chunk);
                }
                passages = collected.Count;
                result = await store.UpsertDocumentsAsync([document with { Chunks = collected }], cancellationToken);
            }
            if (write is not null)
            {
                write.Count = result.Written;
            }
            reindexed += result.Written;
            rejected.AddRange(result.Rejected);
            CountFacts([document], result.Rejected);
            CountReindexed([(document, isNew, passages)], result.Rejected);

            async IAsyncEnumerable<DocumentChunk> Counted()
            {
                await foreach (var chunk in chunks(cancellationToken).WithCancellation(cancellationToken))
                {
                    passages++;
                    yield return chunk;
                }
            }
        }

        async ValueTask ProcessAsync(SourceItem item)
        {
            if ((DocumentKey.Validate(item.Key) ?? ChangeToken.Validate(item.ChangeToken)) is { } reason)
            {
                Reject(item.Key, reason);
                return;
            }
            if (!offered.Add(item.Key))
            {
                Reject(item.Key, new EngineMessage(EngineMessageCodes.DuplicateKeyInBatch));
                return;
            }
            stored.TryGetValue(item.Key, out var state);
            var fingerprint = options.FingerprintOf?.Invoke(item.Key) ?? options.AnalyzerFingerprint;
            var missingFacts = options.Facts?.MissingOf(item.Key) ?? [];
            if (missingFacts.Count == 0 && DocumentChangeDetector.CanSkipWithoutReading(
                    state, item.ChangeToken, fingerprint, options.IgnoreChangeTokens))
            {
                skipped++;
                Keep(item.Key);
                return;
            }
            if (missingFacts.Count == 0 && WasCommittedBefore(item, state, fingerprint, options))
            {
                skipped++;
                resumed++;
                Keep(item.Key);
                return;
            }

            extracted++;
            try
            {
                var document = await extract(item, cancellationToken);
                if (document.Refusal is { } refusal)
                {
                    // It has no text (any more): what the store has of it goes with the missing documents.
                    Reject(item.Key, refusal);
                    return;
                }
                var contentHash = document.ContentHash ?? ContentHash.Compute(document.Text);
                var decision = DocumentChangeDetector.DecideAfterExtraction(state, item.ChangeToken, contentHash, fingerprint);
                // New content: every older set goes with it. The same content: only what is missing.
                var facts = options.Facts is null || document.Facts is null
                    ? DocumentFacts.None
                    : await document.Facts.ReadAsync(decision == ContentDecision.Reindex ? options.Facts.Of(item.Key) : missingFacts, cancellationToken);
                foreach (var problem in facts.Problems)
                {
                    factProblems.Add(new DocumentRejection(collectionId, sourceId, item.Key, problem));
                }
                // With facts, the token goes with them, unless the document is streamed.
                var renews = decision != ContentDecision.Reindex && facts.Sets.Count > 0;
                if (decision == ContentDecision.Unchanged)
                {
                    unchanged++;
                }
                else if (decision == ContentDecision.UpdateRevision && (!renews || document.StreamedChunks is not null))
                {
                    revisions.Add(new RevisionUpdate(sourceId, item.Key, item.ChangeToken));
                }
                if (renews && document.StreamedChunks is not null)
                {
                    streamedRenewals.AddRange(facts.Sets.Select(set => new FactSetWrite(sourceId, item.Key, contentHash, set)));
                }
                if (decision != ContentDecision.Reindex && (!renews || document.StreamedChunks is not null))
                {
                    Keep(item.Key);
                    return;
                }
                var indexed = new IndexDocument
                {
                    CollectionId = collectionId,
                    SourceId = sourceId,
                    Key = item.Key,
                    Kind = document.Kind,
                    ContentHash = contentHash,
                    ChangeToken = item.ChangeToken,
                    Title = document.Title,
                    Language = document.Language,
                    AnalyzerFingerprint = fingerprint,
                    Attributes = document.Attributes,
                    Chunks = document.Chunks,
                    FactSets = facts.Sets.Count == 0 ? null : facts.Sets,
                };
                if (document.StreamedChunks is { } chunks)
                {
                    await WriteStreamedAsync(indexed, state is null, chunks);
                    Keep(item.Key);
                    return;
                }
                if (renews)
                {
                    renewals.Add((indexed, HasNewToken: decision == ContentDecision.UpdateRevision));
                }
                else
                {
                    documents.Add((indexed, state is null));
                }
                Keep(item.Key);
                foreach (var chunk in indexed.Chunks)
                {
                    batchCharacters += chunk.Text.Length;
                }
                batchCharacters += facts.Sets.Sum(set => set.Facts.Sum(SizeOf));
            }
            catch (SourceReadException exception)
            {
                Reject(item.Key, exception.EngineMessage);
                // Someone has just restricted the document: its text leaves the index too. Any other failure says nothing about the text.
                if (exception.EngineMessage.Code != EngineMessageCodes.DocumentEncrypted)
                {
                    Keep(item.Key);
                    unread.Add(item.Key);
                }
            }
        }

        foreach (var key in options.KeepKeys)
        {
            if (stored.ContainsKey(key))
            {
                Keep(key);
                pending++;
            }
        }
        await foreach (var item in items.WithCancellation(cancellationToken))
        {
            if (item is null)
            {
                await FlushAsync();
                if (options.PageCommitted is not null)
                {
                    await options.PageCommitted(new SyncCommit(Result(0), processed, lastKey), cancellationToken);
                }
                continue;
            }
            if (options.Pause is { } pause)
            {
                var waiting = pause(cancellationToken);
                if (!waiting.IsCompleted)
                {
                    // A pause can be long: it holds no unwritten documents, and cancelling it loses none of the documents read.
                    await FlushAsync();
                }
                await waiting;
            }
            await ProcessAsync(item);
            processed++;
            options.Run?.Progress?.Advance(EngineStage.Parse);
            pending++;
            lastKey = offered.Contains(item.Key) ? item.Key : lastKey;
            if (pending >= options.BatchSize || batchCharacters >= options.MaxBatchCharacters)
            {
                await FlushAsync();
            }
        }
        var removes = options.RemoveMissing && (options.MayRemove?.Invoke() ?? true);
        if (removes && options.KeepsMissing is { } keepsMissing)
        {
            foreach (var key in stored.Keys.Where(key => !offered.Contains(key) && keepsMissing(key)))
            {
                Keep(key);
                pending++;
                if (pendingKept.Count >= MaxKeptKeys)
                {
                    await FlushAsync();
                }
            }
        }
        await FlushAsync();

        var removed = 0;
        if (removes && run is not null && sweepContinued)
        {
            using var write = options.Run?.Measure(EngineStage.Write);
            removed = await store.RemoveUnseenAsync(run, cancellationToken);
        }
        else if (removes && sweepLevel == CapabilityLevel.NotSupported)
        {
            using var write = options.Run?.Measure(EngineStage.Write);
            var missing = stored.Keys.Where(key => !kept.Contains(key)).ToArray();
            removed = missing.Length == 0 ? 0 : await store.DeleteDocumentsAsync(collectionId, sourceId, missing, cancellationToken);
        }
        // Sweep NoOp: the store keeps missing documents by declaration.

        return Result(removed);
    }

    /// <summary>About how many characters a fact takes in memory.</summary>
    private static long SizeOf(DocumentFact fact) =>
        100L + fact.Kind.Length + fact.Key.Length + (fact.Target?.Length ?? 0) + (fact.Name?.Length ?? 0) + (fact.Parent?.Length ?? 0)
        + (fact.Attributes?.Sum(attribute => 50L + attribute.Key.Length + attribute.Value.Length) ?? 0);

    /// <summary>
    /// True when an interrupted run already committed the document (<see cref="SyncOptions.ResumeAfterKey"/>). A change token that moved
    /// since then still makes it read.
    /// </summary>
    private static bool WasCommittedBefore(SourceItem item, DocumentState? state, string? fingerprint, SyncOptions options) =>
        options.ResumeAfterKey is { } resumeAfter
        && state is not null
        && string.CompareOrdinal(item.Key, resumeAfter) <= 0
        && (item.ChangeToken is null || string.Equals(item.ChangeToken, state.ChangeToken, StringComparison.Ordinal))
        && string.Equals(state.AnalyzerFingerprint, fingerprint, StringComparison.Ordinal);
}
