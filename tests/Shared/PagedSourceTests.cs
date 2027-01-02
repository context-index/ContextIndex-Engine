// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Globalization;
using ContextIndex.Engine.Embeddings;
using ContextIndex.Engine.Events;
using ContextIndex.Engine.Indexing;
using ContextIndex.Engine.Runs;
using ContextIndex.Engine.Sources;
using ContextIndex.Engine.Storage;

namespace ContextIndex.Engine.Testing;

/// <summary>
/// A paged connector over documents in memory. Its cursor is "at:" and the number of the page. It records the cursors and the reads.
/// </summary>
public sealed class PagedConnector : IPagedSourceConnector
{
    public string Id { get; set; } = "paged";

    /// <summary>The pages: keys with their texts, in the order of the listing.</summary>
    public List<List<(string Key, string Text)>> Pages { get; } = [];

    /// <summary>The change token of every document; null: none.</summary>
    public string? Token { get; set; }

    /// <summary>Puts the texts on the page; otherwise they are read one by one.</summary>
    public bool TextsOnPage { get; set; }

    /// <summary>Changes a page before it is given out.</summary>
    public Func<int, SourcePage, SourcePage>? Shape { get; set; }

    /// <summary>Called with the number of a page before it is listed.</summary>
    public Action<int>? BeforePage { get; set; }

    public Action<string>? BeforeRead { get; set; }

    public List<string?> Cursors { get; } = [];

    public List<string> Reads { get; } = [];

    public void Clear()
    {
        Cursors.Clear();
        Reads.Clear();
    }

    /// <summary>One page for each argument; the keys are divided by spaces and the text of a document is "text" and its key.</summary>
    public PagedConnector With(params string[] pages)
    {
        Pages.Clear();
        foreach (var page in pages)
        {
            Pages.Add([.. page.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(key => (key, "text " + key))]);
        }
        return this;
    }

    public ValueTask<SourcePage> ReadPageAsync(string? cursor, CancellationToken cancellationToken = default)
    {
        Cursors.Add(cursor);
        var index = cursor is null ? 0 : int.Parse(cursor["at:".Length..], CultureInfo.InvariantCulture);
        BeforePage?.Invoke(index);
        cancellationToken.ThrowIfCancellationRequested();
        var documents = Pages[index];
        var page = new SourcePage(
            [.. documents.Select(document => new SourceEntry(document.Key, Token))], index + 1 < Pages.Count ? $"at:{index + 1}" : null)
        {
            Texts = TextsOnPage ? documents.ToDictionary(document => document.Key, document => document.Text) : new Dictionary<string, string>(),
        };
        return ValueTask.FromResult(Shape?.Invoke(index, page) ?? page);
    }

    public ValueTask<SourceContent> ReadAsync(SourceEntry entry, CancellationToken cancellationToken = default)
    {
        BeforeRead?.Invoke(entry.Key);
        Reads.Add(entry.Key);
        return ValueTask.FromResult(SourceContent.FromText(Pages.SelectMany(page => page).First(document => document.Key == entry.Key).Text));
    }
}

/// <summary>Sources that are listed page by page: checkpoints, parts that cannot be read, embedding after each page.</summary>
public abstract class PagedSourceTests<TFactory> : StoreTestBase<TFactory>
    where TFactory : IStoreFactory, new()
{
    private static readonly string CheckpointKey = IndexStoreBase.RunCheckpointMetaKey(CollectionA, SourceA);
    private static readonly EngineMessage Unreadable = new(EngineMessageCodes.SourceUnavailable);

    private readonly PagedConnector _connector = new();
    private readonly InMemoryRunJournal _journal = new();

    private ConnectorSource Source => ConnectorSource.Create(SourceA, _connector);

    private async Task<IndexPipeline> PipelineAsync(IndexStoreBase store, int batchSize = 64) =>
        new(store, await EngineStoreOpener.OpenAsync(store, new EngineStoreOpenOptions(), null, Ct), _journal, new IndexPipelineOptions { BatchSize = batchSize });

    private ValueTask<IndexRunResult> RunAsync(IndexPipeline pipeline, IndexRunOptions? run = null, CancellationToken? token = null) =>
        pipeline.RunAsync(CollectionA, [Source], run, cancellationToken: token ?? Ct);

    private static SourceRunReport Completed(IndexRunResult result)
    {
        Assert.Null(result.Exception);
        Assert.Equal(IndexRunState.Completed, result.Run.State);
        return result.Sources[0];
    }

    private static async Task<string> KeysAsync(IndexStoreBase store) => string.Join(
        ' ', (await store.GetDocumentStatesAsync(CollectionA, SourceA, Ct)).Select(state => state.Key).Order(StringComparer.Ordinal));

    /// <summary>Lets the connector fail at a page, once.</summary>
    private void FailAtPage(int failing) => _connector.BeforePage = page =>
    {
        if (page == failing)
        {
            _connector.BeforePage = null;
            throw new IOException("the server is away");
        }
    };

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Pages_are_indexed_in_any_order_and_missing_documents_are_removed(bool textsOnPage)
    {
        _connector.With("z b", "", "a y", "c").TextsOnPage = textsOnPage;
        var store = CreateStore();
        var pipeline = await PipelineAsync(store);
        var commits = new List<SourcePageCommit>();
        var run = new IndexRunOptions
        {
            PageCommitted = async (page, token) =>
            {
                commits.Add(page);
                // The documents and the cursor of the next page are in the store.
                Assert.Equal(page.Counts.Reindexed, (await store.GetDocumentStatesAsync(CollectionA, SourceA, token)).Count);
                Assert.Equal(!page.IsLast || page.Page > 1, await store.GetMetaAsync(CheckpointKey, token) is not null);
            },
        };
        var first = Completed(await RunAsync(pipeline, run));
        Assert.True(first.IsComplete);
        Assert.Equal((5, 0), (first.Documents.Reindexed, first.Documents.Removed));
        Assert.Equal([null, "at:1", "at:2", "at:3"], _connector.Cursors);
        string[] read = textsOnPage ? [] : ["z", "b", "a", "y", "c"];
        Assert.Equal(read, _connector.Reads);
        Assert.Equal([(1, 2), (2, 2), (3, 4), (4, 5)], commits.Select(page => (page.Page, page.Counts.Reindexed)));
        Assert.Equal([false, false, false, true], commits.Select(page => page.IsLast));
        Assert.All(commits, page => Assert.Equal((CollectionA, SourceA), (page.CollectionId, page.SourceId)));
        Assert.Null(await store.GetMetaAsync(CheckpointKey, Ct));

        _connector.With("b", "a new");
        var second = Completed(await RunAsync(pipeline));
        Assert.Equal((2, 1, 3), (second.Documents.Unchanged, second.Documents.Reindexed, second.Documents.Removed));
        Assert.Equal("a b new", await KeysAsync(store));
    }

    [Fact]
    public async Task A_host_s_embedding_stage_reports_into_the_run_s_own_reporter()
    {
        _connector.With("a b", "c d");
        var store = CreateStore();
        var pipeline = await PipelineAsync(store);
        var monitor = new IndexRunMonitor();
        var reporters = new List<IndexRunReporter?>();
        var run = new IndexRunOptions
        {
            Monitor = monitor,
            PageCommitted = (page, _) =>
            {
                reporters.Add(page.Reporter);
                // A host's own embedding stage reports into the same reporter the rest of the run uses, not an overlay of its own.
                page.Reporter!.Enter(EngineStage.Embed);
                page.Reporter!.Advance(EngineStage.Embed, 2);
                page.Reporter!.Leave(EngineStage.Embed);
                return ValueTask.CompletedTask;
            },
        };
        Completed(await RunAsync(pipeline, run));
        Assert.Equal(2, reporters.Count);
        Assert.NotNull(reporters[0]);
        Assert.Same(reporters[0], reporters[1]);
        var embed = monitor.GetSnapshot().Find(EngineStage.Embed);
        Assert.NotNull(embed);
        Assert.Equal(4, embed!.Done);
    }

    [Fact]
    public async Task Documents_with_the_stored_token_are_not_read()
    {
        _connector.With("a b", "c").Token = "1";
        var pipeline = await PipelineAsync(CreateStore());
        Completed(await RunAsync(pipeline));
        _connector.Clear();
        Assert.Equal(3, Completed(await RunAsync(pipeline)).Documents.Skipped);
        Assert.Empty(_connector.Reads);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("1")]
    public async Task An_interrupted_run_goes_on_at_its_cursor_and_removes_nothing(string? token)
    {
        _connector.With("a b", "c d", "e f").Token = token;
        await using (var interrupted = Factory.Create("main"))
        {
            var before = await PipelineAsync(interrupted);
            await WriteAsync(interrupted, Doc("gone", "deleted in the source"));
            FailAtPage(2);
            var failed = await RunAsync(before);
            Assert.Equal((IndexRunState.Failed, nameof(IOException)), (failed.Run.State, failed.Run.ReasonCode));
            Assert.Equal(4, failed.Run.Counts.Reindexed);
            Assert.Equal("a b c d gone", await KeysAsync(interrupted));
        }

        // The same files after a restart.
        _connector.Clear();
        var store = CreateStore();
        var pipeline = await PipelineAsync(store);
        var resumed = Completed(await RunAsync(pipeline));
        Assert.Equal(["at:2"], _connector.Cursors);
        Assert.Equal(["e", "f"], _connector.Reads);
        Assert.True(resumed.ResumedAtCursor);
        Assert.False(resumed.IsComplete);
        Assert.Equal((2, 0), (resumed.Documents.Reindexed, resumed.Documents.Removed));
        Assert.Equal("a b c d e f gone", await KeysAsync(store));
        Assert.Null(await store.GetMetaAsync(CheckpointKey, Ct));

        // The next run sees everything again.
        _connector.Clear();
        var complete = Completed(await RunAsync(pipeline));
        Assert.Equal([null, "at:1", "at:2"], _connector.Cursors);
        Assert.True(complete.IsComplete);
        Assert.False(complete.ResumedAtCursor);
        Assert.Equal(1, complete.Documents.Removed);
        Assert.Equal("a b c d e f", await KeysAsync(store));
    }

    [Fact]
    public async Task A_resumed_run_removes_what_is_gone_when_asked()
    {
        var store = CreateStore();
        if (store.Capabilities.Sweep == CapabilityLevel.Native)
        {
            // A native sweep has a run to continue instead (see the test below): it does not list the source again, and so does not
            // see a page before the cursor deleted since.
            return;
        }
        _connector.With("a b", "c d", "e f").Token = "1";
        var pipeline = await PipelineAsync(store);
        Completed(await RunAsync(pipeline));
        _connector.Token = "2";
        FailAtPage(2);
        Assert.Equal(IndexRunState.Failed, (await RunAsync(pipeline)).Run.State);

        // "a" is deleted on a page before the cursor.
        _connector.With("b", "c d", "e f");
        _connector.BeforePage = null;
        _connector.Clear();
        var resumed = Completed(await RunAsync(pipeline, new IndexRunOptions { RemoveMissingAfterResume = true }));
        Assert.Equal((true, true, 1), (resumed.ResumedAtCursor, resumed.RemovedMissingAfterResume, resumed.Documents.Removed));
        Assert.Equal(["at:2", null, "at:1", "at:2"], _connector.Cursors);
        Assert.Equal(["e", "f"], _connector.Reads);
        Assert.Equal("b c d e f", await KeysAsync(store));
    }

    [Fact]
    public async Task A_native_store_continues_its_own_sweep_on_resume_instead_of_listing_the_source_again()
    {
        var store = CreateStore();
        if (store.Capabilities.Sweep != CapabilityLevel.Native)
        {
            // Without a native sweep the seen marks of the interrupted run do not survive: only a full listing can tell what is gone.
            return;
        }
        _connector.With("a b", "c d", "e f").Token = "1";
        var pipeline = await PipelineAsync(store);
        Completed(await RunAsync(pipeline));
        _connector.Token = "2";
        FailAtPage(2);
        Assert.Equal(IndexRunState.Failed, (await RunAsync(pipeline)).Run.State);

        // "f" is gone from the page the interrupted run never reached; "a" is gone from one it already committed.
        _connector.With("b", "c d", "e");
        _connector.BeforePage = null;
        _connector.Clear();
        var resumed = Completed(await RunAsync(pipeline, new IndexRunOptions { RemoveMissingAfterResume = true }));
        Assert.True(resumed.ResumedAtCursor);
        // Only the page after the cursor is listed again: the store's own sweep already has what the earlier pages had.
        Assert.Equal(["at:2"], _connector.Cursors);
        Assert.Equal(["e"], _connector.Reads);
        // "f" (missing from a page this run re-lists) is removed; "a" (missing from a page it does not revisit) waits for the next full run.
        Assert.Equal(1, resumed.Documents.Removed);
        Assert.Equal("a b c d e", await KeysAsync(store));

        // The next run starts from the first page and catches what the resumed one could not.
        _connector.Clear();
        var complete = Completed(await RunAsync(pipeline));
        Assert.Equal([null, "at:1", "at:2"], _connector.Cursors);
        Assert.Equal(1, complete.Documents.Removed);
        Assert.Equal("b c d e", await KeysAsync(store));
    }

    [Fact]
    public async Task A_resumed_run_falls_back_to_a_full_listing_when_its_sweep_run_is_no_longer_the_latest()
    {
        var store = CreateStore();
        if (store.Capabilities.Sweep != CapabilityLevel.Native)
        {
            // Only a native sweep has a run to continue (or to have moved on from) at all.
            return;
        }
        _connector.With("a b", "c d", "e f").Token = "1";
        var pipeline = await PipelineAsync(store);
        Completed(await RunAsync(pipeline));
        _connector.Token = "2";
        FailAtPage(2);
        Assert.Equal(IndexRunState.Failed, (await RunAsync(pipeline)).Run.State);

        // Something else begins its own sweep run of the same source before we resume: the checkpoint's run is no longer the latest, so
        // the store cannot truly continue it and begins yet another one instead (IndexStoreBase.ContinueRunAsync).
        await store.BeginRunAsync(CollectionA, SourceA, Ct);

        // "f" is gone from the page the interrupted run never reached; "a" is gone from one it already committed, under a run the
        // store can no longer continue. A sweep that trusted this new, unrelated run would see neither "a" nor "f" as seen and delete
        // every document it did not itself revisit -- including "b", "c" and "d", which are not gone at all.
        _connector.With("b", "c d", "e");
        _connector.BeforePage = null;
        _connector.Clear();
        var resumed = Completed(await RunAsync(pipeline, new IndexRunOptions { RemoveMissingAfterResume = true }));
        Assert.True(resumed.ResumedAtCursor);
        // The resumed pass only re-lists the page after the cursor; unable to trust the new run's sweep, a full listing follows to
        // find what is truly gone, instead of deleting by what this pass alone did not see.
        Assert.Equal(["at:2", null, "at:1", "at:2"], _connector.Cursors);
        Assert.Equal(["e"], _connector.Reads);
        // Both "a" and "f" are removed, correctly, by the full listing; "b", "c", "d" and "e" are not touched.
        Assert.Equal(2, resumed.Documents.Removed);
        Assert.Equal("b c d e", await KeysAsync(store));
    }

    [Fact]
    public async Task A_resumed_run_falls_back_to_a_full_listing_when_an_earlier_resume_of_the_same_run_had_a_problem()
    {
        var store = CreateStore();
        if (store.Capabilities.Sweep != CapabilityLevel.Native)
        {
            // Only a native sweep has a run to continue across resumes at all; without one only a full listing can ever tell what is gone.
            return;
        }
        _connector.With("a b", "x/1 x/2", "e f");
        var pipeline = await PipelineAsync(store);
        Completed(await RunAsync(pipeline));

        // The second page cannot be read this time; the run goes on and commits it with an unread part, but it is itself interrupted
        // before it reaches the last page.
        _connector.Shape = (index, page) => index == 1
            ? new SourcePage([], page.NextCursor) { UnreadParts = [new UnreadSourcePart("x/", Unreadable)] }
            : page;
        FailAtPage(2);
        Assert.Equal(IndexRunState.Failed, (await RunAsync(pipeline, new IndexRunOptions { RemoveMissingAfterResume = true })).Run.State);

        // The source is healthy again on this resume, and nothing is actually missing. This resume does not revisit the page that had
        // the unread part -- it goes on after it -- so a resume that trusted its own, problem-free view of what it does see would delete
        // "x/1" and "x/2": neither this resume nor the interrupted one before it ever marked them seen.
        _connector.Shape = null;
        _connector.BeforePage = null;
        _connector.With("a b", "x/1 x/2", "e f");
        _connector.Clear();
        var resumed = Completed(await RunAsync(pipeline, new IndexRunOptions { RemoveMissingAfterResume = true }));
        Assert.True(resumed.ResumedAtCursor);
        // Unable to trust the continued sweep after an earlier page's unread part, a full listing follows instead of deleting by what
        // this resume alone did not see.
        Assert.Equal(["at:2", null, "at:1", "at:2"], _connector.Cursors);
        Assert.Equal(0, resumed.Documents.Removed);
        Assert.Equal("a b e f x/1 x/2", await KeysAsync(store));
    }

    [Fact]
    public async Task A_run_cancelled_inside_a_page_asks_for_that_page_again()
    {
        _connector.With("a b", "c d e");
        var store = CreateStore();
        var pipeline = await PipelineAsync(store, batchSize: 1);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        _connector.BeforeRead = key =>
        {
            if (key == "d")
            {
                cancellation.Cancel();
                cancellation.Token.ThrowIfCancellationRequested();
            }
        };
        Assert.Equal(IndexRunState.Cancelled, (await RunAsync(pipeline, token: cancellation.Token)).Run.State);
        Assert.Equal("a b c", await KeysAsync(store));
        _connector.BeforeRead = null;
        _connector.Clear();
        var resumed = Completed(await RunAsync(pipeline));
        Assert.Equal(["at:1"], _connector.Cursors);
        Assert.Equal((1, 2), (resumed.Documents.Unchanged, resumed.Documents.Reindexed));
        Assert.Equal("a b c d e", await KeysAsync(store));
    }

    [Fact]
    public async Task A_cursor_counts_only_for_the_same_work_and_while_its_documents_are_there()
    {
        _connector.With("a b", "c d");
        var store = CreateStore();
        var pipeline = await PipelineAsync(store);
        async Task<string?[]> CursorsAfterFailureAsync(Func<Task> change, IndexRunOptions? run = null)
        {
            FailAtPage(1);
            Assert.Equal(IndexRunState.Failed, (await RunAsync(pipeline)).Run.State);
            await change();
            _connector.Clear();
            Assert.False(Completed(await RunAsync(pipeline, run)).ResumedAtCursor);
            Assert.Equal("a b c d", await KeysAsync(store));
            return [.. _connector.Cursors];
        }
        string?[] all = [null, "at:1"];
        Assert.Equal(all, await CursorsAfterFailureAsync(() => Task.CompletedTask, new IndexRunOptions { IgnoreChangeTokens = true }));
        Assert.Equal(all, await CursorsAfterFailureAsync(async () => await store.DeleteCollectionAsync(CollectionA, Ct)));
        Assert.Equal(all, await CursorsAfterFailureAsync(() =>
        {
            _connector.Id = "another";
            return Task.CompletedTask;
        }));
    }

    [Fact]
    public async Task A_refused_cursor_starts_the_listing_again()
    {
        _connector.With("a", "b", "c");
        var store = CreateStore();
        var pipeline = await PipelineAsync(store);
        FailAtPage(2);
        await RunAsync(pipeline);
        await WriteAsync(store, Doc("gone", "deleted in the source"));
        _connector.Clear();
        _connector.BeforePage = page =>
        {
            if (page == 2 && _connector.Cursors.Count == 1)
            {
                throw new SourceCursorException();
            }
        };
        var restarted = Completed(await RunAsync(pipeline));
        Assert.Equal(["at:2", null, "at:1", "at:2"], _connector.Cursors);
        Assert.False(restarted.ResumedAtCursor);
        Assert.Equal(1, restarted.Documents.Removed);
        Assert.Equal("a b c", await KeysAsync(store));

        // Refused in the middle: the source fails, and the next run does not ask for the cursor again.
        _connector.BeforePage = page =>
        {
            if (page == 2)
            {
                throw new SourceCursorException();
            }
        };
        var failed = await RunAsync(pipeline);
        Assert.Equal(EngineMessageCodes.SourceCursorRefused, failed.Run.ReasonCode);
        Assert.Null(await store.GetMetaAsync(CheckpointKey, Ct));
    }

    [Fact]
    public async Task The_documents_of_an_unread_part_stay_and_others_are_removed()
    {
        _connector.With("sales/1 sales/2", "stock/1 stock/2 staff/1");
        var store = CreateStore();
        var pipeline = await PipelineAsync(store);
        Completed(await RunAsync(pipeline));

        // The deliberate mistake first: without the part, its documents are lost.
        _connector.With("sales/1", "stock/1");
        Assert.Equal(3, Completed(await RunAsync(pipeline)).Documents.Removed);
        Assert.Equal("sales/1 stock/1", await KeysAsync(store));

        _connector.With("sales/1 sales/2", "stock/1 stock/2 staff/1");
        Completed(await RunAsync(pipeline));
        _connector.With("sales/1", "stock/1");
        _connector.Shape = (index, page) => index == 0
            ? new SourcePage(page.Entries, page.NextCursor) { UnreadParts = [new UnreadSourcePart("sales/", Unreadable)] }
            : page;
        var report = Completed(await RunAsync(pipeline));
        Assert.Equal(2, report.Documents.Removed);
        Assert.Equal("sales/1 sales/2 stock/1", await KeysAsync(store));
        Assert.Equal("sales/", Assert.Single(report.UnreadParts).KeyPrefix);
        Assert.False(report.IsComplete);

        _connector.Shape = null;
        Assert.Equal(1, Completed(await RunAsync(pipeline)).Documents.Removed);
    }

    [Fact]
    public async Task A_problem_or_a_skipped_document_on_any_page_keeps_documents()
    {
        _connector.With("a b", "c d");
        var store = CreateStore();
        var pipeline = await PipelineAsync(store);
        Completed(await RunAsync(pipeline));
        _connector.With("a", "c");
        _connector.Shape = (index, page) => index == 0
            ? new SourcePage(page.Entries, page.NextCursor) { Problems = [new SourceProblem(null, Unreadable)] }
            : page;
        var problem = Completed(await RunAsync(pipeline));
        Assert.Equal((0, false), (problem.Documents.Removed, problem.IsComplete));

        _connector.Shape = (index, page) => index == 0
            ? new SourcePage(page.Entries, page.NextCursor) { Skipped = [new SkippedSourceEntry("b", SourceSkipReason.TooLarge)] }
            : page;
        var skipped = Completed(await RunAsync(pipeline));
        Assert.Equal((1, true), (skipped.Documents.Removed, skipped.IsComplete));
        Assert.Equal("a b c", await KeysAsync(store));
    }

    [Fact]
    public async Task A_connector_without_pages_can_name_an_unread_part_too()
    {
        var connector = new UnpagedConnector { Keys = ["sales/1", "stock/1", "stock/2"] };
        var store = CreateStore();
        var pipeline = await PipelineAsync(store);
        ConnectorSource[] sources = [ConnectorSource.Create(SourceA, connector)];
        Completed(await pipeline.RunAsync(CollectionA, sources, cancellationToken: Ct));
        connector.Keys = ["stock/1"];
        connector.UnreadParts = [new UnreadSourcePart("sales/", Unreadable)];
        var report = Completed(await pipeline.RunAsync(CollectionA, sources, cancellationToken: Ct));
        Assert.Equal((1, false), (report.Documents.Removed, report.IsComplete));
        Assert.Equal("sales/1 stock/1", await KeysAsync(store));
    }

    private sealed class UnpagedConnector : ISourceConnector
    {
        public string Id => "unpaged";

        public string[] Keys { get; set; } = [];

        public UnreadSourcePart[] UnreadParts { get; set; } = [];

        public ValueTask<SourceScan> ScanAsync(CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(new SourceScan([.. Keys.Select(key => new SourceEntry(key, "1"))]) { UnreadParts = UnreadParts });

        public ValueTask<SourceContent> ReadAsync(SourceEntry entry, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(SourceContent.FromText(entry.Key));
    }

    [Fact]
    public async Task A_key_on_two_pages_is_reported_and_indexed_once()
    {
        _connector.With("a b", "b c");
        var store = CreateStore();
        var report = Completed(await RunAsync(await PipelineAsync(store)));
        var rejection = Assert.Single(report.Documents.Rejected);
        Assert.Equal(("b", EngineMessageCodes.DuplicateKeyInBatch), (rejection.Key, rejection.Reason.Code));
        Assert.Equal("a b c", await KeysAsync(store));
    }

    [Theory]
    [InlineData("at:0")]
    [InlineData("")]
    [InlineData(null)]
    public async Task A_cursor_that_breaks_the_contract_fails_the_source_and_does_not_loop(string? next)
    {
        _connector.With("a", "b");
        _connector.Shape = (_, page) => new SourcePage(page.Entries, next ?? new string('x', SourcePage.MaxCursorLength + 1));
        var result = await RunAsync(await PipelineAsync(CreateStore()));
        Assert.Equal((IndexRunState.Failed, nameof(InvalidOperationException)), (result.Run.State, result.Run.ReasonCode));
    }

    [Fact]
    public async Task The_progress_knows_the_total_when_the_connector_says_it()
    {
        _connector.With("a b", "c d", "e");
        var pipeline = await PipelineAsync(CreateStore());
        async Task<(int, int)[]> StepsAsync()
        {
            var steps = new List<(int, int)>();
            Completed(await pipeline.RunAsync(CollectionA, [Source], progress: new Steps(step => steps.Add((step.Processed, step.Total))), cancellationToken: Ct));
            return [.. steps];
        }
        Assert.Equal([(2, 2), (4, 4), (5, 5)], await StepsAsync());
        _connector.Shape = (index, page) => new SourcePage(page.Entries, page.NextCursor) { RemainingCount = index == 0 ? 5 : null };
        Assert.Equal([(2, 5), (4, 5), (5, 5)], await StepsAsync());
    }

    private sealed class Steps(Action<IndexProgress> report) : IProgress<IndexProgress>
    {
        public void Report(IndexProgress value) => report(value);
    }

    /// <summary>The process dies at every store call in turn; the runs after it always end with exactly the documents of the source.</summary>
    [Theory]
    [InlineData(FaultKind.DiesBefore)]
    [InlineData(FaultKind.DiesAfter)]
    public async Task After_a_crash_at_any_store_call_two_runs_bring_the_index_up_to_date(FaultKind kind)
    {
        var crashes = 0;
        for (var failAt = 1; ; failAt++)
        {
            Assert.True(failAt < 200, "The run never ends.");
            var storage = $"crash-{kind}-{failAt}";
            _connector.With("a b", "c old", "d");
            await using (var prepared = Factory.Create(storage))
            {
                Completed(await RunAsync(await PipelineAsync(prepared)));
            }
            _connector.With("a b", "c new", "d e");
            bool failed;
            await using (var faulty = new FaultyStore(Factory.Create(storage)) { Kind = kind })
            {
                var pipeline = await PipelineAsync(faulty);
                faulty.Reset();
                faulty.FailAt = failAt;
                var crashed = await RunAsync(pipeline);
                failed = faulty.HasFailed;
                Assert.Equal(failed, crashed.Run.State == IndexRunState.Failed);
            }
            if (!failed)
            {
                break;
            }
            crashes++;
            await using var store = Factory.Create(storage);
            var after = await PipelineAsync(store);
            var next = Completed(await RunAsync(after));
            if (!next.IsComplete)
            {
                Assert.True(Completed(await RunAsync(after)).IsComplete);
            }
            Assert.Equal("a b c d e new", await KeysAsync(store));
            Assert.Null(await store.GetMetaAsync(CheckpointKey, Ct));
        }
        Assert.True(crashes > 5);
    }

    /// <summary>Gives every text the same vector; a text with the word "bad" fails.</summary>
    private sealed class CountingProvider : IEmbeddingProvider
    {
        public VectorSpace Space { get; } = new("counting", "1", 2, EmbeddingPooling.Mean, EmbeddingNormalization.L2);

        public int MaxInputTokens => 512;

        public int PreferredBatchSize => 16;

        public int Texts { get; private set; }

        public Exception? Failure { get; set; }

        public ValueTask<IReadOnlyList<EmbeddingResult>> EmbedAsync(
            IReadOnlyList<string> inputs, EmbeddingPurpose purpose, CancellationToken cancellationToken)
        {
            Texts += inputs.Count;
            if (Failure is not null)
            {
                throw Failure;
            }
            return ValueTask.FromResult<IReadOnlyList<EmbeddingResult>>(
            [
                .. inputs.Select(input => input.Contains("bad", StringComparison.Ordinal)
                    ? EmbeddingResult.Failure(new EngineMessage(EngineMessageCodes.EmbeddingTextFailed))
                    : EmbeddingResult.Success(new float[] { 1, 0 })),
            ]);
        }
    }

    private async Task<IndexEngine> EngineAsync(IEmbeddingProvider provider, string storage = "main")
    {
        var engine = await EngineBuilder.Create().UseStore(Factory.Create(storage)).UseRunJournal(_journal).UseEmbeddings(provider).OpenAsync(Ct);
        engine.SetCollection(new CollectionSpec(CollectionA, [Source]));
        return engine;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Passages_are_embedded_after_each_page_when_the_run_asks_for_it(bool afterEachPage)
    {
        _connector.With("a b", "c", "d");
        var provider = new CountingProvider();
        await using var engine = await EngineAsync(provider);
        var embedded = new List<int>();
        var result = await engine.SyncAsync(
            CollectionA,
            run: new IndexRunOptions
            {
                EmbedAfterEachPage = afterEachPage,
                PageCommitted = (_, _) =>
                {
                    embedded.Add(provider.Texts);
                    return ValueTask.CompletedTask;
                },
            },
            cancellationToken: Ct);
        Completed(result);
        int[] expected = afterEachPage ? [2, 3, 4] : [0, 0, 0];
        Assert.Equal(expected, embedded);
        Assert.Equal((4L, 4), (result.Embeddings!.Embedded, provider.Texts));
        Assert.Empty(result.Warnings);

        // Pages without new passages start no embedding.
        await engine.SyncAsync(CollectionA, run: new IndexRunOptions { EmbedAfterEachPage = afterEachPage }, cancellationToken: Ct);
        Assert.Equal(4, provider.Texts);
    }

    [Fact]
    public async Task The_monitor_shows_the_pages_and_their_embedding_as_one_run()
    {
        _connector.With("a b", "c", "d");
        _connector.Shape = (index, page) => new SourcePage(page.Entries, page.NextCursor) { RemainingCount = index == 0 ? 4 : null };
        await using var engine = await EngineAsync(new CountingProvider());
        var monitor = new IndexRunMonitor();
        var steps = new List<(long, long?, bool, long, bool)>();
        var run = new IndexRunOptions
        {
            Monitor = monitor,
            EmbedAfterEachPage = true,
            PageCommitted = (_, _) =>
            {
                var now = monitor.GetSnapshot();
                var (parse, embed) = (now.Find(EngineStage.Parse)!, now.Find(EngineStage.Embed)!);
                steps.Add((parse.Done, parse.Total, parse.IsTotalFinal, embed.Done, embed.IsTotalFinal));
                return ValueTask.CompletedTask;
            },
        };
        Completed(await engine.SyncAsync(CollectionA, run: run, cancellationToken: Ct));
        Assert.Equal([(2, 4, false, 2, false), (3, 4, false, 3, false), (4, 4, true, 4, false)], steps);
        var end = monitor.GetSnapshot();
        Assert.Equal(RunProgressState.Completed, end.State);
        var embedding = end.Find(EngineStage.Embed)!;
        Assert.Equal((RunProgressState.Completed, 4L, 4L, true), (embedding.State, embedding.Done, embedding.Total!.Value, embedding.IsTotalFinal));
    }

    [Fact]
    public async Task An_interrupted_run_keeps_the_vectors_of_its_pages()
    {
        _connector.With("a b", "c");
        var provider = new CountingProvider();
        await using var engine = await EngineAsync(provider);
        var run = new IndexRunOptions { EmbedAfterEachPage = true };
        FailAtPage(1);
        var failed = await engine.SyncAsync(CollectionA, run: run, cancellationToken: Ct);
        Assert.Equal((IndexRunState.Failed, 2L), (failed.Run.State, failed.Embeddings!.Embedded));
        Assert.Empty(failed.Warnings);
        var next = await engine.SyncAsync(CollectionA, run: run, cancellationToken: Ct);
        Assert.True(Completed(next).ResumedAtCursor);
        Assert.Equal((1L, 3), (next.Embeddings!.Embedded, provider.Texts));
    }

    [Fact]
    public async Task A_failing_embedder_does_not_stop_the_pages_and_is_asked_again_only_at_the_end()
    {
        _connector.With("a", "b", "c");
        var provider = new CountingProvider { Failure = new IOException("secret path") };
        await using var engine = await EngineAsync(provider);
        var run = new IndexRunOptions { EmbedAfterEachPage = true };
        var result = await engine.SyncAsync(CollectionA, run: run, cancellationToken: Ct);
        Assert.Equal(3, Completed(result).Documents.Reindexed);
        var warning = Assert.Single(result.Warnings);
        Assert.Equal((EngineMessageCodes.EmbeddingIncomplete, nameof(IOException)), (warning.Code, warning.Args["Error"]));
        // Once after the first page, once at the end.
        Assert.Equal(4, provider.Texts);

        provider.Failure = null;
        _connector.With("a", "b", "c", "bad", "e");
        var second = await engine.SyncAsync(CollectionA, run: run, cancellationToken: Ct);
        Assert.Equal((4L, 1L), (second.Embeddings!.Embedded, second.Embeddings.Failed));
        Assert.Single(second.Warnings);
    }

    [Fact]
    public async Task A_rebuild_lists_from_the_first_page_and_uses_no_cursor()
    {
        _connector.With("a", "b", "c");
        await using var engine = await EngineAsync(new CountingProvider());
        Completed(await engine.SyncAsync(CollectionA, cancellationToken: Ct));
        FailAtPage(2);
        Assert.False((await engine.RebuildAsync(CollectionA, cancellationToken: Ct)).IsSwapped);
        Assert.Null(await engine.Store!.GetMetaAsync(CheckpointKey, Ct));

        // A document the interrupted rebuild has already copied is gone: it must not be in the new version.
        _connector.With("b", "c");
        _connector.Clear();
        Assert.True((await engine.RebuildAsync(CollectionA, cancellationToken: Ct)).IsSwapped);
        Assert.Equal([null, "at:1"], _connector.Cursors);
        var storedId = await engine.GetStoredCollectionIdAsync(CollectionA, cancellationToken: Ct);
        Assert.Equal(["b", "c"], (await engine.Store.GetDocumentStatesAsync(storedId, SourceA, Ct)).Select(state => state.Key).Order(StringComparer.Ordinal));

        // An unread part would be missing in the new version.
        _connector.Shape = (_, page) => new SourcePage(page.Entries, page.NextCursor) { UnreadParts = [new UnreadSourcePart("x/", Unreadable)] };
        var refused = await engine.RebuildAsync(CollectionA, cancellationToken: Ct);
        Assert.Equal((false, EngineMessageCodes.RebuildSourceIncomplete), (refused.IsSwapped, refused.Run.Run.ReasonCode));
    }

    [Fact]
    public async Task Scanning_a_paged_connector_reads_all_pages_in_the_order_of_the_keys()
    {
        _connector.With("z b", "a");
        _connector.Shape = (index, page) => new SourcePage(page.Entries, page.NextCursor)
        {
            Skipped = [new SkippedSourceEntry("s" + index, SourceSkipReason.TooLarge)],
            Notices = [new SourceProblem("n" + index, Unreadable)],
            Problems = index == 0 ? [] : [new SourceProblem("p", Unreadable)],
            UnreadParts = index == 0 ? [new UnreadSourcePart("u/", Unreadable)] : [],
        };
        var scan = await ((ISourceConnector)_connector).ScanAsync(Ct);
        Assert.Equal(["a", "b", "z"], scan.Entries.Select(entry => entry.Key));
        Assert.Equal((2, 2, 1, 1, false), (scan.Skipped.Count, scan.Notices.Count, scan.Problems.Count, scan.UnreadParts.Count, scan.IsComplete));
        Assert.False((new SourceScan([]) { UnreadParts = scan.UnreadParts }).IsComplete);
    }
}
