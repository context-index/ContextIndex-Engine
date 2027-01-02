// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using ContextIndex.Engine.Events;
using ContextIndex.Engine.Files;
using ContextIndex.Engine.Rebuilding;
using ContextIndex.Engine.Resources;
using ContextIndex.Engine.Runs;
using ContextIndex.Engine.Sources;
using ContextIndex.Engine.Storage;

namespace ContextIndex.Engine.Indexing;

/// <summary>
/// Brings a collection up to date with its sources in one run: lists each source, skips unchanged documents, cuts the
/// others into passages, writes them and removes what is gone.
/// <list type="bullet">
/// <item>The run is in the journal and always ends Completed, Failed or Cancelled; it never throws what its work throws.</item>
/// <item>A document that cannot be read is reported and keeps its indexed version; the run goes on.</item>
/// <item>A source that fails as a whole is reported; the other sources are still processed and the run ends Failed.</item>
/// <item>The store remembers the sources of a collection: the documents of a source that is no longer listed are removed
/// (<see cref="IndexRunOptions.KeepUnlistedSources"/>).</item>
/// <item>Documents are committed in batches. A run after an interrupted one goes on where that one stopped: committed documents are
/// recognised by their change token, or by a checkpoint when the source has no tokens.</item>
/// <item>A source of an <see cref="IPagedSourceConnector"/> is listed and committed page by page. A run after an interrupted one asks for the
/// next page only and removes nothing (<see cref="SourceRunReport.ResumedAtCursor"/>), unless
/// <see cref="IndexRunOptions.RemoveMissingAfterResume"/> is set.</item>
/// <item>With producers of facts (<see cref="IndexPipelineOptions.FactExtractors"/>) a document is also read when their facts are missing or
/// have another version. A producer that fails is reported in <see cref="SyncResult.FactProblems"/>; the run goes on and does not fail.</item>
/// <item>One run per collection at a time (<see cref="IWriteLease"/>); a second one ends Cancelled.</item>
/// </list>
/// The store stays the caller's. Embeddings are not part of the run: new passages are pending in the store
/// (<see cref="EngineBuilder.UseEmbeddings"/>).
/// </summary>
public sealed class IndexPipeline
{
    private readonly IndexStoreBase _store;
    private readonly EngineStoreOpenResult _opened;
    private readonly IndexPipelineOptions _options;
    private readonly IndexRunner _runner;
    private readonly AnalyzerSet _analyzers;
    private readonly FactProducers _facts;

    private static readonly EngineStage[] DocumentStages = [EngineStage.Parse, EngineStage.Chunk, EngineStage.Write];

    /// <summary>Creates a pipeline over an open store.</summary>
    /// <param name="store">The open store.</param>
    /// <param name="opened">What <see cref="EngineStoreOpener"/> found when it opened the store.</param>
    /// <param name="journal">Records the runs.</param>
    /// <param name="options">Null: the defaults.</param>
    /// <exception cref="ArgumentException">
    /// Two producers of facts have the same id, or the id or version of one breaks the rules (<see cref="Facts.FactSet"/>).
    /// </exception>
    public IndexPipeline(IndexStoreBase store, EngineStoreOpenResult opened, IRunJournal journal, IndexPipelineOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(opened);
        options ??= new IndexPipelineOptions();
        ArgumentOutOfRangeException.ThrowIfLessThan(options.BatchSize, 1, nameof(options));
        ArgumentOutOfRangeException.ThrowIfLessThan(options.MaxBufferedBytes, 1, nameof(options));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(options.MaxBufferedBytes, Array.MaxLength / 2, nameof(options));
        ArgumentNullException.ThrowIfNull(options.WriteLease, nameof(options));
        ArgumentNullException.ThrowIfNull(options.Analyzers, nameof(options));
        ArgumentNullException.ThrowIfNull(options.Budget, nameof(options));
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(options.MaxAnalysisTime, TimeSpan.Zero, nameof(options));
        _store = store;
        _opened = opened;
        _options = options;
        _runner = new IndexRunner(journal, options.Runner);
        _analyzers = new AnalyzerSet(options.Analyzers);
        _facts = new FactProducers(options, _analyzers);
    }

    /// <summary>Throws what the constructor would throw because of the producers of facts, before a store is opened.</summary>
    internal static void CheckFactProducers(IndexPipelineOptions options) => _ = new FactProducers(options, new AnalyzerSet(options.Analyzers));

    /// <summary>The version of every producer whose facts the runs of this pipeline make.</summary>
    internal IReadOnlyDictionary<string, string> FactVersions => _facts.Current;

    /// <summary>Runs on the thread pool, never on the caller's thread.</summary>
    /// <param name="collectionId">The collection.</param>
    /// <param name="sources">
    /// All sources of the collection, in this order. The documents of a source an earlier run synchronised and this list leaves out are
    /// removed, unless <see cref="IndexRunOptions.KeepUnlistedSources"/> is set.
    /// </param>
    /// <param name="run">Null: the defaults.</param>
    /// <param name="progress">Called on a thread-pool thread after every commit.</param>
    /// <param name="cancellationToken">Ends the run after the current store call; committed documents stay.</param>
    public async ValueTask<IndexRunResult> RunAsync(
        string collectionId,
        IReadOnlyList<CollectionSource> sources,
        IndexRunOptions? run = null,
        IProgress<IndexProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        run ??= new IndexRunOptions();
        return await RunAsync(
            collectionId, sources, (reports, context, token) => SyncAsync(collectionId, sources, run, progress, reports, context, token),
            run.Monitor, run.Embedding, cancellationToken);
    }

    /// <summary>One journaled run over the sources of a collection, with other work than <see cref="SyncAsync"/>.</summary>
    internal async ValueTask<IndexRunResult> RunAsync(
        string collectionId,
        IReadOnlyList<CollectionSource> sources,
        Func<RunReports, IndexRunContext, CancellationToken, ValueTask> work,
        IndexRunMonitor? monitor,
        EmbeddingAfterRun? embedding,
        CancellationToken cancellationToken)
    {
        CollectionId.ThrowIfInvalid(collectionId);
        Validate(sources);
        var reports = new RunReports();
        var outcome = await Task.Run(
            async () => await _runner.RunCoreAsync(
                collectionId, sources.Count == 1 ? sources[0].Id : null, monitor, (context, token) => work(reports, context, token), embedding, cancellationToken),
            CancellationToken.None);
        return new IndexRunResult(outcome.Run, reports.Sources, outcome.Exception, outcome.JournalException)
        {
            FailedSources = reports.Failures,
            RemovedSources = reports.Removed,
        };
    }

    /// <summary>What a run did with its sources so far.</summary>
    internal sealed class RunReports
    {
        public List<SourceRunReport> Sources { get; } = [];

        public List<SourceFailure> Failures { get; } = [];

        public List<RemovedSource> Removed { get; } = [];

        /// <summary>Documents that the sources listed so far offer.</summary>
        public long Offered { get; set; }
    }

    internal static void Validate(IReadOnlyList<CollectionSource> sources)
    {
        ArgumentNullException.ThrowIfNull(sources);
        if (sources.Count == 0 || sources.Contains(null!) || sources.DistinctBy(source => source.Id).Count() != sources.Count)
        {
            throw new ArgumentException("A collection needs at least one source, and every source its own id.", nameof(sources));
        }
    }

    /// <summary>See <see cref="IndexRunner.RecoverStaleRunsAsync"/>. Call it once after opening the store.</summary>
    public ValueTask<IReadOnlyList<IndexRun>> RecoverStaleRunsAsync(CancellationToken cancellationToken = default) =>
        _runner.RecoverStaleRunsAsync(cancellationToken);

    private async ValueTask SyncAsync(
        string collectionId,
        IReadOnlyList<CollectionSource> sources,
        IndexRunOptions run,
        IProgress<IndexProgress>? progress,
        RunReports reports,
        IndexRunContext context,
        CancellationToken cancellationToken)
    {
        await using var lease = await AcquireAsync(collectionId, cancellationToken);
        var recorded = await CollectionVersions.ReadAsync(_store, collectionId, cancellationToken);
        var versions = recorded ?? await CollectionVersions.ReadOrDefaultAsync(_store, collectionId, cancellationToken);
        if (!IsCurrent(versions))
        {
            // Passages of two formats in one index would not be comparable.
            throw new StoreUnavailableException(new EngineMessage(EngineMessageCodes.StoreRebuildRequired));
        }
        if (recorded is null)
        {
            // The collection states its own format: the format of the store changes when its first collections are rebuilt.
            await versions.WriteAsync(_store, collectionId, cancellationToken);
        }
        // What a rebuild could not delete any more.
        versions = await CollectionVersions.RemoveObsoleteAsync(_store, collectionId, versions, cancellationToken);
        await SyncSourcesAsync(collectionId, versions.Live.StoredId, sources, run, progress, reports, context, cancellationToken);
    }

    internal static bool IsCurrent(CollectionVersions versions) =>
        string.Equals(versions.Live.Format, EngineFormat.Current, StringComparison.Ordinal);

    /// <summary>The right to write to the collection. Fails when the store is read-only or another run has the right.</summary>
    internal async ValueTask<IAsyncDisposable> AcquireAsync(string collectionId, CancellationToken cancellationToken)
    {
        if (_store.OpenMode == StoreOpenMode.ReadOnly)
        {
            throw new StoreReadOnlyException();
        }
        var acquired = await _options.WriteLease.TryAcquireAsync(_opened.Info.InstanceId ?? "", collectionId, cancellationToken);
        if (acquired.Lease is null)
        {
            _options.Runner.Events?.Publish(new IndexingElsewhere(collectionId, acquired.Holder) { InstanceId = _opened.Info.InstanceId });
            throw new WriteLeaseBusyException(new EngineMessage(EngineMessageCodes.IndexingElsewhere));
        }
        return acquired.Lease;
    }

    /// <summary>Brings one version of a collection up to date. The caller has the write lease.</summary>
    /// <param name="applicationId">The id the application knows the collection by.</param>
    /// <param name="collectionId">The id the documents are stored under (<see cref="CollectionVersion.StoredId"/>).</param>
    /// <param name="sources">All sources of the collection.</param>
    /// <param name="run">Options of the run.</param>
    /// <param name="progress">Receives the progress.</param>
    /// <param name="reports">Receives what happened to the sources.</param>
    /// <param name="context">The journaled run.</param>
    /// <param name="cancellationToken">Ends the work after the current store call.</param>
    internal async ValueTask SyncSourcesAsync(
        string applicationId,
        string collectionId,
        IReadOnlyList<CollectionSource> sources,
        IndexRunOptions run,
        IProgress<IndexProgress>? progress,
        RunReports reports,
        IndexRunContext context,
        CancellationToken cancellationToken)
    {
        FileSource.ThrowIfOverlapping(sources.OfType<FileSource>());
        var stages = _facts.IsEmpty ? DocumentStages : [.. DocumentStages, EngineStage.Facts];
        foreach (var stage in stages)
        {
            context.Progress?.Expect(stage);
        }

        var listed = sources.Select(source => source.Id).ToHashSet();
        var remembered = await CollectionSources.ReadAsync(_store, collectionId, cancellationToken);
        if (!listed.IsSubsetOf(remembered))
        {
            // Before the first document is written: an interrupted run must not leave documents of a source nobody remembers.
            await CollectionSources.WriteAsync(_store, collectionId, listed.Union(remembered), cancellationToken);
        }
        for (var i = 0; i < sources.Count; i++)
        {
            var source = sources[i];
            cancellationToken.ThrowIfCancellationRequested();
            context.Progress?.SetSource(source.Id, i + 1, sources.Count);
            await _options.Budget.WaitAsync(WorkKind.Indexing, context.Progress, cancellationToken);
            try
            {
                reports.Sources.Add(await SyncSourceAsync(applicationId, collectionId, source, i == sources.Count - 1, run, progress, reports, context, cancellationToken));
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested && !IsStoreFailure(exception))
            {
                reports.Failures.Add(new SourceFailure(source.Id, exception));
            }
            // Here and not after the listing, so that it also holds when the last source cannot be listed.
            context.Progress?.SetTotal(EngineStage.Parse, reports.Offered, isFinal: i == sources.Count - 1);
        }
        // Last: documents that moved from a removed source to another one are already searchable there.
        if (!run.KeepUnlistedSources)
        {
            await RemoveUnlistedAsync(collectionId, listed, remembered, reports.Removed, context, cancellationToken);
        }
        if (reports.Failures.Count > 0)
        {
            ExceptionDispatchInfo.Throw(reports.Failures[0].Exception);
        }
        // The run may go on, with the embedding for example.
        foreach (var stage in stages)
        {
            context.Progress?.EndStage(stage, RunProgressState.Completed);
        }
    }

    /// <summary>The store serves all sources: when it fails, going on with the next source makes no sense.</summary>
    private static bool IsStoreFailure(Exception exception) =>
        exception is StoreFailureException or StoreUnavailableException or StoreReadOnlyException or StoreNotOpenException;

    private async ValueTask RemoveUnlistedAsync(
        string collectionId,
        HashSet<Guid> listed,
        IReadOnlyList<Guid> remembered,
        List<RemovedSource> removed,
        IndexRunContext context,
        CancellationToken cancellationToken)
    {
        foreach (var sourceId in remembered.Where(id => !listed.Contains(id)))
        {
            using var write = context.Measure(EngineStage.Write);
            var documents = await _store.DeleteSourceAsync(collectionId, sourceId, cancellationToken);
            context.Counts = context.Counts with { Removed = context.Counts.Removed + documents };
            removed.Add(new RemovedSource(sourceId, documents));
            await RunCheckpoint.ClearAsync(_store, collectionId, sourceId, cancellationToken);
            await CollectionSources.WriteAsync(
                _store, collectionId, listed.Union(remembered).Except(removed.Select(source => source.SourceId)), cancellationToken);
        }
    }

    private async ValueTask<SourceRunReport> SyncSourceAsync(
        string applicationId,
        string collectionId,
        CollectionSource source,
        bool isLast,
        IndexRunOptions run,
        IProgress<IndexProgress>? progress,
        RunReports reports,
        IndexRunContext context,
        CancellationToken cancellationToken)
    {
        var maxBatchCharacters = MaxBatchCharacters();
        var connector = source.CreateConnector();
        if (connector is IPagedSourceConnector paged)
        {
            return await SyncPagedSourceAsync(applicationId, collectionId, source, paged, isLast, maxBatchCharacters, run, progress, reports, context, cancellationToken);
        }
        var scan = await connector.ScanAsync(cancellationToken);
        // The contract asks for this order, and the checkpoint depends on it: a connector that breaks it must not lose documents.
        var entries = scan.Entries.OrderBy(entry => entry.Key, StringComparer.Ordinal).ToArray();
        var byKey = new Dictionary<string, SourceEntry>(entries.Length, StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            byKey.TryAdd(entry.Key, entry);
        }
        reports.Offered += entries.Length;
        context.Progress?.SetTotal(EngineStage.Parse, reports.Offered, isLast);
        var reader = new TextDocumentReader(connector, source, _analyzers, _facts, applicationId, _options, context);
        var fingerprint = CheckpointFingerprint(reader);
        var renewal = _facts.IsEmpty ? null : await FactRenewal.BeginAsync(
            _store, collectionId, source.Id, _facts, key => reader.FactProducersOf(byKey[key]), _options.Runner.Events, cancellationToken);

        var checkpoint = await RunCheckpoint.ReadAsync(_store, collectionId, source.Id, cancellationToken);
        var hasCheckpoint = checkpoint is not null;
        // Where every document has a token, the tokens already tell what an interrupted run has done.
        var writesCheckpoint = run.IgnoreChangeTokens || entries.Any(entry => entry.ChangeToken is null);
        var resumes = checkpoint is not null && checkpoint == new RunCheckpoint(collectionId, fingerprint, run.IgnoreChangeTokens, checkpoint.Key);
        var before = context.Counts;

        var result = await SourceSynchronizer.SyncAsync(
            _store, collectionId, source.Id, ItemsOf(entries),
            (item, token) => reader.ReadAsync(byKey[item.Key], token),
            new SyncOptions
            {
                FingerprintOf = key => reader.FingerprintOf(byKey[key]),
                Facts = renewal,
                IgnoreChangeTokens = run.IgnoreChangeTokens,
                RemoveMissing = scan.Problems.Count == 0,
                KeepsMissing = scan.UnreadParts.Count == 0 ? null : key => IsInUnreadPart(scan.UnreadParts, key),
                BatchSize = _options.BatchSize,
                Events = _options.Runner.Events,
                Run = context,
                KeepKeys = StillExisting(scan.Skipped),
                ResumeAfterKey = resumes ? checkpoint!.Key : null,
                Pause = token => _options.Budget.WaitAsync(WorkKind.Indexing, context.Progress, token),
                MaxBatchCharacters = maxBatchCharacters,
                Committed = async (commit, token) =>
                {
                    context.Counts = Add(before, commit.Result);
                    if (writesCheckpoint && commit.LastKey is { } key
                        && !(resumes && string.CompareOrdinal(key, checkpoint!.Key) <= 0))
                    {
                        await new RunCheckpoint(collectionId, fingerprint, run.IgnoreChangeTokens, key).WriteAsync(_store, collectionId, source.Id, token);
                        hasCheckpoint = true;
                    }
                    progress?.Report(new IndexProgress(context.RunId, source.Id, commit.Processed, entries.Length, context.Counts));
                },
            },
            cancellationToken);
        context.Counts = Add(before, result);
        if (hasCheckpoint)
        {
            await RunCheckpoint.ClearAsync(_store, collectionId, source.Id, cancellationToken);
        }
        return new SourceRunReport(source.Id, result)
        {
            Problems = scan.Problems,
            UnreadParts = scan.UnreadParts,
            Notices = scan.Notices,
            Skipped = scan.Skipped,
            IsCloudBacked = scan.IsCloudBacked,
        };
    }

    /// <summary>
    /// One source, page by page: every page is committed, then the cursor of the next one is stored. Only the current page and the keys
    /// are in memory.
    /// </summary>
    private async ValueTask<SourceRunReport> SyncPagedSourceAsync(
        string applicationId,
        string collectionId,
        CollectionSource source,
        IPagedSourceConnector connector,
        bool isLast,
        long maxBatchCharacters,
        IndexRunOptions run,
        IProgress<IndexProgress>? progress,
        RunReports reports,
        IndexRunContext context,
        CancellationToken cancellationToken)
    {
        await using var listing = new PagedListing(connector);
        var offeredBefore = reports.Offered;
        listing.PageTaken = () =>
        {
            reports.Offered = offeredBefore + listing.Listed;
            context.Progress?.SetTotal(EngineStage.Parse, offeredBefore + listing.Total, isLast && listing.Page.NextCursor is null);
        };
        var reader = new TextDocumentReader(listing, source, _analyzers, _facts, applicationId, _options, context);
        // A cursor means nothing to another connector.
        var work = new RunCheckpoint(collectionId, CheckpointFingerprint(reader) + "|pages:" + connector.Id, run.IgnoreChangeTokens, "");
        var checkpoint = await RunCheckpoint.ReadAsync(_store, collectionId, source.Id, cancellationToken);
        var hasCheckpoint = checkpoint is not null;
        var resumes = checkpoint?.Cursor is not null && !run.ListsFromFirstPage
            && checkpoint == work with
            {
                Cursor = checkpoint.Cursor, Documents = checkpoint.Documents, SweepRunId = checkpoint.SweepRunId, HadProblems = checkpoint.HadProblems,
            }
            // The pages before the cursor are not read again. Somebody may have deleted their documents since.
            && (await _store.GetDocumentStatesAsync(collectionId, source.Id, cancellationToken)).Count >= checkpoint.Documents;
        try
        {
            resumes = await listing.StartAsync(resumes ? checkpoint!.Cursor : null, cancellationToken) && resumes;
            var renewal = _facts.IsEmpty ? null : await FactRenewal.BeginAsync(
                _store, collectionId, source.Id, _facts, key => reader.FactProducersOf(listing.EntryOf(key)), _options.Runner.Events, cancellationToken);
            var before = context.Counts;
            var documentsBefore = resumes ? checkpoint!.Documents : 0;
            // What the interrupted run already marked seen in the store's own sweep still counts: the pages before the cursor need not be
            // listed again just to find out whether they are still offered. Unless one of them, in this resume or an earlier one, had a
            // problem or an unread part: nobody has looked at it again since, so the sweep cannot tell whether it still offers what it did
            // then, the same as when the sweep run is no longer the latest.
            var continuesSweep = resumes && run.RemoveMissingAfterResume && checkpoint!.SweepRunId is { } sweepRunId
                && _store.Capabilities.Sweep == CapabilityLevel.Native && !checkpoint.HadProblems
                ? sweepRunId
                : (long?)null;

            var result = await SourceSynchronizer.SyncPagesAsync(
                _store, collectionId, source.Id, listing.ItemsAsync(),
                (item, token) => reader.ReadAsync(listing.EntryOf(item.Key), token),
                new SyncOptions
                {
                    FingerprintOf = key => reader.FingerprintOf(listing.EntryOf(key)),
                    Facts = renewal,
                    IgnoreChangeTokens = run.IgnoreChangeTokens,
                    RemoveMissing = !resumes || continuesSweep is not null,
                    ContinueSweepRunId = continuesSweep,
                    MayRemove = () => listing.Problems.Count == 0,
                    KeepsMissing = listing.Keeps,
                    BatchSize = _options.BatchSize,
                    Events = _options.Runner.Events,
                    Run = context,
                    Pause = token => _options.Budget.WaitAsync(WorkKind.Indexing, context.Progress, token),
                    MaxBatchCharacters = maxBatchCharacters,
                    Committed = (commit, _) =>
                    {
                        context.Counts = Add(before, commit.Result);
                        progress?.Report(new IndexProgress(context.RunId, source.Id, commit.Processed, listing.Total, context.Counts));
                        return ValueTask.CompletedTask;
                    },
                    PageCommitted = async (commit, token) =>
                    {
                        context.Counts = Add(before, commit.Result);
                        var next = listing.Page.NextCursor;
                        if (next is not null && !run.ListsFromFirstPage)
                        {
                            var done = commit.Result;
                            await (work with
                            {
                                Cursor = next,
                                Documents = documentsBefore + done.Skipped + done.Unchanged + done.RevisionsUpdated + done.Reindexed,
                                SweepRunId = _store.Capabilities.Sweep == CapabilityLevel.Native ? done.SweepRunId : null,
                                // Stays true once set, also once the sweep itself is given up on: a later resume must still not trust a
                                // sweep it might go on to continue from a checkpoint written after this one.
                                HadProblems = (resumes && checkpoint!.HadProblems) || listing.Problems.Count > 0 || listing.UnreadParts.Count > 0,
                            }).WriteAsync(_store, collectionId, source.Id, token);
                            hasCheckpoint = true;
                        }
                        if (run.PageCommitted is { } committed)
                        {
                            await committed(
                                new SourcePageCommit(context.RunId, applicationId, source.Id, listing.Number, next is null, context.Counts)
                                {
                                    Reporter = context.Progress,
                                },
                                token);
                        }
                    },
                },
                cancellationToken);
            context.Counts = Add(before, result);
            if (hasCheckpoint)
            {
                await RunCheckpoint.ClearAsync(_store, collectionId, source.Id, cancellationToken);
            }
            // The store is free to begin a new run instead of truly continuing (IndexStoreBase.ContinueRunAsync) when it no longer can;
            // its sweep has then not seen the pages before the cursor, so SourceSynchronizer did not remove what it did not see.
            var swept = continuesSweep is not null && result.SweepRunId == continuesSweep;
            if (resumes && run.RemoveMissingAfterResume && !swept)
            {
                // No sweep run of the interrupted run to continue: only a full listing can still tell what is gone.
                (swept, var removed) = await RemoveMissingAsync(collectionId, source.Id, connector, cancellationToken);
                result = result with { Removed = result.Removed + removed };
                context.Counts = Add(before, result);
            }
            return new SourceRunReport(source.Id, result)
            {
                RemovedMissingAfterResume = swept,
                ResumedAtCursor = resumes,
                Problems = listing.Problems,
                UnreadParts = listing.UnreadParts,
                Notices = listing.Notices,
                Skipped = listing.Skipped,
            };
        }
        catch (SourceCursorException) when (hasCheckpoint)
        {
            // Refused in the middle of the listing: the next run must not ask for it again.
            await RunCheckpoint.ClearAsync(_store, collectionId, source.Id, cancellationToken);
            throw;
        }
    }

    /// <summary>
    /// Lists all pages for their keys and deletes the stored documents none of them has. Not done when a page has a problem or the store keeps
    /// missing documents by declaration.
    /// </summary>
    private async ValueTask<(bool Done, int Removed)> RemoveMissingAsync(
        string collectionId, Guid sourceId, IPagedSourceConnector connector, CancellationToken cancellationToken)
    {
        if (_store.Capabilities.Sweep == CapabilityLevel.NoOp)
        {
            return (false, 0);
        }
        var present = new HashSet<string>(StringComparer.Ordinal);
        var unread = new List<UnreadSourcePart>();
        await foreach (var page in connector.ReadPagesAsync(null, cancellationToken).WithCancellation(cancellationToken))
        {
            if (page.Problems.Count > 0)
            {
                return (false, 0);
            }
            present.UnionWith(page.Entries.Select(entry => entry.Key));
            present.UnionWith(StillExisting(page.Skipped));
            unread.AddRange(page.UnreadParts);
        }
        var missing = (await _store.GetDocumentStatesAsync(collectionId, sourceId, cancellationToken))
            .Select(state => state.Key)
            .Where(key => !present.Contains(key) && !IsInUnreadPart(unread, key))
            .ToArray();
        return (true, missing.Length == 0 ? 0 : await _store.DeleteDocumentsAsync(collectionId, sourceId, missing, cancellationToken));
    }

    /// <summary>Of all analyzers together: a checkpoint counts only when nothing about the reading changed.</summary>
    private string CheckpointFingerprint(TextDocumentReader reader) =>
        reader.TextFingerprint + "|" + _analyzers.Fingerprint + (_facts.IsEmpty ? "" : "|facts:" + _facts.Fingerprint);

    private long MaxBatchCharacters() => _options.Budget.GetLimits(WorkKind.Indexing).MaxMemoryBytes is { } bytes
        ? Math.Clamp(bytes / sizeof(char), 1, SourceSynchronizer.MaxBatchCharacters)
        : SourceSynchronizer.MaxBatchCharacters;

    /// <summary>Skipped documents that still exist. A link the policy no longer follows does not count: its documents are to go.</summary>
    internal static IEnumerable<string> StillExisting(IEnumerable<SkippedSourceEntry> skipped) =>
        skipped.Where(entry => entry.Reason != SourceSkipReason.Link).Select(entry => entry.Key);

    internal static bool IsInUnreadPart(IReadOnlyList<UnreadSourcePart> parts, string key)
    {
        foreach (var part in parts)
        {
            if (key.StartsWith(part.KeyPrefix, StringComparison.Ordinal))
            {
                return true;
            }
        }
        return false;
    }

    private static async IAsyncEnumerable<SourceItem> ItemsOf(
        SourceEntry[] entries, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await Task.CompletedTask;
        foreach (var entry in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return new SourceItem(entry.Key, entry.ChangeToken);
        }
    }

    private static RunCounts Add(RunCounts counts, SyncResult result) => new()
    {
        Skipped = counts.Skipped + result.Skipped,
        Unchanged = counts.Unchanged + result.Unchanged + result.RevisionsUpdated,
        Reindexed = counts.Reindexed + result.Reindexed,
        Added = counts.Added + result.Added,
        Changed = counts.Changed + result.Changed,
        Removed = counts.Removed + result.Removed,
        Rejected = counts.Rejected + result.Rejected.Count,
        PassagesWritten = counts.PassagesWritten + result.PassagesWritten,
    };
}
