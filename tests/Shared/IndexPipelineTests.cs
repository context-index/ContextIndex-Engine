// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Text;
using ContextIndex.Engine.Analysis;
using ContextIndex.Engine.Events;
using ContextIndex.Engine.Files;
using ContextIndex.Engine.Indexing;
using ContextIndex.Engine.Runs;
using ContextIndex.Engine.Searching;
using ContextIndex.Engine.Sources;
using ContextIndex.Engine.Storage;
using ContextIndex.Engine.Text;

namespace ContextIndex.Engine.Testing;

/// <summary>A connector over documents in memory that records reads and can fail or change on purpose.</summary>
public sealed class ScriptedConnector : ISourceConnector
{
    private readonly SortedDictionary<string, (string? Token, Func<SourceContent> Open)> _documents = new(StringComparer.Ordinal);
    private readonly List<string> _reads = [];

    public string Id => "scripted";

    /// <summary>The cancellation token of the last read.</summary>
    public CancellationToken ReadToken { get; private set; }

    /// <summary>Called with the key before a document is opened.</summary>
    public Action<string>? BeforeRead { get; set; }

    public IReadOnlyList<SkippedSourceEntry> Skipped { get; set; } = [];

    public IReadOnlyList<SourceProblem> Problems { get; set; } = [];

    /// <summary>Lists the documents in the wrong order.</summary>
    public bool ReverseOrder { get; set; }

    /// <summary>The keys opened since the last call, in order.</summary>
    public string[] TakeReads()
    {
        string[] reads = [.. _reads];
        _reads.Clear();
        return reads;
    }

    public void Set(string key, string text, string? token = null) => _documents[key] = (token, () => SourceContent.FromText(text));

    public void SetBytes(string key, byte[] bytes, string? token = null) =>
        _documents[key] = (token, () => SourceContent.FromStream(new MemoryStream(bytes)));

    public void Remove(string key) => _documents.Remove(key);

    /// <summary>Thrown instead of listing the documents.</summary>
    public Exception? ScanFailure { get; set; }

    public ValueTask<SourceScan> ScanAsync(CancellationToken cancellationToken = default)
    {
        if (ScanFailure is not null)
        {
            throw ScanFailure;
        }
        var entries = _documents.Select(document => new SourceEntry(document.Key, document.Value.Token)).ToList();
        if (ReverseOrder)
        {
            entries.Reverse();
        }
        return ValueTask.FromResult(new SourceScan(entries) { Skipped = Skipped, Problems = Problems });
    }

    public ValueTask<SourceContent> ReadAsync(SourceEntry entry, CancellationToken cancellationToken = default)
    {
        ReadToken = cancellationToken;
        BeforeRead?.Invoke(entry.Key);
        _reads.Add(entry.Key);
        return ValueTask.FromResult(_documents[entry.Key].Open());
    }
}

/// <summary>An analyzer whose work a test supplies. It records the documents it reads.</summary>
public sealed class ScriptedAnalyzer(string kind, Func<SourceContent, CancellationToken, AnalyzedDocument> read) : IDocumentAnalyzer
{
    public string Id => "scripted-" + kind;

    public string Version { get; set; } = "1";

    public int Reads { get; private set; }

    public AnalyzerFormat Format { get; set; } = new(kind, 1_000_000);

    public IReadOnlyList<AnalyzerFormat> Formats => [Format];

    public ValueTask<AnalyzedDocument> AnalyzeAsync(string kind, SourceContent content, CancellationToken cancellationToken = default)
    {
        Reads++;
        return ValueTask.FromResult(read(content, cancellationToken));
    }

    /// <summary>The content as UTF-8 text.</summary>
    public static string TextOf(SourceContent content) => content.Text ?? new StreamReader(content.Stream!).ReadToEnd();
}

/// <summary>The sync pipeline over a store: run with the SQLite store and with the engine's emulated features.</summary>
public abstract class IndexPipelineTests<TFactory> : StoreTestBase<TFactory>
    where TFactory : IStoreFactory, new()
{
    private static readonly string CheckpointKey = IndexStoreBase.RunCheckpointMetaKey(CollectionA, SourceA);

    private readonly InMemoryRunJournal _journal = new();
    private readonly RecordingEventSink _events = new();
    private readonly ScriptedConnector _connector = new();

    private async Task<(IndexStoreBase Store, EngineStoreOpenResult Opened)> OpenAsync(
        StoreOpenMode mode = StoreOpenMode.ReadWrite, string storage = "main")
    {
        var store = CreateStore(storage);
        return (store, await EngineStoreOpener.OpenAsync(store, new EngineStoreOpenOptions { Mode = mode }, null, Ct));
    }

    private IndexPipeline Pipeline((IndexStoreBase Store, EngineStoreOpenResult Opened) open, IndexPipelineOptions? options = null) =>
        new(open.Store, open.Opened, _journal, (options ?? new IndexPipelineOptions()) with { Runner = new IndexRunnerOptions { Events = _events } });

    private ConnectorSource Source(bool paths = false) => ConnectorSource.Create(SourceA, _connector) with { KeysArePaths = paths };

    private static SyncResult Completed(IndexRunResult result)
    {
        Assert.Null(result.Exception);
        Assert.Null(result.JournalException);
        Assert.Equal(IndexRunState.Completed, result.Run.State);
        return result.Sources[0].Documents;
    }

    private static string[] Codes(SyncResult result) => [.. result.Rejected.Select(rejection => rejection.Key + ":" + rejection.Reason.Code)];

    private static async Task<string?> TextOfAsync(IndexStoreBase store, string key) =>
        await store.FindDocumentAsync(CollectionA, SourceA, key, Ct) is { } document ? await store.GetDocumentContentAsync(document.Id, Ct) : null;

    private static async Task<List<StoredChunk>> ChunksAsync(IndexStoreBase store, string key) =>
        await ChunksOfAsync(store, (await store.FindDocumentAsync(CollectionA, SourceA, key, Ct))!.Id);

    private static async Task<string> SearchAsync(IndexStoreBase store, string text)
    {
        using var searcher = new HybridSearcher(store);
        var result = await searcher.SearchAsync(new SearchQuery(text, [CollectionA], SearchMode.Keyword), Ct);
        return string.Join(' ', result.Hits.Select(hit => hit.Citation.Passage.DocumentKey));
    }

    [Fact]
    public async Task A_folder_is_indexed_searched_and_kept_up_to_date()
    {
        var root = Directory.CreateTempSubdirectory("contextindex-engine-pipeline-").FullName;
        try
        {
            void Write(string key, string text)
            {
                var path = Path.Combine(root, key);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, text);
            }
            Write("guide/install.md", "# Setup\n\nRun the installer.\n\n## Network\n\nOpen the firewall port.\n");
            Write("notes.txt", "Remember the milk.");
            Write("arabic.md", "# درس\n\nكَتَبَ الولدُ الرسالة.\n");
            var open = await OpenAsync();
            var pipeline = Pipeline(open);
            FileSource[] sources = [FileSource.Create(SourceA, root, ScanPolicy.Documents)];

            var first = Completed(await pipeline.RunAsync(CollectionA, sources, cancellationToken: Ct));
            Assert.Equal(3, first.Reindexed);
            Assert.Equal("guide/install.md", await SearchAsync(open.Store, "firewall"));
            Assert.Equal("guide/install.md", await SearchAsync(open.Store, "guide"));
            Assert.Equal("arabic.md", await SearchAsync(open.Store, "كتب"));
            Assert.Equal("arabic.md", await SearchAsync(open.Store, "كَتَبَ"));
            var document = (await open.Store.FindDocumentAsync(CollectionA, SourceA, "guide/install.md", Ct))!;
            Assert.Equal("Setup", document.Title);
            Assert.Equal(DocumentKind.Markdown, document.Kind);

            var second = Completed(await pipeline.RunAsync(CollectionA, sources, cancellationToken: Ct));
            Assert.Equal((3, 0, 0), (second.Skipped, second.Extracted, second.Removed));

            Write("notes.txt", "Remember the bread and the butter.");
            Write("new.txt", "Fresh coffee.");
            File.Delete(Path.Combine(root, "arabic.md"));
            var third = Completed(await pipeline.RunAsync(CollectionA, sources, cancellationToken: Ct));
            Assert.Equal((1, 2, 1), (third.Skipped, third.Reindexed, third.Removed));
            Assert.Equal("", await SearchAsync(open.Store, "milk"));
            Assert.Equal("", await SearchAsync(open.Store, "كتب"));
            Assert.Equal("new.txt", await SearchAsync(open.Store, "coffee"));

            // A folder that is gone (an unplugged drive) removes nothing.
            Directory.Delete(root, recursive: true);
            var gone = await pipeline.RunAsync(CollectionA, sources, cancellationToken: Ct);
            Assert.Equal(0, Completed(gone).Removed);
            Assert.False(gone.Sources[0].IsComplete);
            Assert.Equal("new.txt", await SearchAsync(open.Store, "coffee"));
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public async Task Equal_content_keeps_the_passages_and_only_new_tokens_are_written()
    {
        var open = await OpenAsync();
        var pipeline = Pipeline(open);
        _connector.Set("a", "alpha", "1");
        _connector.Set("b", "beta");
        Completed(await pipeline.RunAsync(CollectionA, [Source()], cancellationToken: Ct));
        var chunk = Assert.Single(await ChunksAsync(open.Store, "a")).Id;

        _connector.Set("a", "alpha", "2");
        _connector.TakeReads();
        var changedToken = Completed(await pipeline.RunAsync(CollectionA, [Source()], cancellationToken: Ct));
        Assert.Equal((0, 1, 1, 0), (changedToken.Skipped, changedToken.RevisionsUpdated, changedToken.Unchanged, changedToken.Reindexed));
        Assert.Equal(["a", "b"], _connector.TakeReads());
        Assert.Equal(chunk, Assert.Single(await ChunksAsync(open.Store, "a")).Id);

        Completed(await pipeline.RunAsync(CollectionA, [Source()], cancellationToken: Ct));
        Assert.Equal(["b"], _connector.TakeReads());

        // The content behind an unchanged token changed: only a repair run notices.
        _connector.Set("a", "gamma", "2");
        Assert.Equal(1, Completed(await pipeline.RunAsync(CollectionA, [Source()], cancellationToken: Ct)).Skipped);
        Assert.Equal(1, Completed(await pipeline.RunAsync(
            CollectionA, [Source()], new IndexRunOptions { IgnoreChangeTokens = true }, cancellationToken: Ct)).Reindexed);
        Assert.Equal("gamma", await TextOfAsync(open.Store, "a"));
    }

    /// <summary>
    /// Invented lecture notes: every passage ends with a word that no other passage has, and shares its other words with some of them.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_keyword_finds_the_passages_that_hold_it_and_not_the_ones_after_them(bool streamed)
    {
        string[] shared = ["lantern", "harbour", "meadow", "copper", "violin", "glacier", "orchard", "saddle", "pebble", "compass", "مكتبة", "قافلة"];
        string[] fillers = ["the", "of", "with", "between", "during", "every"];
        const int Documents = 3, Parts = 12;
        static string Own(int document, int part) => part == 5 ? "مخطوطة" + (char)('ا' + document) : $"zq{(char)('a' + document)}{(char)('a' + part)}only";
        var random = new Random(7);
        for (var document = 0; document < Documents; document++)
        {
            var text = new StringBuilder($"# Notes {document}\n\n");
            for (var part = 0; part < Parts; part++)
            {
                var words = Enumerable.Range(0, 30).Select(i => i % 5 == 0 ? shared[random.Next(shared.Length)] : fillers[random.Next(fillers.Length)]);
                text.Append($"## Part {part}\n\n{string.Join(' ', words)} {Own(document, part)}.\n\n");
            }
            _connector.SetBytes($"notes{document}.md", Encoding.UTF8.GetBytes(text.ToString()));
        }
        var open = await OpenAsync();
        var source = Source(paths: true) with { Chunking = new ChunkerOptions { TargetCharacters = 200, MaxCharacters = 400 } };
        var options = streamed ? new IndexPipelineOptions { MaxBufferedBytes = 1000 } : new IndexPipelineOptions();
        Assert.Equal(Documents, Completed(await Pipeline(open, options).RunAsync(CollectionA, [source], cancellationToken: Ct)).Reindexed);
        var passages = new List<StoredChunk>();
        for (var document = 0; document < Documents; document++)
        {
            passages.AddRange(await ChunksAsync(open.Store, $"notes{document}.md"));
        }
        Assert.Equal(Documents * Parts, passages.Count);

        using var searcher = new HybridSearcher(open.Store);
        async Task<IReadOnlyList<SearchHit>> HitsAsync(string word) => (await searcher.SearchAsync(
            new SearchQuery(word, [CollectionA], SearchMode.Keyword) { GroupByDocument = false, Limit = 100 }, Ct)).Hits;

        for (var document = 0; document < Documents; document++)
        {
            for (var part = 0; part < Parts; part++)
            {
                var hit = Assert.Single(await HitsAsync(Own(document, part)));
                Assert.Contains(Own(document, part), hit.Text, StringComparison.Ordinal);
                Assert.Equal(($"notes{document}.md", part), (hit.Citation.Passage.DocumentKey, hit.Citation.Passage.Ordinal));
            }
        }
        // A word of two neighbours finds both of them.
        Assert.All(shared, word => Assert.Contains(word, string.Join(' ', passages.Select(passage => passage.Text)), StringComparison.Ordinal));
        foreach (var word in shared)
        {
            var expected = passages.Where(passage => passage.Text.Contains(word, StringComparison.Ordinal)).Select(passage => passage.Id);
            Assert.Equal(expected.Order(), (await HitsAsync(word)).Select(hit => hit.ChunkId).Order());
        }
        // The title still finds every passage of its document.
        Assert.Equal(passages.Count, (await HitsAsync("Notes")).Count);
    }

    [Fact]
    public async Task Another_chunk_size_cuts_every_document_again()
    {
        var open = await OpenAsync();
        _connector.Set("a", string.Concat(Enumerable.Repeat("A line of forty characters in the text.\n", 50)), "1");
        Completed(await Pipeline(open).RunAsync(CollectionA, [Source()], cancellationToken: Ct));
        var before = (await ChunksAsync(open.Store, "a")).Count;
        var small = Source() with { Chunking = new ChunkerOptions { TargetCharacters = 200, MaxCharacters = 400 } };
        Assert.Equal(1, Completed(await Pipeline(open).RunAsync(CollectionA, [small], cancellationToken: Ct)).Reindexed);
        Assert.True((await ChunksAsync(open.Store, "a")).Count > before);
    }

    [Fact]
    public async Task A_document_that_cannot_be_read_is_reported_and_keeps_its_indexed_version()
    {
        var open = await OpenAsync();
        string[] keys = ["a", "b", "c", "d"];
        foreach (var key in keys)
        {
            _connector.Set(key, "old " + key, "1");
        }
        Completed(await Pipeline(open).RunAsync(CollectionA, [Source()], cancellationToken: Ct));
        foreach (var key in keys)
        {
            _connector.Set(key, "new " + key, "2");
        }
        _connector.BeforeRead = key =>
        {
            switch (key)
            {
                case "a": throw new SourceReadException(new EngineMessage(EngineMessageCodes.SourceDocumentMoved));
                case "b": throw new IOException("a message with a path");
                case "c": throw new UnauthorizedAccessException();
            }
        };
        var run = await Pipeline(open).RunAsync(CollectionA, [Source()], cancellationToken: Ct);
        var result = Completed(run);
        Assert.Equal(["a:SourceDocumentMoved", "b:SourceDocumentUnreadable", "c:SourceDocumentUnreadable"], Codes(result));
        Assert.Equal((1, 0), (result.Reindexed, result.Removed));
        Assert.Equal(3, run.Run.Counts.Rejected);
        Assert.Equal("old a", await TextOfAsync(open.Store, "a"));
        Assert.Equal("old b", await TextOfAsync(open.Store, "b"));
        Assert.Equal("old c", await TextOfAsync(open.Store, "c"));
        Assert.Equal("new d", await TextOfAsync(open.Store, "d"));

        _connector.BeforeRead = null;
        Assert.Equal(3, Completed(await Pipeline(open).RunAsync(CollectionA, [Source()], cancellationToken: Ct)).Reindexed);
        Assert.Equal("new a", await TextOfAsync(open.Store, "a"));
    }

    [Fact]
    public async Task Documents_without_text_are_refused_and_their_old_text_is_removed()
    {
        var open = await OpenAsync();
        _connector.Set("a.txt", "readable once", "1");
        Completed(await Pipeline(open).RunAsync(CollectionA, [Source(paths: true)], cancellationToken: Ct));

        _connector.SetBytes("a.txt", [1, 0, 2, 0, 3], "2");
        _connector.SetBytes("b.pdf", "%PDF-1.7 looks like text"u8.ToArray(), "1");
        _connector.SetBytes("c.cs", "// <auto-generated/>\nclass C;"u8.ToArray(), "1");
        _connector.SetBytes("d.txt", "  \n \n"u8.ToArray(), "1");
        _connector.Set("e.pdf", "text a host extracted", "1");
        var result = Completed(await Pipeline(open).RunAsync(CollectionA, [Source(paths: true)], cancellationToken: Ct));
        Assert.Equal(["a.txt:DocumentNotText", "b.pdf:DocumentFormatUnsupported"], Codes(result));
        Assert.Equal((3, 1), (result.Reindexed, result.Removed));
        // A connector chooses its documents itself: the mark of a generator does not count.
        Assert.Equal("// <auto-generated/>\nclass C;", await TextOfAsync(open.Store, "c.cs"));
        Assert.Null(await TextOfAsync(open.Store, "a.txt"));
        Assert.Empty(await ChunksAsync(open.Store, "d.txt"));
        Assert.Equal("text a host extracted", await TextOfAsync(open.Store, "e.pdf"));
    }

    [Fact]
    public async Task Only_a_complete_scan_removes_documents_and_skipped_ones_stay()
    {
        var open = await OpenAsync();
        string[] keys = ["big", "cloud", "gone", "link", "stays"];
        foreach (var key in keys)
        {
            _connector.Set(key, key, "1");
        }
        Completed(await Pipeline(open).RunAsync(CollectionA, [Source()], cancellationToken: Ct));
        foreach (var key in keys[..4])
        {
            _connector.Remove(key);
        }
        _connector.Skipped =
        [
            new SkippedSourceEntry("big", SourceSkipReason.TooLarge, 10), new SkippedSourceEntry("cloud", SourceSkipReason.CloudPlaceholder),
            new SkippedSourceEntry("link", SourceSkipReason.Link), new SkippedSourceEntry("never indexed", SourceSkipReason.TooLarge, 10),
        ];
        _connector.Problems = [new SourceProblem("folder", new EngineMessage(EngineMessageCodes.SourceFolderUnreadable))];
        var incomplete = await Pipeline(open).RunAsync(CollectionA, [Source()], cancellationToken: Ct);
        Assert.Equal(0, Completed(incomplete).Removed);
        Assert.False(incomplete.Sources[0].IsComplete);

        _connector.Problems = [];
        var complete = await Pipeline(open).RunAsync(CollectionA, [Source()], cancellationToken: Ct);
        Assert.Equal(2, Completed(complete).Removed);
        Assert.Equal(4, complete.Sources[0].Skipped.Count);
        var left = await ListAllAsync(open.Store, new DocumentListQuery(CollectionA));
        Assert.Equal("big cloud stays", string.Join(' ', left.Select(document => document.Key).Order(StringComparer.Ordinal)));
    }

    public static TheoryData<string, string, bool> Encodings => new()
    {
        { "utf-8", "a.md", false }, { "utf-8", "a.md", true }, { "utf-16", "a.md", true }, { "utf-16BE", "a.txt", true },
        { "utf-32", "a.yaml", true }, { "windows-1252", "a.txt", false },
    };

    [Theory]
    [MemberData(nameof(Encodings))]
    public async Task A_streamed_document_gives_the_passages_of_a_buffered_one(string encodingName, string key, bool bom)
    {
        // One of the cases has Windows line breaks.
        var lineBreak = encodingName == "windows-1252" ? "\r\n" : "\n";
        var encoding = CodePagesEncodingProvider.Instance.GetEncoding(encodingName) ?? Encoding.GetEncoding(encodingName);
        var text = string.Concat(Enumerable.Range(1, 400).Select(i => $"# Part {i}\n\nCafé number {i} and CustomerId{i}Value.\n\nkey{i}: value{lineBreak}"));
        byte[] bytes = [.. bom ? encoding.GetPreamble() : [], .. encoding.GetBytes(text)];
        _connector.SetBytes(key, bytes);
        var buffered = await OpenAsync();
        Assert.Equal(1, Completed(await Pipeline(buffered).RunAsync(CollectionA, [Source(paths: true)], cancellationToken: Ct)).Reindexed);
        Assert.Single(_connector.TakeReads());
        var expected = await ChunksAsync(buffered.Store, key);
        var document = (await buffered.Store.FindDocumentAsync(CollectionA, SourceA, key, Ct))!;
        Assert.True(expected.Count > 10);
        Assert.Equal(text, await TextOfAsync(buffered.Store, key));
        Assert.All(expected, chunk => Assert.Equal(ContentHash.Compute(chunk.Text), chunk.TextHash));
        Assert.Equal(ContentHash.Compute(text), document.ContentHash);

        // The streamed run recognises the content in the first store and writes the same passages into an empty one.
        var small = new IndexPipelineOptions { MaxBufferedBytes = 1000 };
        Assert.Equal(1, Completed(await Pipeline(buffered, small).RunAsync(CollectionA, [Source(paths: true)], cancellationToken: Ct)).Unchanged);
        var streamed = await OpenAsync(storage: "streamed");
        Assert.Equal(1, Completed(await Pipeline(streamed, small).RunAsync(CollectionA, [Source(paths: true)], cancellationToken: Ct)).Reindexed);
        Assert.Equal(document.Title, (await streamed.Store.FindDocumentAsync(CollectionA, SourceA, key, Ct))!.Title);
        var actual = await ChunksAsync(streamed.Store, key);
        Assert.Equal(expected.Count, actual.Count);
        foreach (var (one, other) in expected.Zip(actual))
        {
            Assert.Equal((one.Ordinal, one.Text, one.SearchText, one.Lines), (other.Ordinal, other.Text, other.SearchText, other.Lines));
            Assert.Equal(one.HeadingPath, other.HeadingPath);
        }
        Assert.Equal(1, Completed(await Pipeline(streamed, small).RunAsync(CollectionA, [Source(paths: true)], cancellationToken: Ct)).Unchanged);
    }

    [Fact]
    public async Task Streamed_documents_without_text_are_refused_or_empty()
    {
        var open = await OpenAsync();
        _connector.SetBytes("binary.txt", new byte[5000]);
        _connector.SetBytes("blank.txt", Encoding.UTF8.GetBytes(new string('\n', 5000)));
        _connector.SetBytes("generated.cs", Encoding.UTF8.GetBytes("// @generated\n" + new string('x', 5000)));
        var result = Completed(await Pipeline(open, new IndexPipelineOptions { MaxBufferedBytes = 1000 })
            .RunAsync(CollectionA, [Source(paths: true)], cancellationToken: Ct));
        Assert.Equal(["binary.txt:DocumentNotText"], Codes(result));
        Assert.NotEmpty(await ChunksAsync(open.Store, "generated.cs"));
        Assert.Empty(await ChunksAsync(open.Store, "blank.txt"));
    }

    [Fact]
    public async Task A_document_that_changes_between_the_two_readings_keeps_its_old_version()
    {
        static byte[] Text(string word) => Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat(word + " ", 1000)));
        var open = await OpenAsync();
        var pipeline = Pipeline(open, new IndexPipelineOptions { MaxBufferedBytes = 1000 });
        _connector.SetBytes("a", Text("old"));
        _connector.Set("b", "small");
        Completed(await pipeline.RunAsync(CollectionA, [Source()], cancellationToken: Ct));

        _connector.SetBytes("a", Text("new"));
        var reads = 0;
        _connector.BeforeRead = key =>
        {
            // The beginning, the first pass, the second pass.
            if (key == "a" && ++reads == 3)
            {
                _connector.SetBytes("a", Text("newer"));
            }
        };
        var result = Completed(await pipeline.RunAsync(CollectionA, [Source()], cancellationToken: Ct));
        Assert.Equal(["a:SourceDocumentChanged"], Codes(result));
        Assert.Equal((0, 0), (result.Reindexed, result.Removed));
        Assert.StartsWith("old ", await TextOfAsync(open.Store, "a"), StringComparison.Ordinal);

        Assert.Equal(1, Completed(await pipeline.RunAsync(CollectionA, [Source()], cancellationToken: Ct)).Reindexed);
        Assert.StartsWith("newer ", await TextOfAsync(open.Store, "a"), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_cancelled_run_keeps_what_it_committed_and_the_next_one_goes_on_there(bool repair)
    {
        var open = await OpenAsync();
        var pipeline = Pipeline(open, new IndexPipelineOptions { BatchSize = 2 });
        // Without tokens, or in a repair run, only the checkpoint tells what was done.
        var token = repair ? "1" : null;
        var run = new IndexRunOptions { IgnoreChangeTokens = repair };
        string[] keys = ["a", "b", "c", "d", "e", "f"];
        foreach (var key in keys)
        {
            _connector.Set(key, "text " + key, token);
        }
        _connector.ReverseOrder = true;
        await WriteAsync(open.Store, Doc("z-missing", "still here"));
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        _connector.BeforeRead = key =>
        {
            if (key == "e")
            {
                cancellation.Cancel();
                cancellation.Token.ThrowIfCancellationRequested();
            }
        };
        var cancelled = await pipeline.RunAsync(CollectionA, [Source()], run, cancellationToken: cancellation.Token);
        Assert.Equal(IndexRunState.Cancelled, cancelled.Run.State);
        Assert.Null(cancelled.Run.ReasonCode);
        Assert.Equal(4, cancelled.Run.Counts.Reindexed);
        Assert.Empty(cancelled.Sources);
        Assert.Equal(IndexRunState.Cancelled, (await _journal.GetAsync(cancelled.Run.Id, Ct))!.State);
        Assert.Equal("text d", await TextOfAsync(open.Store, "d"));
        Assert.Null(await TextOfAsync(open.Store, "e"));
        Assert.Equal("still here", await TextOfAsync(open.Store, "z-missing"));
        Assert.NotNull(await open.Store.GetMetaAsync(CheckpointKey, Ct));

        _connector.BeforeRead = null;
        _connector.TakeReads();
        var resumed = Completed(await pipeline.RunAsync(CollectionA, [Source()], run, cancellationToken: Ct));
        Assert.Equal(["e", "f"], _connector.TakeReads());
        Assert.Equal((4, 4, 2, 1), (resumed.Skipped, resumed.Resumed, resumed.Reindexed, resumed.Removed));
        Assert.Null(await open.Store.GetMetaAsync(CheckpointKey, Ct));

        // A finished run leaves no checkpoint: the next one reads everything again.
        Assert.Equal(6, Completed(await pipeline.RunAsync(CollectionA, [Source()], run, cancellationToken: Ct)).Extracted);
    }

    [Fact]
    public async Task Two_collections_that_share_a_source_id_keep_their_own_checkpoint()
    {
        var open = await OpenAsync();
        var pipeline = Pipeline(open, new IndexPipelineOptions { BatchSize = 1 });
        _connector.Set("a", "text a");
        _connector.Set("b", "text b");
        using var cancelA = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        _connector.BeforeRead = key =>
        {
            if (key == "b")
            {
                cancelA.Cancel();
                cancelA.Token.ThrowIfCancellationRequested();
            }
        };
        var cancelledA = await pipeline.RunAsync(CollectionA, [Source()], cancellationToken: cancelA.Token);
        Assert.Equal(IndexRunState.Cancelled, cancelledA.Run.State);
        var checkpointA = await open.Store.GetMetaAsync(IndexStoreBase.RunCheckpointMetaKey(CollectionA, SourceA), Ct);
        Assert.NotNull(checkpointA);

        // Another collection, the same source id, its own documents and its own interrupted run.
        var otherConnector = new ScriptedConnector();
        otherConnector.Set("x", "text x");
        otherConnector.Set("y", "text y");
        using var cancelB = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        otherConnector.BeforeRead = key =>
        {
            if (key == "y")
            {
                cancelB.Cancel();
                cancelB.Token.ThrowIfCancellationRequested();
            }
        };
        var cancelledB = await pipeline.RunAsync(
            CollectionB, [ConnectorSource.Create(SourceA, otherConnector)], cancellationToken: cancelB.Token);
        Assert.Equal(IndexRunState.Cancelled, cancelledB.Run.State);
        Assert.NotNull(await open.Store.GetMetaAsync(IndexStoreBase.RunCheckpointMetaKey(CollectionB, SourceA), Ct));

        // B's run of the same source id did not touch A's checkpoint.
        Assert.Equal(checkpointA, await open.Store.GetMetaAsync(IndexStoreBase.RunCheckpointMetaKey(CollectionA, SourceA), Ct));

        // Resuming A reads only what A had left to do, not what B did.
        _connector.BeforeRead = null;
        _connector.TakeReads();
        Completed(await pipeline.RunAsync(CollectionA, [Source()], cancellationToken: Ct));
        Assert.Equal(["b"], _connector.TakeReads());
        Assert.Null(await open.Store.GetMetaAsync(IndexStoreBase.RunCheckpointMetaKey(CollectionA, SourceA), Ct));

        // A finishing did not clear B's still-interrupted checkpoint.
        Assert.NotNull(await open.Store.GetMetaAsync(IndexStoreBase.RunCheckpointMetaKey(CollectionB, SourceA), Ct));
    }

    [Fact]
    public async Task A_checkpoint_counts_only_for_the_same_kind_of_run_and_not_for_changed_documents()
    {
        var open = await OpenAsync();
        var pipeline = Pipeline(open, new IndexPipelineOptions { BatchSize = 1 });
        var repair = new IndexRunOptions { IgnoreChangeTokens = true };
        string[] keys = ["a", "b", "c"];
        foreach (var key in keys)
        {
            _connector.Set(key, "text " + key, "1");
        }
        void FailAt(string? failing) => _connector.BeforeRead = key =>
        {
            if (key == failing)
            {
                throw new InvalidOperationException();
            }
        };
        FailAt("c");
        var failed = await pipeline.RunAsync(CollectionA, [Source()], repair, cancellationToken: Ct);
        Assert.Equal((IndexRunState.Failed, nameof(InvalidOperationException)), (failed.Run.State, failed.Run.ReasonCode));

        FailAt(null);
        _connector.Set("a", "changed", "2");
        _connector.TakeReads();
        Completed(await pipeline.RunAsync(CollectionA, [Source()], repair, cancellationToken: Ct));
        Assert.Equal(["a", "c"], _connector.TakeReads());
        Assert.Equal("changed", await TextOfAsync(open.Store, "a"));

        // Another chunk size is other work.
        FailAt("c");
        await pipeline.RunAsync(CollectionA, [Source()], repair, cancellationToken: Ct);
        Assert.NotNull(await open.Store.GetMetaAsync(CheckpointKey, Ct));
        FailAt(null);
        _connector.TakeReads();
        var other = Source() with { Chunking = new ChunkerOptions { TargetCharacters = 300 } };
        Completed(await pipeline.RunAsync(CollectionA, [other], repair, cancellationToken: Ct));
        Assert.Equal(keys, _connector.TakeReads());

        // With tokens no checkpoint is needed or written.
        FailAt("c");
        _connector.Set("b", "changed", "2");
        _connector.Set("c", "changed", "2");
        await pipeline.RunAsync(CollectionA, [other], cancellationToken: Ct);
        Assert.Null(await open.Store.GetMetaAsync(CheckpointKey, Ct));
        Assert.Equal("changed", await TextOfAsync(open.Store, "b"));
    }

    [Fact]
    public async Task A_repair_run_does_not_trust_the_checkpoint_of_an_ordinary_run()
    {
        var open = await OpenAsync();
        var pipeline = Pipeline(open, new IndexPipelineOptions { BatchSize = 1 });
        _connector.Set("a", "old", "1");
        _connector.Set("b", "no token");
        _connector.Set("c", "no token");
        Completed(await pipeline.RunAsync(CollectionA, [Source()], cancellationToken: Ct));

        // The ordinary run passes over "a" by its token and stops behind "b".
        _connector.Set("a", "new behind the same token", "1");
        _connector.BeforeRead = key =>
        {
            if (key == "c")
            {
                throw new InvalidOperationException();
            }
        };
        Assert.Equal(IndexRunState.Failed, (await pipeline.RunAsync(CollectionA, [Source()], cancellationToken: Ct)).Run.State);
        Assert.NotNull(await open.Store.GetMetaAsync(CheckpointKey, Ct));

        _connector.BeforeRead = null;
        _connector.TakeReads();
        Completed(await pipeline.RunAsync(CollectionA, [Source()], new IndexRunOptions { IgnoreChangeTokens = true }, cancellationToken: Ct));
        Assert.Equal(["a", "b", "c"], _connector.TakeReads());
        Assert.Equal("new behind the same token", await TextOfAsync(open.Store, "a"));
    }

    [Fact]
    public async Task A_run_reports_its_stages_counts_and_progress()
    {
        var open = await OpenAsync();
        var pipeline = Pipeline(open, new IndexPipelineOptions { BatchSize = 2, MaxBufferedBytes = 1000 });
        _connector.SetBytes("a", "one"u8.ToArray());
        _connector.Set("b", "two");
        _connector.SetBytes("c", Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("A line of text.\n", 500))));
        var progress = new ListProgress();
        var result = await pipeline.RunAsync(CollectionA, [Source()], null, progress, Ct);
        Completed(result);
        long chunks = 2 + (await ChunksAsync(open.Store, "c")).Count;

        (EngineStage, long, MeasuredUnit)[] expected =
        [
            (EngineStage.Parse, 3, MeasuredUnit.Documents), (EngineStage.Chunk, chunks, MeasuredUnit.Chunks),
            (EngineStage.Write, 3, MeasuredUnit.Documents),
        ];
        Assert.Equal(expected, result.Run.Stages.Select(stage => (stage.Stage, stage.Count, stage.Unit)));
        var measured = _events.OfType<StageMeasured>();
        Assert.Equal(expected, measured.Select(stage => (stage.Stage, stage.Count, stage.Unit)));
        Assert.All(measured, stage => Assert.Equal(result.Run.Id, stage.RunId));
        var stored = (await _journal.GetAsync(result.Run.Id, Ct))!;
        Assert.Equal(new RunCounts { Reindexed = 3, Added = 3, PassagesWritten = chunks }, stored.Counts);
        Assert.Equal(SourceA, stored.SourceId);
        (int, int, long)[] steps = [(2, 3, 2), (3, 3, 3)];
        Assert.Equal(steps, progress.Steps.Select(step => (step.Processed, step.Total, step.Counts.Reindexed)));
    }

    [Fact]
    public async Task Several_sources_are_one_run_and_do_not_touch_each_other()
    {
        var open = await OpenAsync();
        var second = new ScriptedConnector();
        _connector.Set("same", "first");
        second.Set("same", "second");
        CollectionSource[] sources = [Source(), ConnectorSource.Create(SourceB, second)];
        var result = await Pipeline(open).RunAsync(CollectionA, sources, cancellationToken: Ct);
        Completed(result);
        Assert.Equal([SourceA, SourceB], result.Sources.Select(source => source.SourceId));
        Assert.Equal(2, result.Run.Counts.Reindexed);
        Assert.Null(result.Run.SourceId);
        Assert.Single(await _journal.ListAsync(new RunListQuery(), Ct));

        _connector.Remove("same");
        var part = new IndexRunOptions { KeepUnlistedSources = true };
        Assert.Equal(1, Completed(await Pipeline(open).RunAsync(CollectionA, [Source()], part, cancellationToken: Ct)).Removed);
        Assert.Equal(SourceB, Assert.Single(await ListAllAsync(open.Store, new DocumentListQuery(CollectionA))).SourceId);

        await Assert.ThrowsAsync<ArgumentException>(async () => await Pipeline(open).RunAsync(CollectionA, [], cancellationToken: Ct));
        await Assert.ThrowsAsync<ArgumentException>(
            async () => await Pipeline(open).RunAsync(CollectionA, [Source(), Source()], cancellationToken: Ct));
        var folder = Path.GetTempPath();
        CollectionSource[] overlapping =
            [FileSource.Create(SourceA, folder, ScanPolicy.Documents), FileSource.Create(SourceB, folder, ScanPolicy.Documents)];
        var refused = await Pipeline(open).RunAsync(CollectionA, overlapping, cancellationToken: Ct);
        Assert.Equal((IndexRunState.Failed, EngineMessageCodes.SourcesOverlap), (refused.Run.State, refused.Run.ReasonCode));
    }

    [Fact]
    public async Task Documents_of_a_source_taken_out_of_the_collection_are_removed_by_the_next_run()
    {
        var open = await OpenAsync();
        var second = new ScriptedConnector();
        var other = ConnectorSource.Create(SourceB, second);
        _connector.Set("a", "first");
        second.Set("b", "second");
        second.Set("c", "second");
        Completed(await Pipeline(open).RunAsync(CollectionA, [Source(), other], cancellationToken: Ct));
        Completed(await Pipeline(open).RunAsync(CollectionB, [other], cancellationToken: Ct));

        // The store remembers the sources, not the pipeline or the engine. A run over a part of them removes nothing.
        var part = await Pipeline(open).RunAsync(
            CollectionA, [Source()], new IndexRunOptions { KeepUnlistedSources = true }, cancellationToken: Ct);
        Completed(part);
        Assert.Empty(part.RemovedSources);
        var result = await Pipeline(open).RunAsync(CollectionA, [Source()], cancellationToken: Ct);
        Completed(result);
        Assert.Equal([new RemovedSource(SourceB, 2)], result.RemovedSources);
        Assert.Equal(2, result.Run.Counts.Removed);
        Assert.Equal("a", Assert.Single(await ListAllAsync(open.Store, new DocumentListQuery(CollectionA))).Key);
        Assert.Equal(2, (await ListAllAsync(open.Store, new DocumentListQuery(CollectionB))).Count);

        Assert.Empty((await Pipeline(open).RunAsync(CollectionA, [Source()], cancellationToken: Ct)).RemovedSources);
        var back = await Pipeline(open).RunAsync(CollectionA, [Source(), other], cancellationToken: Ct);
        Completed(back);
        Assert.Equal(2, back.Sources[1].Documents.Reindexed);
    }

    [Fact]
    public async Task A_source_whose_first_run_was_interrupted_is_remembered_too()
    {
        var open = await OpenAsync();
        var second = new ScriptedConnector();
        second.Set("b", "committed");
        second.Set("c", "never read");
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        second.BeforeRead = key =>
        {
            if (key == "c")
            {
                cancellation.Cancel();
                cancellation.Token.ThrowIfCancellationRequested();
            }
        };
        _connector.Set("a", "first");
        var cancelled = await Pipeline(open, new IndexPipelineOptions { BatchSize = 1 }).RunAsync(
            CollectionA, [ConnectorSource.Create(SourceB, second)], cancellationToken: cancellation.Token);
        Assert.Equal(IndexRunState.Cancelled, cancelled.Run.State);
        Assert.Empty(cancelled.FailedSources);
        Assert.Single(await ListAllAsync(open.Store, new DocumentListQuery(CollectionA)));

        var result = await Pipeline(open).RunAsync(CollectionA, [Source()], cancellationToken: Ct);
        Completed(result);
        Assert.Equal([new RemovedSource(SourceB, 1)], result.RemovedSources);
        Assert.Equal("a", Assert.Single(await ListAllAsync(open.Store, new DocumentListQuery(CollectionA))).Key);
        Assert.Null(await open.Store.GetMetaAsync(IndexStoreBase.RunCheckpointMetaKey(CollectionA, SourceB), Ct));
    }

    [Fact]
    public async Task A_failing_source_does_not_stop_the_others_and_the_run_ends_failed()
    {
        var open = await OpenAsync();
        var second = new ScriptedConnector();
        var third = new ScriptedConnector();
        var removed = new ScriptedConnector();
        var (idC, idD) = (Guid.NewGuid(), Guid.NewGuid());
        _connector.Set("a", "first");
        second.Set("b", "second");
        third.Set("c", "third");
        removed.Set("d", "fourth");
        CollectionSource[] sources = [Source(), ConnectorSource.Create(SourceB, second), ConnectorSource.Create(idC, third)];
        Completed(await Pipeline(open).RunAsync(CollectionA, [.. sources, ConnectorSource.Create(idD, removed)], cancellationToken: Ct));

        var failure = new InvalidOperationException("the server is away");
        _connector.ScanFailure = failure;
        // A time-out inside a connector is a failure, not a cancelled run.
        second.ScanFailure = new OperationCanceledException();
        third.Set("c", "third, changed");
        var result = await Pipeline(open).RunAsync(CollectionA, sources, cancellationToken: Ct);
        Assert.Equal((IndexRunState.Failed, nameof(InvalidOperationException)), (result.Run.State, result.Run.ReasonCode));
        Assert.Same(failure, result.Exception);
        Assert.Equal([new SourceFailure(SourceA, failure), new SourceFailure(SourceB, second.ScanFailure)], result.FailedSources);
        Assert.Equal(idC, Assert.Single(result.Sources).SourceId);
        Assert.Equal([new RemovedSource(idD, 1)], result.RemovedSources);
        Assert.Equal(new RunCounts { Reindexed = 1, Changed = 1, Removed = 1, PassagesWritten = 1 }, result.Run.Counts);
        var left = await ListAllAsync(open.Store, new DocumentListQuery(CollectionA));
        Assert.Equal("a b c", string.Join(' ', left.Select(document => document.Key).Order(StringComparer.Ordinal)));

        // The other sources are not tried when the store fails.
        _connector.ScanFailure = new StoreFailureException(new EngineMessage(EngineMessageCodes.StoreFull));
        third.TakeReads();
        var broken = await Pipeline(open).RunAsync(CollectionA, sources, cancellationToken: Ct);
        Assert.Equal((IndexRunState.Failed, EngineMessageCodes.StoreFull), (broken.Run.State, broken.Run.ReasonCode));
        Assert.Empty(broken.FailedSources);
        Assert.Empty(third.TakeReads());
    }

    [Fact]
    public async Task The_scan_policy_says_whether_generated_files_are_left_out()
    {
        var root = Directory.CreateTempSubdirectory("contextindex-engine-generated-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(root, "small.md"), "The marker @generated is explained here.");
            File.WriteAllText(Path.Combine(root, "large.md"), "About @generated files.\n" + new string('x', 5000));
            var open = await OpenAsync();
            var pipeline = Pipeline(open, new IndexPipelineOptions { MaxBufferedBytes = 1000 });
            Assert.True(ScanPolicy.Code.SkipGeneratedFiles);
            Assert.True(new ScanPolicy().SkipGeneratedFiles);
            var read = FileSource.Create(SourceA, root, ScanPolicy.Documents);
            Assert.Equal(2, Completed(await pipeline.RunAsync(CollectionA, [read], cancellationToken: Ct)).Reindexed);

            // The files did not change, the setting did.
            var skip = FileSource.Create(SourceA, root, ScanPolicy.Documents with { SkipGeneratedFiles = true });
            var result = Completed(await pipeline.RunAsync(CollectionA, [skip], cancellationToken: Ct));
            Assert.Equal(["large.md:DocumentGenerated", "small.md:DocumentGenerated"], Codes(result));
            Assert.Equal(2, result.Removed);
            Assert.Equal(2, Completed(await pipeline.RunAsync(CollectionA, [read], cancellationToken: Ct)).Reindexed);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task An_analyzer_gives_text_headings_and_pages()
    {
        var open = await OpenAsync();
        var analyzed = new AnalyzedDocument("Intro\n\nfirst page\n\nMore\n\nsecond page\nlast line")
        {
            Title = "The title",
            Headings = [new TextHeading(1, 1, "Intro"), new TextHeading(5, 2, "More")],
            Pages = [new TextPage(5, 7), new TextPage(1, 1)],
        };
        var analyzer = new ScriptedAnalyzer("docx", (_, _) => analyzed);
        var options = new IndexPipelineOptions { Analyzers = [analyzer] };
        _connector.SetBytes("a.docx", [1, 2, 3], "1");
        Completed(await Pipeline(open, options).RunAsync(CollectionA, [Source(paths: true)], cancellationToken: Ct));
        var document = (await open.Store.FindDocumentAsync(CollectionA, SourceA, "a.docx", Ct))!;
        Assert.Equal(("docx", "The title"), (document.Kind, document.Title));
        Assert.Equal(analyzed.Text, (await TextOfAsync(open.Store, "a.docx")));
        // Small as they are, two pages are two passages. The lines of an extracted text mean nothing to a reader.
        var chunks = await ChunksAsync(open.Store, "a.docx");
        Assert.Equal([1, 7], chunks.Select(chunk => chunk.Page));
        Assert.Equal(["Intro", "Intro/More"], chunks.Select(chunk => string.Join('/', chunk.HeadingPath!)));
        Assert.All(chunks, chunk => Assert.Null(chunk.Lines));

        // The same text with another structure is another content; the same structure is not.
        _connector.SetBytes("a.docx", [1, 2, 3], "2");
        Assert.Equal(1, Completed(await Pipeline(open, options).RunAsync(CollectionA, [Source(paths: true)], cancellationToken: Ct)).RevisionsUpdated);
        analyzed = analyzed with { Headings = [new TextHeading(1, 1, "Intro")] };
        _connector.SetBytes("a.docx", [1, 2, 3], "3");
        Assert.Equal(1, Completed(await Pipeline(open, options).RunAsync(CollectionA, [Source(paths: true)], cancellationToken: Ct)).Reindexed);
        Assert.Equal(["Intro"], (await ChunksAsync(open.Store, "a.docx"))[1].HeadingPath!);

        // Where the lines are those of the source, passages carry them.
        analyzer.Format = new AnalyzerFormat("docx", 10);
        analyzed = analyzed with { HasSourceLines = true, Text = "Intro\n\nfirst page\n\nMore\n\nsecond" };
        _connector.SetBytes("a.docx", [1, 2, 3], "4");
        Completed(await Pipeline(open, options).RunAsync(CollectionA, [Source(paths: true)], cancellationToken: Ct));
        Assert.Equal(new LineRange(5, 7), (await ChunksAsync(open.Store, "a.docx"))[1].Lines);
    }

    [Fact]
    public async Task An_analyzer_can_give_finished_passages_with_their_own_title_and_search_text()
    {
        var open = await OpenAsync();
        var analyzed = new AnalyzedDocument("unused: the passages carry the text")
        {
            Title = "FAQ",
            Passages =
            [
                new AnalyzedPassage("Run it with --fast.") { Title = "How do I start it quickly?" },
                new AnalyzedPassage("Logs are under /var/log.") { SearchText = "custom search text only" },
            ],
        };
        var analyzer = new ScriptedAnalyzer("docx", (_, _) => analyzed);
        var options = new IndexPipelineOptions { Analyzers = [analyzer] };
        _connector.SetBytes("faq.docx", [1, 2, 3], "1");
        Completed(await Pipeline(open, options).RunAsync(CollectionA, [Source(paths: true)], cancellationToken: Ct));
        var document = (await open.Store.FindDocumentAsync(CollectionA, SourceA, "faq.docx", Ct))!;
        Assert.Equal("FAQ", document.Title);
        var chunks = await ChunksAsync(open.Store, "faq.docx");
        Assert.Equal(["Run it with --fast.", "Logs are under /var/log."], chunks.Select(chunk => chunk.Text));
        Assert.Contains("start", chunks[0].SearchText, StringComparison.Ordinal);
        Assert.Equal("custom search text only", chunks[1].SearchText);

        // Each passage's own title is part of the content: changing it alone forces a reindex.
        analyzed = analyzed with { Passages = [analyzed.Passages![0] with { Title = "How do I start it?" }, analyzed.Passages![1]] };
        _connector.SetBytes("faq.docx", [1, 2, 3], "2");
        Assert.Equal(1, Completed(await Pipeline(open, options).RunAsync(CollectionA, [Source(paths: true)], cancellationToken: Ct)).Reindexed);
        Assert.Contains("How do I start it?", (await ChunksAsync(open.Store, "faq.docx"))[0].SearchText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_new_analyzer_or_version_reads_only_the_documents_of_its_kinds_again()
    {
        var open = await OpenAsync();
        _connector.SetBytes("a.html", "<p>page"u8.ToArray(), "1");
        _connector.SetBytes("b.txt", "text"u8.ToArray(), "1");
        Completed(await Pipeline(open).RunAsync(CollectionA, [Source(paths: true)], cancellationToken: Ct));
        _connector.TakeReads();
        var analyzer = new ScriptedAnalyzer("html", (content, _) => new AnalyzedDocument(ScriptedAnalyzer.TextOf(content)[3..]));
        var options = new IndexPipelineOptions { Analyzers = [analyzer] };
        for (var round = 0; round < 2; round++)
        {
            Assert.Equal(1, Completed(await Pipeline(open, options).RunAsync(CollectionA, [Source(paths: true)], cancellationToken: Ct)).Reindexed);
            Assert.Equal(["a.html"], _connector.TakeReads());
            Assert.Equal("page", await TextOfAsync(open.Store, "a.html"));
            Assert.Equal(2, Completed(await Pipeline(open, options).RunAsync(CollectionA, [Source(paths: true)], cancellationToken: Ct)).Skipped);
            analyzer.Version = "2";
        }

        // Of two analyzers for a kind the last one counts.
        var other = new ScriptedAnalyzer("html", (_, _) => new AnalyzedDocument("other"));
        Completed(await Pipeline(open, new IndexPipelineOptions { Analyzers = [analyzer, other] })
            .RunAsync(CollectionA, [Source(paths: true)], new IndexRunOptions { IgnoreChangeTokens = true }, cancellationToken: Ct));
        Assert.Equal("other", await TextOfAsync(open.Store, "a.html"));
    }

    [Fact]
    public async Task Whatever_an_analyzer_throws_only_its_document_fails_and_keeps_its_indexed_version()
    {
        var open = await OpenAsync();
        Exception? failure = null;
        var analyzer = new ScriptedAnalyzer("docx", (content, token) =>
        {
            var text = ScriptedAnalyzer.TextOf(content);
            if (text == "wait")
            {
                Assert.True(token.WaitHandle.WaitOne(TimeSpan.FromSeconds(30)));
                token.ThrowIfCancellationRequested();
            }
            return failure is null || text == "good" ? new AnalyzedDocument(text) : throw failure;
        });
        var options = new IndexPipelineOptions { Analyzers = [analyzer] };
        var pipeline = Pipeline(open, options);
        _connector.SetBytes("a.docx", "old"u8.ToArray());
        Completed(await pipeline.RunAsync(CollectionA, [Source(paths: true)], cancellationToken: Ct));
        _connector.SetBytes("b.docx", "good"u8.ToArray());

        async Task FailsAsync(string code, string content = "new")
        {
            _connector.SetBytes("a.docx", Encoding.UTF8.GetBytes(content));
            var result = Completed(await pipeline.RunAsync(CollectionA, [Source(paths: true)], cancellationToken: Ct));
            Assert.Equal(["a.docx:" + code], Codes(result));
            Assert.DoesNotContain("{", result.Rejected[0].Reason.EnglishText, StringComparison.Ordinal);
            Assert.Equal("old", await TextOfAsync(open.Store, "a.docx"));
            Assert.Equal("good", await TextOfAsync(open.Store, "b.docx"));
        }
        (Exception, string)[] cases =
        [
            (new InvalidDataException("secret"), EngineMessageCodes.DocumentDamaged), (new EndOfStreamException(), EngineMessageCodes.DocumentDamaged),
            (new OutOfMemoryException(), EngineMessageCodes.DocumentDamaged), (new OperationCanceledException(), EngineMessageCodes.DocumentDamaged),
            (new IOException("the drive is gone"), EngineMessageCodes.SourceDocumentUnreadable),
        ];
        foreach (var (exception, code) in cases)
        {
            failure = exception;
            await FailsAsync(code);
        }
        failure = null;
        // Only the document that waits gets the short limit: on a busy computer any other one could exceed it too.
        pipeline = Pipeline(open, options with { MaxAnalysisTime = TimeSpan.FromMilliseconds(50) });
        await FailsAsync(EngineMessageCodes.DocumentTimeout, "wait");
        analyzer.Format = new AnalyzerFormat("docx", 5);
        var reads = analyzer.Reads;
        pipeline = Pipeline(open, options);
        await FailsAsync(EngineMessageCodes.DocumentTooLarge, "123456");
        // Only "b.docx" was read.
        Assert.Equal(reads + 1, analyzer.Reads);

        // A cancelled run is not a failed document.
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        _connector.BeforeRead = _ => cancellation.Cancel();
        var cancelled = await pipeline.RunAsync(CollectionA, [Source(paths: true)], cancellationToken: cancellation.Token);
        Assert.Equal(IndexRunState.Cancelled, cancelled.Run.State);
    }

    [Fact]
    public async Task A_document_that_gets_a_password_loses_its_indexed_text()
    {
        var open = await OpenAsync();
        var analyzer = new ScriptedAnalyzer("docx", (content, _) => ScriptedAnalyzer.TextOf(content) is var text && text != "locked"
            ? new AnalyzedDocument(text)
            : throw new SourceReadException(EngineMessage.Create(EngineMessageCodes.DocumentEncrypted, ("Format", "docx"))));
        var pipeline = Pipeline(open, new IndexPipelineOptions { Analyzers = [analyzer] });
        _connector.SetBytes("a.docx", "old"u8.ToArray(), "1");
        _connector.SetBytes("b.docx", "good"u8.ToArray(), "1");
        Completed(await pipeline.RunAsync(CollectionA, [Source(paths: true)], cancellationToken: Ct));

        _connector.SetBytes("a.docx", "locked"u8.ToArray(), "2");
        var result = Completed(await pipeline.RunAsync(CollectionA, [Source(paths: true)], cancellationToken: Ct));
        Assert.Equal(["a.docx:" + EngineMessageCodes.DocumentEncrypted], Codes(result));
        Assert.DoesNotContain("{", result.Rejected[0].Reason.EnglishText, StringComparison.Ordinal);
        Assert.Equal(1, result.Removed);
        Assert.Null(await TextOfAsync(open.Store, "a.docx"));
        Assert.Equal("good", await TextOfAsync(open.Store, "b.docx"));

        // Without the password it is indexed again.
        _connector.SetBytes("a.docx", "new"u8.ToArray(), "3");
        Completed(await pipeline.RunAsync(CollectionA, [Source(paths: true)], cancellationToken: Ct));
        Assert.Equal("new", await TextOfAsync(open.Store, "a.docx"));
    }

    [Fact]
    public async Task Text_formats_are_checked_first_and_large_ones_can_be_read_as_text()
    {
        var open = await OpenAsync();
        var analyzer = new ScriptedAnalyzer("markdown", (content, _) => new AnalyzedDocument("analyzed " + ScriptedAnalyzer.TextOf(content)))
        {
            Format = new AnalyzerFormat("markdown", 20) { IsText = true, ReadLargerAsText = true },
        };
        var binary = new ScriptedAnalyzer("docx", (_, _) => new AnalyzedDocument("analyzed"));
        _connector.SetBytes("binary.md", [65, 0, 66]);
        _connector.SetBytes("large.md", "a text above the limit"u8.ToArray());
        _connector.SetBytes("small.md", "small"u8.ToArray());
        _connector.Set("text.md", "from the host");
        _connector.Set("text.docx", "from the host");
        var result = Completed(await Pipeline(open, new IndexPipelineOptions { Analyzers = [analyzer, binary] })
            .RunAsync(CollectionA, [Source(paths: true)], cancellationToken: Ct));
        Assert.Equal(["binary.md:DocumentNotText"], Codes(result));
        Assert.Equal("a text above the limit", await TextOfAsync(open.Store, "large.md"));
        Assert.Equal("analyzed small", await TextOfAsync(open.Store, "small.md"));
        Assert.Equal("analyzed from the host", await TextOfAsync(open.Store, "text.md"));
        // The host has read the document already.
        Assert.Equal("from the host", await TextOfAsync(open.Store, "text.docx"));
    }

    [Fact]
    public async Task Analyzed_documents_are_measured()
    {
        var open = await OpenAsync();
        _connector.SetBytes("a.docx", [1]);
        var analyzer = new ScriptedAnalyzer("docx", (_, _) => new AnalyzedDocument("one"));
        var result = await Pipeline(open, new IndexPipelineOptions { Analyzers = [analyzer] })
            .RunAsync(CollectionA, [Source(paths: true)], cancellationToken: Ct);
        Completed(result);
        (EngineStage, long)[] expected = [(EngineStage.Parse, 1), (EngineStage.Chunk, 1), (EngineStage.Write, 1)];
        Assert.Equal(expected, result.Run.Stages.Select(stage => (stage.Stage, stage.Count)));
    }

    [Fact]
    public async Task A_second_run_on_the_collection_is_cancelled_and_reported()
    {
        var open = await OpenAsync();
        var other = new ScriptedConnector();
        other.Set("x", "other collection");
        _connector.Set("a", "alpha");
        IndexRunResult? second = null;
        IndexRunResult? elsewhere = null;
        IndexRunResult Run(string collection, CollectionSource source) =>
            Pipeline(open).RunAsync(collection, [source], cancellationToken: Ct).AsTask().GetAwaiter().GetResult();
        _connector.BeforeRead = _ =>
        {
            second = Run(CollectionA, Source());
            elsewhere = Run(CollectionB, ConnectorSource.Create(SourceB, other));
        };
        Completed(await Pipeline(open).RunAsync(CollectionA, [Source()], cancellationToken: Ct));
        Assert.Equal((IndexRunState.Cancelled, EngineMessageCodes.IndexingElsewhere), (second!.Run.State, second.Run.ReasonCode));
        Assert.Equal(EngineMessageCodes.IndexingElsewhere, (await _journal.GetAsync(second.Run.Id, Ct))!.ReasonCode);
        Assert.Equal(
            new IndexingElsewhere(CollectionA, null) { InstanceId = open.Opened.Info.InstanceId }, Assert.Single(_events.OfType<IndexingElsewhere>()));
        Completed(elsewhere!);

        // Somebody who watches sees a refused run as skipped.
        var monitor = new IndexRunMonitor();
        var watched = false;
        _connector.BeforeRead = _ =>
        {
            Pipeline(open).RunAsync(CollectionA, [Source()], new IndexRunOptions { Monitor = monitor }, cancellationToken: Ct).AsTask().GetAwaiter().GetResult();
            watched = true;
        };
        _connector.Set("b", "beta");
        Completed(await Pipeline(open).RunAsync(CollectionA, [Source()], cancellationToken: Ct));
        Assert.True(watched);
        Assert.Equal(RunProgressState.Skipped, monitor.GetSnapshot().State);

        // The lease is released, also after a failure.
        _connector.BeforeRead = _ => throw new InvalidOperationException();
        Assert.Equal(IndexRunState.Failed, (await Pipeline(open).RunAsync(CollectionA, [Source()], cancellationToken: Ct)).Run.State);
        _connector.BeforeRead = null;
        Completed(await Pipeline(open).RunAsync(CollectionA, [Source()], cancellationToken: Ct));
    }

    [Fact]
    public async Task A_read_only_store_and_one_of_another_format_are_not_written()
    {
        _connector.Set("a", "alpha");
        var writable = await OpenAsync();
        await writable.Store.SetFormatFingerprintAsync("another format", Ct);
        await writable.Store.DisposeAsync();

        var outdated = await OpenAsync();
        Assert.True(outdated.Opened.RebuildRequired);
        var refused = await Pipeline(outdated).RunAsync(CollectionA, [Source()], cancellationToken: Ct);
        Assert.Equal((IndexRunState.Failed, EngineMessageCodes.StoreRebuildRequired), (refused.Run.State, refused.Run.ReasonCode));
        await outdated.Store.DisposeAsync();

        var readOnly = await OpenAsync(StoreOpenMode.ReadOnly);
        var failed = await Pipeline(readOnly).RunAsync(CollectionA, [Source()], cancellationToken: Ct);
        Assert.Equal((IndexRunState.Failed, EngineMessageCodes.StoreReadOnly), (failed.Run.State, failed.Run.ReasonCode));
        Assert.Empty(_connector.TakeReads());
    }

    private sealed class ListProgress : IProgress<IndexProgress>
    {
        public List<IndexProgress> Steps { get; } = [];

        public void Report(IndexProgress value) => Steps.Add(value);
    }
}
