// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Text;
using ContextIndex.Engine.Analysis;
using ContextIndex.Engine.Events;
using ContextIndex.Engine.Facts;
using ContextIndex.Engine.Indexing;
using ContextIndex.Engine.Runs;
using ContextIndex.Engine.Sources;
using ContextIndex.Engine.Storage;
using ContextIndex.Engine.Text;

namespace ContextIndex.Engine.Testing;

/// <summary>
/// Finds facts in lines: <c>thing key</c> declares a key, <c>uses key target</c> relates two. It records the documents it is asked for.
/// </summary>
public sealed class LineFactExtractor(string id = "lines") : IFactExtractor
{
    private readonly List<FactDocument> _asked = [];

    public string Id => id;

    public string Version { get; set; } = "1";

    /// <summary>The kinds it reads; null: all.</summary>
    public string? Kind { get; init; }

    /// <summary>Called first; what it returns counts instead of the lines, and null does not.</summary>
    public Func<FactDocument, CancellationToken, IReadOnlyList<DocumentFact>?>? Instead { get; set; }

    /// <summary>The documents since the last call, in order.</summary>
    public FactDocument[] TakeAsked()
    {
        FactDocument[] asked = [.. _asked];
        _asked.Clear();
        return asked;
    }

    public string[] TakeKeys() => [.. TakeAsked().Select(document => document.Key)];

    public bool Reads(string kind) => Kind is null || Kind == kind;

    public ValueTask<IReadOnlyList<DocumentFact>> ExtractAsync(FactDocument document, CancellationToken cancellationToken = default)
    {
        _asked.Add(document);
        return ValueTask.FromResult(Instead?.Invoke(document, cancellationToken) ?? Find(document.Text));
    }

    public static IReadOnlyList<DocumentFact> Find(string text)
    {
        var facts = new List<DocumentFact>();
        var lines = text.ReplaceLineEndings("\n").Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var words = lines[i].Split(' ');
            var place = new LineRange(i + 1, i + 1);
            if (words is ["thing", var thing])
            {
                facts.Add(new DocumentFact("thing", thing) { Name = thing.ToUpperInvariant(), Lines = place });
            }
            else if (words is ["uses", var key, var target])
            {
                facts.Add(new DocumentFact("uses", key) { Target = target, Lines = place });
            }
        }
        return facts;
    }
}

/// <summary>An analyzer that gives facts. The test supplies the whole result.</summary>
public sealed class FactAnalyzer(string kind, Func<string, AnalyzedDocument> read) : IDocumentAnalyzer
{
    public string Id => "analyzer-" + kind;

    public string Version => "1";

    public string? FactsVersion { get; set; } = "1";

    public AnalyzerFormat Format { get; init; } = new(kind, 1_000_000);

    public IReadOnlyList<AnalyzerFormat> Formats => [Format];

    public ValueTask<AnalyzedDocument> AnalyzeAsync(string kind, SourceContent content, CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(read(ScriptedAnalyzer.TextOf(content)));
}

/// <summary>
/// Facts in the index run, over a store that keeps facts: when they are made, renewed and left alone. The first rule is the one every run
/// depends on: an unchanged document with current facts is skipped as if there were no facts.
/// </summary>
public abstract class FactRunTests<TFactory> : StoreTestBase<TFactory>
    where TFactory : IStoreFactory, new()
{
    private static readonly string CheckpointKey = IndexStoreBase.RunCheckpointMetaKey(CollectionA, SourceA);

    private readonly RecordingEventSink _events = new();
    private readonly ScriptedConnector _connector = new();

    private async Task<(IndexStoreBase Store, EngineStoreOpenResult Opened)> OpenAsync(string storage = "main")
    {
        var store = CreateStore(storage);
        return (store, await EngineStoreOpener.OpenAsync(store, null, null, Ct));
    }

    private IndexPipeline Pipeline((IndexStoreBase Store, EngineStoreOpenResult Opened) open, IndexPipelineOptions options) =>
        new(open.Store, open.Opened, new InMemoryRunJournal(), options with { Runner = new IndexRunnerOptions { Events = _events } });

    private IndexPipeline Pipeline((IndexStoreBase Store, EngineStoreOpenResult Opened) open, params IFactExtractor[] extractors) =>
        Pipeline(open, new IndexPipelineOptions { FactExtractors = extractors });

    private ConnectorSource Source(bool paths = false) => ConnectorSource.Create(SourceA, _connector) with { KeysArePaths = paths };

    private async Task<SyncResult> RunAsync(IndexPipeline pipeline, bool paths = false, bool repair = false)
    {
        var result = await pipeline.RunAsync(
            CollectionA, [Source(paths)], new IndexRunOptions { IgnoreChangeTokens = repair }, cancellationToken: Ct);
        Assert.Null(result.Exception);
        Assert.Equal(IndexRunState.Completed, result.Run.State);
        return result.Sources[0].Documents;
    }

    /// <summary>Every fact in the order of the documents, as <c>document:kind key>target</c>.</summary>
    private static async Task<string[]> FactsAsync(IndexStoreBase store) =>
        [.. (await StoredFactsAsync(store))
            .Select(fact => $"{fact.DocumentKey}:{fact.Fact.Kind} {fact.Fact.Key}{(fact.Fact.Target is { } target ? ">" + target : "")}")
            .Order(StringComparer.Ordinal)];

    private static async Task<IReadOnlyList<StoredFact>> StoredFactsAsync(IndexStoreBase store) =>
        (await store.FindFactsAsync(new FactQuery(new SearchFilter([CollectionA])) { Limit = 1_000 }, Ct)).Items;

    private static async Task<string[]> SetsAsync(IndexStoreBase store) =>
        [.. (await store.GetFactSetStatesAsync(CollectionA, SourceA, Ct))
            .Select(state => $"{state.Key}:{state.Producer} {state.Version}{(state.ProblemCode is { } code ? " " + code : "")}")
            .Order(StringComparer.Ordinal)];

    private static string[] Problems(SyncResult result) => [.. result.FactProblems.Select(problem => $"{problem.Key}:{problem.Reason.Code}")];

    /// <summary>The ids of all passages: written again, a passage gets a new one.</summary>
    private static async Task<long[]> PassagesAsync(IndexStoreBase store)
    {
        var ids = new List<long>();
        foreach (var document in await ListAllAsync(store, new DocumentListQuery(CollectionA)))
        {
            ids.AddRange((await ChunksOfAsync(store, document.Id)).Select(chunk => chunk.Id));
        }
        return [.. ids];
    }

    private static async Task<int> WithoutVectorAsync(IndexStoreBase store) =>
        (await store.GetPendingEmbeddingsPageAsync(CollectionA, Model, null, 1_000, Ct)).Items.Count;

    private static byte[] LargeText(string end) =>
        Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("A line of text.\n", 500)) + end);

    // ---------------------------------------------------------------- the skip rules

    [Fact]
    public async Task An_unchanged_document_with_current_facts_is_skipped_without_reading()
    {
        var open = await OpenAsync();
        var extractor = new LineFactExtractor();
        _connector.Set("a", "thing x\nuses x y", "1");
        _connector.Set("b", "nothing", "1");
        _connector.Set("c", "thing z", "1");
        var first = await RunAsync(Pipeline(open, extractor));
        Assert.Equal((3, 3, 0), (first.Reindexed, first.FactSets, first.FactProblems.Count));
        string[] facts = ["a:thing x", "a:uses x>y", "c:thing z"];
        Assert.Equal(facts, await FactsAsync(open.Store));
        // "b" has an empty set: read, found nothing.
        Assert.Equal(["a:lines 1", "b:lines 1", "c:lines 1"], await SetsAsync(open.Store));
        Assert.Equal(["a", "b", "c"], extractor.TakeKeys());
        _connector.TakeReads();
        var ids = (await StoredFactsAsync(open.Store)).Select(fact => fact.Id).ToArray();
        var generation = await open.Store.GetGenerationAsync(CollectionA, Ct);

        for (var round = 0; round < 2; round++)
        {
            var again = await RunAsync(Pipeline(open, extractor));
            Assert.Equal((3, 0, 0, 0, 0), (again.Skipped, again.Extracted, again.Reindexed, again.RevisionsUpdated, again.FactSets));
            Assert.Empty(_connector.TakeReads());
            Assert.Empty(extractor.TakeKeys());
        }
        Assert.Equal(ids, (await StoredFactsAsync(open.Store)).Select(fact => fact.Id));
        Assert.Equal(generation, await open.Store.GetGenerationAsync(CollectionA, Ct));

        // Only the document that changed is read.
        _connector.Set("b", "thing b", "2");
        var changed = await RunAsync(Pipeline(open, extractor));
        Assert.Equal((2, 1, 1), (changed.Skipped, changed.Reindexed, changed.FactSets));
        Assert.Equal(["b"], _connector.TakeReads());
        Assert.Equal(["b"], extractor.TakeKeys());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_document_read_for_its_hash_keeps_its_facts_and_no_extractor_works(bool repair)
    {
        var open = await OpenAsync();
        var extractor = new LineFactExtractor();
        // Without a token, or in a repair run, only the hash tells that a document is unchanged.
        _connector.Set("a", "thing x", repair ? "1" : null);
        await RunAsync(Pipeline(open, extractor));
        extractor.TakeKeys();
        var generation = await open.Store.GetGenerationAsync(CollectionA, Ct);
        var again = await RunAsync(Pipeline(open, extractor), repair: repair);
        Assert.Equal((0, 1, 1, 0), (again.Skipped, again.Extracted, again.Unchanged, again.FactSets));
        Assert.Empty(extractor.TakeKeys());
        Assert.Equal(["a:thing x"], await FactsAsync(open.Store));
        Assert.Equal(generation, await open.Store.GetGenerationAsync(CollectionA, Ct));
    }

    [Fact]
    public async Task Turning_facts_on_or_a_new_version_costs_no_passage_and_no_vector()
    {
        var open = await OpenAsync();
        _connector.Set("a.md", "# Title\n\nthing x", "1");
        _connector.Set("b.txt", "thing y", "1");
        await RunAsync(Pipeline(open), paths: true);
        await EmbedAllAsync(open.Store);
        var passages = await PassagesAsync(open.Store);
        _connector.TakeReads();

        async Task RenewsAsync(string[] read, int sets, params IFactExtractor[] extractors)
        {
            var renewed = await RunAsync(Pipeline(open, extractors), paths: true);
            Assert.Equal((2 - read.Length, read.Length, 0, 0), (renewed.Skipped, renewed.Unchanged, renewed.Reindexed, renewed.RevisionsUpdated));
            Assert.Equal(sets, renewed.FactSets);
            Assert.Equal(read, _connector.TakeReads());
            Assert.Equal(passages, await PassagesAsync(open.Store));
            Assert.Equal(0, await WithoutVectorAsync(open.Store));
            // Done once: the next run skips everything.
            Assert.Equal(2, (await RunAsync(Pipeline(open, extractors), paths: true)).Skipped);
            Assert.Empty(_connector.TakeReads());
        }
        var all = new LineFactExtractor();
        await RenewsAsync(["a.md", "b.txt"], 2, all);
        Assert.Equal(["a.md:thing x", "b.txt:thing y"], await FactsAsync(open.Store));
        all.Version = "2";
        await RenewsAsync(["a.md", "b.txt"], 2, all);
        Assert.Equal(["a.md:lines 2", "b.txt:lines 2"], await SetsAsync(open.Store));

        // Another producer: only documents of its kind are read, and only it works.
        all.TakeKeys();
        var markdown = new LineFactExtractor("markdown") { Kind = DocumentKind.Markdown };
        await RenewsAsync(["a.md"], 1, all, markdown);
        Assert.Empty(all.TakeKeys());
        Assert.Equal(["a.md"], markdown.TakeKeys());
        Assert.Equal(["a.md:lines 2", "a.md:markdown 1", "b.txt:lines 2"], await SetsAsync(open.Store));

        // A producer that is gone leaves its sets until the document changes.
        await RenewsAsync([], 0);
        Assert.Equal(3, (await SetsAsync(open.Store)).Length);
        _connector.Set("a.md", "# Title\n\nthing x2", "2");
        await RunAsync(Pipeline(open, markdown), paths: true);
        Assert.Equal(["a.md:markdown 1", "b.txt:lines 2"], await SetsAsync(open.Store));
    }

    [Fact]
    public async Task A_new_token_keeps_the_facts_and_new_content_takes_every_older_set_with_it()
    {
        var open = await OpenAsync();
        var extractor = new LineFactExtractor();
        _connector.Set("a", "thing x", "1");
        await RunAsync(Pipeline(open, extractor));
        var hash = (await open.Store.FindDocumentAsync(CollectionA, SourceA, "a", Ct))!.ContentHash;
        var own = new FactSetWrite(SourceA, "a", hash, new FactSet("app", "1", [new DocumentFact("decided", "x")]));
        Assert.Equal(1, (await open.Store.ReplaceFactSetsAsync(CollectionA, [own], Ct)).Written);
        var passages = await PassagesAsync(open.Store);

        // Only the token changed.
        extractor.TakeKeys();
        _connector.Set("a", "thing x", "2");
        var token = await RunAsync(Pipeline(open, extractor));
        Assert.Equal((1, 0, 0), (token.RevisionsUpdated, token.Reindexed, token.FactSets));
        Assert.Empty(extractor.TakeKeys());
        Assert.Equal(["a:decided x", "a:thing x"], await FactsAsync(open.Store));

        // The token and the version of the producer: both are stored, and the set of the application stays.
        extractor.Version = "2";
        _connector.Set("a", "thing x", "3");
        var both = await RunAsync(Pipeline(open, extractor));
        Assert.Equal((1, 0, 0, 1), (both.RevisionsUpdated, both.Unchanged, both.Reindexed, both.FactSets));
        Assert.Equal(["a:app 1", "a:lines 2"], await SetsAsync(open.Store));
        Assert.Equal(passages, await PassagesAsync(open.Store));
        Assert.Equal(1, (await RunAsync(Pipeline(open, extractor))).Skipped);

        _connector.Set("a", "thing new", "4");
        Assert.Equal(1, (await RunAsync(Pipeline(open, extractor))).Reindexed);
        Assert.Equal(["a:thing new"], await FactsAsync(open.Store));
        Assert.Equal(["a:lines 2"], await SetsAsync(open.Store));

        // Another way to cut the text is new content for the facts too: their passages moved.
        extractor.TakeKeys();
        var result = await Pipeline(open, extractor).RunAsync(
            CollectionA, [Source() with { Chunking = new ChunkerOptions { TargetCharacters = 300 } }], cancellationToken: Ct);
        Assert.Equal((1, 1), (result.Sources[0].Documents.Reindexed, result.Sources[0].Documents.FactSets));
        Assert.Equal(["a"], extractor.TakeKeys());
    }

    [Fact]
    public async Task Facts_go_with_their_document_and_stay_while_it_cannot_be_read()
    {
        var open = await OpenAsync();
        var extractor = new LineFactExtractor();
        foreach (var key in new[] { "a", "b", "c" })
        {
            _connector.Set(key, "thing " + key, "1");
        }
        await RunAsync(Pipeline(open, extractor));

        _connector.Remove("a");
        _connector.SetBytes("b", [65, 0, 66], "2");
        _connector.Set("c", "thing c2", "2");
        _connector.BeforeRead = key =>
        {
            if (key == "c")
            {
                throw new IOException("the drive is gone");
            }
        };
        var result = await RunAsync(Pipeline(open, extractor));
        Assert.Equal((2, 2), (result.Removed, result.Rejected.Count));
        Assert.Equal(["c:thing c"], await FactsAsync(open.Store));
        Assert.Equal(["c:lines 1"], await SetsAsync(open.Store));
    }

    [Fact]
    public async Task A_file_whose_name_does_not_tell_its_kind_is_read_once()
    {
        var open = await OpenAsync();
        // Only the first line says what "tool" is. The extractor reads neither, and the run must not look again every time.
        _connector.Set("tool", "#!/usr/bin/env python\nthing x", "1");
        _connector.Set("notes.txt", "thing y", "1");
        var extractor = new LineFactExtractor { Kind = DocumentKind.Markdown };
        await RunAsync(Pipeline(open, extractor), paths: true);
        Assert.Empty(extractor.TakeKeys());
        Assert.Equal(["tool:lines 1"], await SetsAsync(open.Store));
        Assert.Equal(2, (await RunAsync(Pipeline(open, extractor), paths: true)).Skipped);
    }

    // ---------------------------------------------------------------- problems

    [Fact]
    public async Task Whatever_an_extractor_throws_the_text_is_indexed_and_the_next_run_asks_again()
    {
        var open = await OpenAsync();
        var extractor = new LineFactExtractor();
        var other = new LineFactExtractor("other");
        _connector.Set("a", "thing x", "1");
        _connector.Set("b", "thing y", "1");
        Exception[] failures =
            [new InvalidDataException("secret text"), new OutOfMemoryException(), new OperationCanceledException(), new SourceReadException(new EngineMessage(EngineMessageCodes.DocumentEncrypted))];
        foreach (var failure in failures)
        {
            extractor.Instead = (document, _) => document.Key == "a" ? throw failure : null;
            var failed = await RunAsync(Pipeline(open, extractor, other));
            Assert.Equal(["a:" + EngineMessageCodes.FactsFailed], Problems(failed));
            var problem = failed.FactProblems[0].Reason;
            Assert.Equal("lines", problem.Args["Producer"]);
            Assert.DoesNotContain("secret", problem.EnglishText, StringComparison.Ordinal);
            Assert.DoesNotContain("{", problem.EnglishText, StringComparison.Ordinal);
            Assert.Empty(failed.Rejected);
            Assert.Equal(["a:other 1", "b:lines 1", "b:other 1"], await SetsAsync(open.Store));
            Assert.Equal(["a", "b"], (await ListAllAsync(open.Store, new DocumentListQuery(CollectionA))).Select(document => document.Key));
            Assert.DoesNotContain("b", _connector.TakeReads().Skip(2));
        }
        // Null is no answer either.
        extractor.Instead = (document, _) => document.Key == "a" ? [null!] : null;
        Assert.Equal(["a:" + EngineMessageCodes.FactInvalid], Problems(await RunAsync(Pipeline(open, extractor, other))));

        extractor.Instead = null;
        extractor.Version = "2";
        other.TakeKeys();
        var good = await RunAsync(Pipeline(open, extractor, other));
        Assert.Equal((2, 2), (good.Unchanged, good.FactSets));
        Assert.Empty(good.FactProblems);
        Assert.Empty(other.TakeKeys());
    }

    [Fact]
    public async Task An_extractor_that_hangs_is_stopped_and_asked_again()
    {
        var open = await OpenAsync();
        var extractor = new LineFactExtractor
        {
            Instead = (_, token) =>
            {
                Assert.True(token.WaitHandle.WaitOne(TimeSpan.FromSeconds(30)));
                token.ThrowIfCancellationRequested();
                return null;
            },
        };
        _connector.Set("a", "thing x", "1");
        var options = new IndexPipelineOptions { FactExtractors = [extractor] };
        var slow = await RunAsync(Pipeline(open, options with { MaxAnalysisTime = TimeSpan.FromMilliseconds(50) }));
        Assert.Equal(["a:" + EngineMessageCodes.FactsTimeout], Problems(slow));
        Assert.Equal("0.05", slow.FactProblems[0].Reason.Args["LimitSeconds"]);
        Assert.Equal((1, 0), (slow.Reindexed, slow.FactSets));

        extractor.Instead = null;
        var good = await RunAsync(Pipeline(open, options));
        Assert.Equal((1, 1), (good.Unchanged, good.FactSets));

        // A cancelled run is not a problem of the extractor.
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        extractor.Version = "2";
        extractor.Instead = (_, token) =>
        {
            cancellation.Cancel();
            token.ThrowIfCancellationRequested();
            return null;
        };
        var cancelled = await Pipeline(open, options).RunAsync(CollectionA, [Source()], cancellationToken: cancellation.Token);
        Assert.Equal(IndexRunState.Cancelled, cancelled.Run.State);
        Assert.Equal(["a:lines 1"], await SetsAsync(open.Store));
    }

    [Fact]
    public async Task A_refused_set_is_stored_with_its_problem_and_not_tried_again()
    {
        var open = await OpenAsync();
        (string Code, IReadOnlyList<DocumentFact> Facts)[] cases =
        [
            (EngineMessageCodes.FactsTooMany, [new("thing", "1"), new("thing", "2"), new("thing", "3")]),
            (EngineMessageCodes.FactInvalid, [new("thing", "good"), new("thing", "")]),
            (EngineMessageCodes.FactInvalid, [new("thing", "x") { Certainty = 101 }]),
            (EngineMessageCodes.FactInvalid, [new("thing", "x") { Page = 0 }]),
            (EngineMessageCodes.FactInvalid, [new(FactRules.ReservedKindPrefix + "section", "4.2")]),
        ];
        _connector.Set("a", "thing x", "1");
        var version = 0;
        foreach (var (code, facts) in cases)
        {
            var extractor = new LineFactExtractor { Version = $"{++version}", Instead = (_, _) => facts };
            var options = new IndexPipelineOptions { FactExtractors = [extractor], MaxFactsPerDocument = 2 };
            var refused = await RunAsync(Pipeline(open, options));
            Assert.Equal(["a:" + code], Problems(refused));
            Assert.Equal("lines", refused.FactProblems[0].Reason.Args["Producer"]);
            Assert.DoesNotContain("{", refused.FactProblems[0].Reason.EnglishText, StringComparison.Ordinal);
            Assert.Equal(1, refused.FactSets);
            // Half a set looks like a complete answer: none of it is stored.
            Assert.Empty(await FactsAsync(open.Store));
            Assert.Equal([$"a:lines {version} {code}"], await SetsAsync(open.Store));

            extractor.TakeKeys();
            var again = await RunAsync(Pipeline(open, options));
            Assert.Equal((1, 0), (again.Skipped, again.FactProblems.Count));
            Assert.Empty(extractor.TakeKeys());
        }
        // The document changed: asked again.
        _connector.Set("a", "thing x2", "2");
        await RunAsync(Pipeline(open, new LineFactExtractor { Version = $"{version}" }));
        Assert.Equal(["a:thing x2"], await FactsAsync(open.Store));
    }

    [Fact]
    public async Task A_document_too_large_for_memory_says_why_it_has_no_facts()
    {
        var open = await OpenAsync();
        var extractor = new LineFactExtractor();
        var plain = new IndexPipelineOptions { MaxBufferedBytes = 1_000 };
        var options = plain with { FactExtractors = [extractor] };
        _connector.SetBytes("large", LargeText("thing x"), "1");
        _connector.Set("small", "thing y", "1");
        await RunAsync(Pipeline(open, plain));
        var passages = await PassagesAsync(open.Store);

        // Already indexed: the reason is stored beside the passages, which stay.
        var renewed = await RunAsync(Pipeline(open, options));
        Assert.Equal((2, 0, 2), (renewed.Unchanged, renewed.Reindexed, renewed.FactSets));
        Assert.Equal(["large:" + EngineMessageCodes.FactsTextTooLarge], Problems(renewed));
        Assert.Equal(("lines", "1000"), (renewed.FactProblems[0].Reason.Args["Producer"], renewed.FactProblems[0].Reason.Args["LimitBytes"]));
        Assert.Equal(["small"], extractor.TakeKeys());
        Assert.Equal(passages, await PassagesAsync(open.Store));
        Assert.Equal(["large:lines 1 " + EngineMessageCodes.FactsTextTooLarge, "small:lines 1"], await SetsAsync(open.Store));
        Assert.Equal(2, (await RunAsync(Pipeline(open, options))).Skipped);

        // A new token and a new version at once.
        extractor.Version = "2";
        _connector.SetBytes("large", LargeText("thing x"), "2");
        var both = await RunAsync(Pipeline(open, options));
        Assert.Equal((1, 1, 0, 2), (both.RevisionsUpdated, both.Unchanged, both.Reindexed, both.FactSets));
        Assert.Equal(passages, await PassagesAsync(open.Store));
        Assert.Equal(2, (await RunAsync(Pipeline(open, options))).Skipped);

        // New content.
        _connector.SetBytes("large", LargeText("thing z"), "3");
        var changed = await RunAsync(Pipeline(open, options));
        Assert.Equal((1, 1, 1), (changed.Skipped, changed.Reindexed, changed.FactSets));
        Assert.Equal(2, (await RunAsync(Pipeline(open, options))).Skipped);
    }

    [Fact]
    public async Task Wrong_producers_are_refused_before_anything_runs()
    {
        var open = await OpenAsync();
        var analyzer = new FactAnalyzer("docx", text => new AnalyzedDocument(text));
        IndexPipelineOptions[] wrong =
        [
            new() { FactExtractors = [new LineFactExtractor(), new LineFactExtractor()] },
            new() { FactExtractors = [new LineFactExtractor("Upper")] },
            new() { FactExtractors = [new LineFactExtractor { Version = "" }] },
            new() { FactExtractors = [null!] },
            new() { Analyzers = [analyzer], FactExtractors = [new LineFactExtractor(analyzer.Id)] },
            new() { MaxFactsPerDocument = 0 },
            new() { MaxFactsPerDocument = FactRules.MaxFactsPerSet + 1 },
        ];
        foreach (var options in wrong)
        {
            Assert.ThrowsAny<ArgumentException>(() => Pipeline(open, options));
            await Assert.ThrowsAnyAsync<ArgumentException>(async () =>
                await EngineBuilder.Create(new EngineOptions { Indexing = options }).UseStore(Factory.Create("other")).OpenAsync(Ct));
        }
        // An analyzer without facts is no producer, so its id is free.
        analyzer.FactsVersion = null;
        _ = Pipeline(open, wrong[4]);
    }

    // ---------------------------------------------------------------- places, analyzers

    [Fact]
    public async Task Facts_of_an_analyzer_lead_to_a_passage_and_a_page()
    {
        var open = await OpenAsync();
        var facts = LineFactExtractor.Find("thing title\n\nfirst page\n\nMore\n\nthing second\nthing last");
        var analyzed = new AnalyzedDocument("thing title\n\nfirst page\n\nMore\n\nthing second\nthing last")
        {
            Title = "The title",
            Headings = [new TextHeading(1, 1, "Intro"), new TextHeading(5, 2, "More")],
            Pages = [new TextPage(5, 7), new TextPage(1, 1)],
            Facts = [.. facts, new DocumentFact("stamp", "on-page") { Page = 7 }, new DocumentFact("stamp", "nowhere")],
        };
        var analyzer = new FactAnalyzer("docx", _ => analyzed);
        var extractor = new LineFactExtractor();
        var options = new IndexPipelineOptions { Analyzers = [analyzer], FactExtractors = [extractor] };
        _connector.SetBytes("a.docx", [1], "1");
        Assert.Equal(2, (await RunAsync(Pipeline(open, options), paths: true)).FactSets);

        async Task<string[]> PlacesAsync(string producer) =>
            [.. (await StoredFactsAsync(open.Store)).Where(fact => fact.Producer == producer)
                .Select(fact => $"{fact.Fact.Key} passage {fact.Fact.PassageOrdinal} page {fact.Fact.Page} lines {fact.Fact.Lines}")];
        string[] found = ["title passage 0 page 1 lines ", "second passage 1 page 7 lines ", "last passage 1 page 7 lines "];
        string[] analyzerFound = [.. found, "on-page passage 1 page 7 lines ", "nowhere passage  page  lines "];
        Assert.Equal(analyzerFound, await PlacesAsync(analyzer.Id));
        Assert.Equal(found, await PlacesAsync("lines"));

        // The extractor got what the analyzer found.
        var document = Assert.Single(extractor.TakeAsked());
        Assert.Equal((CollectionA, SourceA, "a.docx", "docx", analyzed.Text, "The title"),
            (document.CollectionId, document.SourceId, document.Key, document.Kind, document.Text, document.Title));
        Assert.Equal((2, 2), (document.Headings.Count, document.Pages.Count));

        // New facts of the same document cost no passage.
        var passages = await PassagesAsync(open.Store);
        analyzed = analyzed with { Facts = [new DocumentFact("thing", "better")] };
        analyzer.FactsVersion = "2";
        var renewed = await RunAsync(Pipeline(open, options), paths: true);
        Assert.Equal((1, 0, 1), (renewed.Unchanged, renewed.Reindexed, renewed.FactSets));
        Assert.Equal(passages, await PassagesAsync(open.Store));
        Assert.Equal(["better passage  page  lines "], await PlacesAsync(analyzer.Id));

        // Without a version there are no facts, whatever the document holds.
        analyzer.FactsVersion = null;
        _connector.SetBytes("a.docx", [1], "2");
        analyzed = analyzed with { Text = "other", HasSourceLines = true };
        Assert.Equal(1, (await RunAsync(Pipeline(open, options with { FactExtractors = [] }), paths: true)).Reindexed);
        Assert.Empty(await SetsAsync(open.Store));
    }

    /// <summary>The extractor of the engine may use its kind, costs no vector in an existing index, and leads to a passage.</summary>
    [Fact]
    public async Task Numbered_sections_are_found_by_their_number()
    {
        var open = await OpenAsync();
        TextHeading[] headings = [new(1, 1, "Contract"), new(3, 2, "4 Payment"), new(7, 3, "4.2 Due date"), new(11, 2, "Annex")];
        const string text = "Contract\n\n4 Payment\n\nIn euros.\n\n4.2 Due date\n\nThirty days.\n\nAnnex\n\nForms.";
        var markdown = new FactAnalyzer("markdown", content => new AnalyzedDocument(content) { Headings = headings, HasSourceLines = true })
        {
            FactsVersion = null, Format = new AnalyzerFormat("markdown", 1_000_000) { IsText = true },
        };
        var word = new FactAnalyzer("docx", _ => new AnalyzedDocument(text) { Headings = headings, Pages = [new TextPage(1, 1), new TextPage(7, 2)] })
        {
            FactsVersion = null,
        };
        var options = new IndexPipelineOptions { Analyzers = [markdown, word] };
        _connector.Set("a.md", text, "1");
        _connector.SetBytes("b.docx", [1], "1");
        _connector.Set("c.txt", "4.2 Plain text has no headings", "1");
        await RunAsync(Pipeline(open, options), paths: true);
        await EmbedAllAsync(open.Store);
        var passages = await PassagesAsync(open.Store);

        // Another extractor still cannot use a kind of the engine.
        var foreign = new LineFactExtractor { Instead = (_, _) => [new DocumentFact(SectionFactExtractor.SectionKind, "4.2")] };
        options = options with { FactExtractors = [new SectionFactExtractor(), foreign] };
        var result = await RunAsync(Pipeline(open, options), paths: true);
        Assert.Equal((3, 0, 6), (result.Unchanged, result.Reindexed, result.FactSets));
        Assert.Equal(
            ["a.md:" + EngineMessageCodes.FactInvalid, "b.docx:" + EngineMessageCodes.FactInvalid, "c.txt:" + EngineMessageCodes.FactInvalid],
            Problems(result).Order(StringComparer.Ordinal));
        Assert.Equal(passages, await PassagesAsync(open.Store));
        Assert.Equal(0, await WithoutVectorAsync(open.Store));
        Assert.Equal(3, (await RunAsync(Pipeline(open, options), paths: true)).Skipped);

        var query = new FactQuery(new SearchFilter([CollectionA])) { Kinds = [SectionFactExtractor.SectionKind], Keys = ["4.2"] };
        var found = (await open.Store.FindFactsAsync(query, Ct)).Items.OrderBy(fact => fact.DocumentKey, StringComparer.Ordinal).ToArray();
        Assert.Equal(["a.md", "b.docx"], found.Select(fact => fact.DocumentKey));
        Assert.All(found, fact => Assert.Equal(("Due date", "4", "3"), (fact.Fact.Name, fact.Fact.Parent, fact.Fact.Attributes!["level"])));
        Assert.Equal((new LineRange(7, 10), null), (found[0].Fact.Lines, found[0].Fact.Page));
        Assert.Equal((null, 2), (found[1].Fact.Lines, found[1].Fact.Page));
        foreach (var fact in found)
        {
            var document = await open.Store.FindDocumentAsync(CollectionA, SourceA, fact.DocumentKey, Ct);
            Assert.Contains("4.2 Due date", (await ChunksOfAsync(open.Store, document!.Id))[fact.Fact.PassageOrdinal!.Value].Text, StringComparison.Ordinal);
        }
        Assert.Equal(["a.md:engine.section 4", "a.md:engine.section 4.2", "b.docx:engine.section 4", "b.docx:engine.section 4.2"], await FactsAsync(open.Store));

        // Other options are another version: the same documents, no new passage.
        options = options with { FactExtractors = [new SectionFactExtractor(new SectionFactOptions { IncludeUnnumbered = true })] };
        Assert.Equal((3, 3), (await RunAsync(Pipeline(open, options), paths: true)) is var renewed ? (renewed.Unchanged, renewed.FactSets) : default);
        Assert.Equal(8, (await FactsAsync(open.Store)).Length);
        Assert.Equal(passages, await PassagesAsync(open.Store));
        Assert.Equal(0, await WithoutVectorAsync(open.Store));
    }

    [Fact]
    public async Task An_analyzer_that_did_not_read_a_large_text_says_so()
    {
        var open = await OpenAsync();
        var analyzer = new FactAnalyzer("markdown", text => new AnalyzedDocument(text) { Facts = LineFactExtractor.Find(text) })
        {
            Format = new AnalyzerFormat("markdown", 20) { IsText = true, ReadLargerAsText = true },
        };
        var options = new IndexPipelineOptions { Analyzers = [analyzer], FactExtractors = [new LineFactExtractor()] };
        _connector.SetBytes("large.md", "thing x\nand more than twenty bytes"u8.ToArray(), "1");
        _connector.SetBytes("small.md", "thing y"u8.ToArray(), "1");
        var result = await RunAsync(Pipeline(open, options), paths: true);
        Assert.Equal(["large.md:" + EngineMessageCodes.FactsTextTooLarge], Problems(result));
        Assert.Equal((analyzer.Id, "20"), (result.FactProblems[0].Reason.Args["Producer"], result.FactProblems[0].Reason.Args["LimitBytes"]));
        // The extractor has the text and reads it.
        Assert.Equal(["large.md:thing x", "small.md:thing y", "small.md:thing y"], await FactsAsync(open.Store));
        Assert.Equal(2, (await RunAsync(Pipeline(open, options), paths: true)).Skipped);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_passages_are_the_same_with_and_without_facts(bool lineNumbers)
    {
        var text = string.Concat(Enumerable.Range(1, 200).Select(i => $"thing t{i}\nSome words of line {i} to fill the passage.\n\n"));
        var chunking = new ChunkerOptions { TargetCharacters = 500, LineNumbers = lineNumbers, SplitLongLines = !lineNumbers };
        async Task<(IndexStoreBase Store, IReadOnlyList<StoredChunk> Passages)> IndexAsync(string storage, params IFactExtractor[] extractors)
        {
            var open = await OpenAsync(storage);
            _connector.Set("a", text, "1");
            var result = await Pipeline(open, extractors).RunAsync(CollectionA, [Source() with { Chunking = chunking }], cancellationToken: Ct);
            Assert.Equal(1, result.Sources[0].Documents.Reindexed);
            return (open.Store, await ChunksOfAsync(open.Store, (await open.Store.FindDocumentAsync(CollectionA, SourceA, "a", Ct))!.Id));
        }
        var plain = await IndexAsync("plain");
        var withFacts = await IndexAsync("facts", new LineFactExtractor());
        Assert.True(plain.Passages.Count > 5);
        Assert.Equal(
            plain.Passages.Select(passage => (passage.Ordinal, passage.Text, passage.SearchText, passage.Lines)),
            withFacts.Passages.Select(passage => (passage.Ordinal, passage.Text, passage.SearchText, passage.Lines)));

        // Every fact leads to the passage with its words, and has lines only when the passages have.
        var facts = await StoredFactsAsync(withFacts.Store);
        Assert.Equal(200, facts.Count);
        Assert.All(facts, fact =>
        {
            Assert.Contains($"thing {fact.Fact.Key}\n", withFacts.Passages[fact.Fact.PassageOrdinal!.Value].Text + "\n", StringComparison.Ordinal);
            Assert.Equal(lineNumbers, fact.Fact.Lines is not null);
        });
    }

    // ---------------------------------------------------------------- interrupted runs, measurements

    [Fact]
    public async Task An_interrupted_run_goes_on_there_only_with_the_same_producers()
    {
        var open = await OpenAsync();
        var extractor = new LineFactExtractor();
        var options = new IndexPipelineOptions { BatchSize = 1, FactExtractors = [extractor] };
        string[] keys = ["a", "b", "c", "d"];
        foreach (var key in keys)
        {
            // Without tokens, only the checkpoint tells what was done.
            _connector.Set(key, "thing " + key);
        }
        async Task InterruptAsync()
        {
            _connector.BeforeRead = key =>
            {
                if (key == "d")
                {
                    throw new InvalidOperationException();
                }
            };
            Assert.Equal(IndexRunState.Failed, (await Pipeline(open, options).RunAsync(CollectionA, [Source()], cancellationToken: Ct)).Run.State);
            Assert.NotNull(await open.Store.GetMetaAsync(CheckpointKey, Ct));
            _connector.BeforeRead = null;
            _connector.TakeReads();
        }
        // "b" was committed without its facts, so it is not done.
        extractor.Instead = (document, _) => document.Key == "b" ? throw new InvalidDataException() : null;
        await InterruptAsync();
        extractor.Instead = null;
        var resumed = await RunAsync(Pipeline(open, options));
        Assert.Equal(["b", "d"], _connector.TakeReads());
        Assert.Equal((2, 1, 1, 2), (resumed.Resumed, resumed.Unchanged, resumed.Reindexed, resumed.FactSets));

        // The checkpoint of a run with other producers does not count.
        await InterruptAsync();
        extractor.Version = "2";
        await RunAsync(Pipeline(open, options));
        Assert.Equal(keys, _connector.TakeReads());
        string[] sets = [.. keys.Select(key => key + ":lines 2")];
        Assert.Equal(sets, await SetsAsync(open.Store));

        // Nor does that of a run with one more, although no set is missing now.
        options = options with { FactExtractors = [extractor, new LineFactExtractor("other")] };
        await InterruptAsync();
        options = options with { FactExtractors = [extractor] };
        Assert.Equal(0, (await RunAsync(Pipeline(open, options))).Resumed);
        Assert.Equal(keys, _connector.TakeReads());
    }

    /// <summary>
    /// The process dies at every store call of a run that renews facts, changes a document and removes one. Whatever was committed, the next
    /// run ends with the same index as one that was never disturbed.
    /// </summary>
    [Theory]
    [InlineData(FaultKind.DiesBefore)]
    [InlineData(FaultKind.DiesAfter)]
    public async Task A_crash_at_any_step_is_repaired_by_the_next_run(FaultKind kind)
    {
        string[] facts = ["a:thing a", "b:thing b", "c:thing changed", "e:thing e"];
        for (var step = 1; ; step++)
        {
            var storage = $"crash-{step}";
            var extractor = new LineFactExtractor();
            var options = new IndexPipelineOptions { BatchSize = 2, FactExtractors = [extractor] };
            foreach (var key in new[] { "a", "b", "c", "d" })
            {
                _connector.Set(key, "thing " + key, "1");
            }
            _connector.Remove("e");
            var before = await OpenAsync(storage);
            await RunAsync(Pipeline(before, options));

            extractor.Version = "2";
            _connector.Set("a", "thing a", "2");
            _connector.Set("c", "thing changed", "2");
            _connector.Remove("d");
            _connector.Set("e", "thing e", "1");
            bool hasFailed;
            await using (var faulty = new FaultyStore(Factory.Create(storage)) { Kind = kind })
            {
                var opened = await EngineStoreOpener.OpenAsync(faulty, null, null, Ct);
                faulty.Reset();
                faulty.FailAt = step;
                await Pipeline((faulty, opened), options).RunAsync(CollectionA, [Source()], cancellationToken: Ct);
                hasFailed = faulty.HasFailed;
            }
            var after = await RunAsync(Pipeline(before, options));
            Assert.Empty(after.FactProblems);
            Assert.Equal(facts, await FactsAsync(before.Store));
            Assert.Equal(["a:lines 2", "b:lines 2", "c:lines 2", "e:lines 2"], await SetsAsync(before.Store));
            Assert.Equal(4, (await RunAsync(Pipeline(before, options))).Skipped);
            if (!hasFailed)
            {
                Assert.True(step > 5, $"Only {step - 1} steps failed.");
                Assert.Equal(4, after.Skipped);
                return;
            }
        }
    }

    [Fact]
    public async Task The_extractors_are_measured_only_when_they_work()
    {
        var open = await OpenAsync();
        _connector.Set("a", "thing x", "1");
        _connector.Set("b", "thing y", "1");
        await RunAsync(Pipeline(open, new LineFactExtractor(), new LineFactExtractor("other")));
        var measured = Assert.Single(_events.OfType<StageMeasured>(), stage => stage.Stage == EngineStage.Facts);
        Assert.Equal((2, MeasuredUnit.Documents), (measured.Count, measured.Unit));
        await RunAsync(Pipeline(open, new LineFactExtractor(), new LineFactExtractor("other")));
        Assert.Single(_events.OfType<StageMeasured>(), stage => stage.Stage == EngineStage.Facts);
    }

    [Fact]
    public async Task No_event_carries_a_fact_or_the_text_of_a_failure()
    {
        const string marker = "QX7Z";
        var sink = new ContentScanningEventSink(marker);
        var extractor = new LineFactExtractor
        {
            Instead = (document, _) => document.Key.EndsWith("bad", StringComparison.Ordinal)
                ? throw new InvalidDataException(marker + " in the message")
                : [new DocumentFact("thing", marker) { Name = marker, Attributes = new Dictionary<string, string> { [marker] = marker } }],
        };
        _connector.Set(marker + " bad", marker);
        _connector.Set(marker + " good", marker);
        await using var engine = await EngineBuilder.Create().UseStore(Factory.Create("main")).AddFactExtractors([extractor]).UseEvents(sink).OpenAsync(Ct);
        engine.SetCollection(new CollectionSpec(CollectionA, [Source()]));
        var result = await engine.SyncAsync(CollectionA, cancellationToken: Ct);
        Assert.Equal((1, 1), (result.Sources[0].Documents.FactSets, result.Sources[0].Documents.FactProblems.Count));
        Assert.Single((await engine.FindFactsAsync(new FactQuery(new SearchFilter([CollectionA])) { Keys = [marker] }, cancellationToken: Ct)).Items);
        Assert.Contains(sink.Events.OfType<StageMeasured>(), stage => stage.Stage == EngineStage.Facts);
        Assert.Empty(sink.Findings);
    }
}
