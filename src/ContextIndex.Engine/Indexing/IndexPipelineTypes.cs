// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Analysis;
using ContextIndex.Engine.Embeddings;
using ContextIndex.Engine.Facts;
using ContextIndex.Engine.Resources;
using ContextIndex.Engine.Runs;
using ContextIndex.Engine.Sources;

namespace ContextIndex.Engine.Indexing;

/// <summary>Options of <see cref="IndexPipeline"/>.</summary>
public sealed record IndexPipelineOptions
{
    /// <summary>Documents per store write.</summary>
    public int BatchSize { get; init; } = 64;

    /// <summary>
    /// A document of at most this many bytes is read into memory. A larger one is streamed: it is read once for its content hash and
    /// once more while it is written.
    /// </summary>
    public int MaxBufferedBytes { get; init; } = 1024 * 1024;

    /// <summary>
    /// Read the documents of their formats; every other document is read as text. Of several analyzers for one kind the last one counts.
    /// </summary>
    public IReadOnlyList<IDocumentAnalyzer> Analyzers { get; init; } = [];

    /// <summary>
    /// How long an analyzer may work on one document. After it the document is refused (<see cref="EngineMessageCodes.DocumentTimeout"/>),
    /// as soon as the analyzer notices. Every one of <see cref="FactExtractors"/> has the same time; after it the document is indexed without
    /// its facts (<see cref="EngineMessageCodes.FactsTimeout"/>).
    /// </summary>
    public TimeSpan MaxAnalysisTime { get; init; } = TimeSpan.FromMinutes(2);

    /// <summary>
    /// Find facts in the documents (<see cref="IFactExtractor"/>), which the run stores with them. Analyzers can give facts too
    /// (<see cref="IDocumentAnalyzer.FactsVersion"/>).
    /// <list type="bullet">
    /// <item>A new extractor, or a new version of one, makes the next run read the documents of its kinds once. Unchanged documents keep their
    /// passages and vectors.</item>
    /// <item>A document above <see cref="MaxBufferedBytes"/> that no analyzer reads is never complete in memory: it gets no facts, and the set
    /// says so (<see cref="EngineMessageCodes.FactsTextTooLarge"/>).</item>
    /// <item>A store without <see cref="Storage.StoreFeature.Facts"/>, or one that may not create their tables, is indexed without facts; the
    /// run publishes <see cref="Events.StoreFeatureUnavailable"/> once.</item>
    /// </list>
    /// </summary>
    public IReadOnlyList<IFactExtractor> FactExtractors { get; init; } = [];

    /// <summary>
    /// Most facts of one producer for one document, 1 to <see cref="FactRules.MaxFactsPerSet"/>. Above it none of them is stored
    /// (<see cref="EngineMessageCodes.FactsTooMany"/>).
    /// </summary>
    public int MaxFactsPerDocument { get; init; } = 50_000;

    /// <summary>Keeps a second run away from a collection. Default: inside this process; <see cref="FileWriteLease"/>: in all processes.</summary>
    public IWriteLease WriteLease { get; init; } = InProcessWriteLease.Instance;

    /// <summary>Events, clock and journal timeout of the runs.</summary>
    public IndexRunnerOptions Runner { get; init; } = new();

    /// <summary>
    /// Limits and pauses the runs (<see cref="WorkKind.Indexing"/>). A run waits before every source and every document while indexing is
    /// paused; the documents read before are committed first. <see cref="ResourceLimits.MaxMemoryBytes"/> lowers the size at which a
    /// batch is written: its passages hold at most that many bytes (2 per character) instead of 8,000,000. A run reads one document at a
    /// time and uses no GPU, so the other limits change nothing. The limits are read at the start of every source. Default: nothing is
    /// limited or paused.
    /// </summary>
    public IResourceBudget Budget { get; init; } = UnlimitedResourceBudget.Instance;
}

/// <summary>Options of one run.</summary>
public sealed record IndexRunOptions
{
    /// <summary>Repair run: read and hash every document, also when its change token is unchanged.</summary>
    public bool IgnoreChangeTokens { get; init; }

    /// <summary>
    /// Keep the documents of sources that earlier runs synchronised and this run does not list: for a run over a part of the sources.
    /// Default: they are removed.
    /// </summary>
    public bool KeepUnlistedSources { get; init; }

    /// <summary>
    /// With <see cref="IPagedSourceConnector"/> and <see cref="EngineBuilder.UseEmbeddings"/>: <see cref="IndexEngine.SyncAsync"/> embeds the new
    /// passages after every page, so that they are found by meaning before the run ends. After a failure it waits for the end of the run,
    /// and while embedding is paused the run waits too. It is slower with small pages, because every page starts an embedding of its own.
    /// Default: false, everything is embedded after the run. <see cref="IndexPipeline"/> alone does not embed.
    /// </summary>
    public bool EmbedAfterEachPage { get; init; }

    /// <summary>
    /// Called after every page of an <see cref="IPagedSourceConnector"/>, when its documents and the cursor of the next page are in the store. The
    /// run goes on when the call is done. An exception fails the source, and the next run goes on after this page.
    /// </summary>
    public Func<SourcePageCommit, CancellationToken, ValueTask>? PageCommitted { get; init; }

    /// <summary>
    /// Shows the run while it works: stages, counts, workers and devices. With <see cref="EngineBuilder.UseEmbeddings"/> it also shows the embedding
    /// after the run. It shows one run at a time: a run whose monitor is in use throws <see cref="InvalidOperationException"/> and does not
    /// start. Null: nobody watches.
    /// </summary>
    public IndexRunMonitor? Monitor { get; init; }

    /// <summary>
    /// For a paged source (<see cref="IPagedSourceConnector"/>): when the run went on at the cursor of an interrupted one, it still removes
    /// the documents that are gone.
    /// <list type="bullet">
    /// <item>With a native sweep (<see cref="Storage.StoreCapabilities.Sweep"/>) and a checkpoint from this feature, it continues the sweep
    /// the interrupted run started: nothing is listed again, and what neither run's pages offer is removed; a document gone from a page the
    /// interrupted run already committed is not seen as gone until the next run, which starts from the first page.</item>
    /// <item>Otherwise, it lists the source once more from its first page at the end instead. Only the keys are listed; no document is
    /// read, so changes on the earlier pages still wait for the next run either way. Nothing is removed when that listing has a
    /// <see cref="SourceProblem"/>.</item>
    /// </list>
    /// Default: false, a resumed run removes nothing.
    /// </summary>
    public bool RemoveMissingAfterResume { get; init; }

    /// <summary>Set when the engine embeds after the run; the monitor then shows both as one.</summary>
    internal EmbeddingAfterRun? Embedding { get; init; }

    /// <summary>Lists paged sources from their first page and stores no cursor: a rebuild must see every document.</summary>
    internal bool ListsFromFirstPage { get; init; }
}

/// <summary>A page of a source that a run has committed (<see cref="IndexRunOptions.PageCommitted"/>).</summary>
/// <param name="RunId">The run (<see cref="IndexRun.Id"/>).</param>
/// <param name="CollectionId">The collection.</param>
/// <param name="SourceId">The source.</param>
/// <param name="Page">The number of the page in this run, from 1.</param>
/// <param name="IsLast">Whether no page follows. Documents that are gone are removed after it.</param>
/// <param name="Counts">What the run did so far, over all its sources.</param>
public sealed record SourcePageCommit(Guid RunId, string CollectionId, Guid SourceId, int Page, bool IsLast, RunCounts Counts)
{
    /// <summary>
    /// The run's own reporter (<see cref="IndexRunOptions.Monitor"/>), so a host's embedding stage can report into the same
    /// <see cref="IndexRun.Stages"/>, for example <see cref="Events.EngineStage.Embed"/>, instead of its own overlay. Null: nobody watches the run.
    /// </summary>
    public IndexRunReporter? Reporter { get; init; }
}

/// <summary>How far a run is. Reported after every commit; <see cref="IndexRunOptions.Monitor"/> also shows what happens in between.</summary>
/// <param name="RunId">The run (<see cref="IndexRun.Id"/>).</param>
/// <param name="SourceId">The source it works on.</param>
/// <param name="Processed">Documents of this source that are done.</param>
/// <param name="Total">
/// Documents the source offers. A source that is listed page by page: what <see cref="SourcePage.RemainingCount"/> said, otherwise the
/// documents listed so far; in a run that goes on at a cursor, without the pages before it.
/// </param>
/// <param name="Counts">What the run did so far, over all its sources.</param>
public sealed record IndexProgress(Guid RunId, Guid SourceId, int Processed, int Total, RunCounts Counts);

/// <summary>What a run did with one source. It contains document keys: not for logs that leave the computer.</summary>
/// <param name="SourceId">The source.</param>
/// <param name="Documents">What the synchronisation did with its documents.</param>
public sealed record SourceRunReport(Guid SourceId, SyncResult Documents)
{
    /// <summary>
    /// False when the run did not see the whole source. With <see cref="Problems"/> or <see cref="ResumedAtCursor"/> nothing was removed,
    /// because a missing document may still exist (but see <see cref="RemovedMissingAfterResume"/>); with <see cref="UnreadParts"/> the documents of these parts were kept.
    /// </summary>
    public bool IsComplete => Problems.Count == 0 && UnreadParts.Count == 0 && !ResumedAtCursor;

    /// <summary>
    /// True when the run went on at the cursor an interrupted one had stored (<see cref="IPagedSourceConnector"/>). It did not see the pages
    /// before it: what was changed or deleted there since is found by the next run, which starts with the first page.
    /// </summary>
    public bool ResumedAtCursor { get; init; }

    /// <summary>
    /// True when a resumed run removed what is gone (<see cref="IndexRunOptions.RemoveMissingAfterResume"/>): either by continuing the
    /// interrupted run's sweep, or, without one to continue, by listing the source again.
    /// </summary>
    public bool RemovedMissingAfterResume { get; init; }

    /// <summary>See <see cref="SourceScan.UnreadParts"/>.</summary>
    public IReadOnlyList<UnreadSourcePart> UnreadParts { get; init; } = [];

    /// <summary>See <see cref="SourceScan.Problems"/>.</summary>
    public IReadOnlyList<SourceProblem> Problems { get; init; } = [];

    /// <summary>See <see cref="SourceScan.Notices"/>.</summary>
    public IReadOnlyList<SourceProblem> Notices { get; init; } = [];

    /// <summary>See <see cref="SourceScan.Skipped"/>.</summary>
    public IReadOnlyList<SkippedSourceEntry> Skipped { get; init; } = [];

    /// <summary>See <see cref="SourceScan.IsCloudBacked"/>.</summary>
    public bool IsCloudBacked { get; init; }
}

/// <summary>
/// A source that failed as a whole, for example because its connector could not list it. Documents committed before stay. The exception
/// is for the host's log.
/// </summary>
/// <param name="SourceId">The source that failed.</param>
/// <param name="Exception">What stopped it; for the host's log only.</param>
public sealed record SourceFailure(Guid SourceId, Exception Exception);

/// <summary>A source that is no longer part of the collection and whose documents the run removed.</summary>
/// <param name="SourceId">The source that is no longer part of the collection.</param>
/// <param name="Documents">How many documents of it were removed.</param>
public sealed record RemovedSource(Guid SourceId, int Documents);

/// <summary>
/// How a run ended: <see cref="IndexRun.State"/> is Completed, Failed or Cancelled. <see cref="Sources"/> has a report for every source
/// that was finished. <see cref="Exception"/> and <see cref="JournalException"/> as in <see cref="IndexRunOutcome"/>.
/// </summary>
/// <param name="Run">The run as the journal has it at its end.</param>
/// <param name="Sources">A report for every source that was finished.</param>
/// <param name="Exception">What stopped the run, or null.</param>
/// <param name="JournalException">Set when the end of the run could not be written to the journal; otherwise null.</param>
public sealed record IndexRunResult(
    IndexRun Run, IReadOnlyList<SourceRunReport> Sources, Exception? Exception, Exception? JournalException)
{
    /// <summary>The sources that failed; <see cref="Exception"/> is then the first failure, unless the run ended for another reason.</summary>
    public IReadOnlyList<SourceFailure> FailedSources { get; init; } = [];

    /// <summary>The sources taken out of the collection since an earlier run.</summary>
    public IReadOnlyList<RemovedSource> RemovedSources { get; init; } = [];

    /// <summary>
    /// What the embedding after the run did (<see cref="EngineBuilder.UseEmbeddings"/>). Null without it, when the run did not complete,
    /// or when the embedding stopped early (<see cref="Warnings"/>). With <see cref="IndexRunOptions.EmbedAfterEachPage"/> it has the
    /// pages that were embedded, also when the run did not complete or the embedding stopped later.
    /// </summary>
    public CollectionEmbeddingResult? Embeddings { get; init; }

    /// <summary>
    /// Problems that do not change how the run ended, for example <see cref="EngineMessageCodes.EmbeddingIncomplete"/>. They contain no
    /// document text and no exception text.
    /// </summary>
    public IReadOnlyList<EngineMessage> Warnings { get; init; } = [];
}
