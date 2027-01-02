// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Diagnostics;
using System.Reflection;
using ContextIndex.Engine.Analysis;
using ContextIndex.Engine.Events;
using ContextIndex.Engine.Files;
using ContextIndex.Engine.Indexing;
using ContextIndex.Engine.Runs;
using ContextIndex.Engine.Searching;
using ContextIndex.Engine.Sources;
using ContextIndex.Engine.Testing;
using ContextIndex.Engine.Text;

namespace ContextIndex.Engine.Analyzers.Pdf.Tests;

public sealed class PdfExceptionTests : EngineExceptionTests
{
    protected override Assembly[] Assemblies => [typeof(DocumentKey).Assembly, typeof(PdfAnalyzers).Assembly];
}

/// <summary>What the analyzer reads, and that a hostile file ends only its own helper process.</summary>
public sealed class PdfAnalyzerTests(ITestOutputHelper output)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<AnalyzedDocument> AnalyzeAsync(byte[] bytes, PdfAnalyzerOptions? options = null, CancellationToken? cancellationToken = null)
    {
        await using var content = SourceContent.FromStream(new MemoryStream(bytes));
        return await Assert.Single(PdfAnalyzers.Create(options)).AnalyzeAsync(DocumentKind.Pdf, content, cancellationToken ?? Ct);
    }

    private async Task<EngineMessage> RefusedAsync(byte[] bytes, PdfAnalyzerOptions? options = null)
    {
        var watch = Stopwatch.StartNew();
        var exception = await Assert.ThrowsAsync<SourceReadException>(() => AnalyzeAsync(bytes, options));
        output.WriteLine($"{bytes.Length / 1024} KB: {exception.EngineMessage} after {watch.Elapsed.TotalSeconds:0.0} s");
        Assert.Equal(DocumentKind.Pdf, exception.EngineMessage.Args["Format"]);
        Assert.DoesNotContain("{", exception.Message, StringComparison.Ordinal);
        return exception.EngineMessage;
    }

    [Fact]
    public async Task Pages_keep_their_numbers_and_the_document_its_title()
    {
        var document = await AnalyzeAsync(PdfFile.Pages("First page", "", "Third page"));
        Assert.Equal("First page\n\nThird page", document.Text);
        Assert.Equal([new(1, 1), new(3, 3)], document.Pages);
        Assert.Equal("The title", document.Title);
        Assert.False(document.HasSourceLines);
        Assert.Equal("", (await AnalyzeAsync(PdfFile.Pages(""))).Text);
    }

    [Fact]
    public async Task Pages_that_are_pictures_without_text_are_reported()
    {
        var document = await AnalyzeAsync(PdfFile.Scans(
            (600, 800, ""),                     // 1: a scan
            (0, 0, "A page of normal text, long enough to be more than a stamp."),
            (600, 800, "Page 3"),               // 3: a scan with a stamp
            (0, 0, ""),                         // 4: blank, nothing to recognise
            (100, 100, "Fig. 4"),               // 5: a short text beside a small picture
            (100, 100, ""),                     // 6: only a picture, also a small one
            (600, 800, "The text layer of a scan that was recognised before."),
            (0, 0, "Short")));

        Assert.Equal([1, 3, 6], document.PagesWithoutTextLayer);
        // The little text of page 3 stays searchable.
        Assert.Contains("Page 3", document.Text, StringComparison.Ordinal);
        Assert.Equal([2, 3, 5, 7, 8], document.Pages.Select(page => page.Number));
        Assert.Empty((await AnalyzeAsync(PdfFile.Pages("First page", "", "Third page"))).PagesWithoutTextLayer);
    }

    [Fact]
    public async Task MinTextLettersPerPage_decides_how_many_visible_characters_still_count_as_a_scan()
    {
        var scan = PdfFile.Scans((600, 800, new string('x', 40)));
        Assert.Empty((await AnalyzeAsync(scan)).PagesWithoutTextLayer);
        Assert.Equal([1], (await AnalyzeAsync(scan, new PdfAnalyzerOptions { MinTextLettersPerPage = 50 })).PagesWithoutTextLayer);
        Assert.Throws<ArgumentOutOfRangeException>(() => PdfAnalyzers.Create(new PdfAnalyzerOptions { MinTextLettersPerPage = -1 }));
    }

    [Fact]
    public async Task The_page_count_is_reported_even_for_blank_pages_the_text_leaves_out()
    {
        var document = await AnalyzeAsync(PdfFile.Pages("First page", "", "Third page"));
        Assert.Equal(3, document.PageCount);
        Assert.Equal([1, 3], document.Pages.Select(page => page.Number));
    }

    [Fact]
    public async Task A_heading_of_the_outline_carries_its_own_page_even_when_it_points_to_a_blank_one()
    {
        var bytes = PdfFile.Outline(
            ["First page", "", "Third page"],
            ("Intro", 1, 1),
            ("Blank page", 1, 2),
            ("Chapter", 1, 3));

        var document = await AnalyzeAsync(bytes);

        Assert.Equal(3, document.PageCount);
        var headings = document.Headings.OrderBy(heading => heading.Page).ToList();
        Assert.Equal(["Intro", "Blank page", "Chapter"], headings.Select(heading => heading.Title));
        Assert.Equal([1, 1, 1], headings.Select(heading => heading.Level));
        Assert.Equal([1, 2, 3], headings.Select(heading => heading.Page));
        // The blank page has no line of its own: the heading falls back to the next page that has one.
        var onPage1 = Assert.Single(document.Pages, page => page.Number == 1);
        var onPage3 = Assert.Single(document.Pages, page => page.Number == 3);
        Assert.Equal(onPage1.Line, headings.Single(heading => heading.Page == 1).Line);
        Assert.Equal(onPage3.Line, headings.Single(heading => heading.Page == 2).Line);
        Assert.Equal(onPage3.Line, headings.Single(heading => heading.Page == 3).Line);
    }

    [Fact]
    public async Task The_document_and_its_search_hits_tell_which_pages_need_text_recognition()
    {
        var root = Directory.CreateTempSubdirectory("contextindex-engine-pdf-").FullName;
        try
        {
            void Write(string name, byte[] bytes) => File.WriteAllBytes(Path.Combine(root, name), bytes);
            Write("scan.pdf", PdfFile.Scans((600, 800, ""), (600, 800, ""), (600, 800, "")));
            Write("mixed.pdf", PdfFile.Scans((0, 0, "Harbour lights seen from the old stone pier."), (600, 800, ""), (600, 800, "Volcano 3")));
            Write("text.pdf", PdfFile.Pages("Garden"));
            var store = new InMemoryStoreFactory().Create("main");
            await using var engine = await EngineBuilder.Create().UseStore(store).AddAnalyzers(PdfAnalyzers.Create()).OpenAsync(Ct);
            engine.SetCollection(new CollectionSpec("c", [FileSource.Create(Guid.NewGuid(), root, ScanPolicy.Documents)]));
            var run = await engine.SyncAsync("c", cancellationToken: Ct);
            Assert.Empty(Assert.Single(run.Sources).Documents.Rejected);

            var documents = (await store.ListDocumentsAsync(new DocumentListQuery("c"), Ct)).Items.ToDictionary(document => document.Key);
            // A scan has no passage, so no search finds it: the document is where the host learns of it.
            Assert.Equal((0, "1,2,3"), (documents["scan.pdf"].ChunkCount, string.Join(',', documents["scan.pdf"].PagesWithoutTextLayer)));
            Assert.Equal([2, 3], documents["mixed.pdf"].PagesWithoutTextLayer);
            Assert.Empty(documents["text.pdf"].PagesWithoutTextLayer);

            async Task<SearchHit> FindAsync(string text) =>
                Assert.Single((await engine.SearchAsync(new SearchQuery(text, ["c"], SearchMode.Keyword), Ct)).Hits);
            var first = await FindAsync("Harbour");
            Assert.Equal([2, 3], first.PagesWithoutTextLayer);
            Assert.False(first.PageLacksTextLayer);
            var stamp = await FindAsync("Volcano");
            Assert.Equal((3, true), (stamp.Citation.Page, stamp.PageLacksTextLayer));
            var plain = await FindAsync("Garden");
            Assert.Empty(plain.PagesWithoutTextLayer);
            Assert.False(plain.PageLacksTextLayer);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData("page tree with 50 000 levels", EngineMessageCodes.DocumentReaderCrashed, null)]
    [InlineData("20 000 forms inside each other", EngineMessageCodes.DocumentTooComplex, "FormDepth")]
    [InlineData("forms that draw each other a billion times", EngineMessageCodes.DocumentTimeout, null)]
    [InlineData("4 GB of spaces", EngineMessageCodes.DocumentTooComplex, nameof(PdfAnalyzerOptions.MaxMemoryBytes))]
    [InlineData("600 MB of operators", EngineMessageCodes.DocumentTooComplex, nameof(PdfAnalyzerOptions.MaxMemoryBytes))]
    [InlineData("8 GB of spaces compressed twice", EngineMessageCodes.DocumentTooComplex, nameof(PdfAnalyzerOptions.MaxMemoryBytes))]
    [InlineData("5 million letters on a page", EngineMessageCodes.DocumentTooComplex, nameof(PdfAnalyzerOptions.MaxMemoryBytes))]
    public async Task A_hostile_file_is_refused_and_the_next_one_is_read(string name, string code, string? limit)
    {
        var bytes = name switch
        {
            "page tree with 50 000 levels" => PdfFile.PageTree(50_000),
            "20 000 forms inside each other" => PdfFile.Forms(20_000, 1),
            "forms that draw each other a billion times" => PdfFile.Forms(10, 10),
            "4 GB of spaces" => PdfFile.Bomb(" ", 4L << 30),
            "600 MB of operators" => PdfFile.Bomb("q Q ", 600L << 20),
            "8 GB of spaces compressed twice" => PdfFile.Bomb(" ", 8L << 30, twice: true),
            _ => PdfFile.Letters(5_000_000),
        };
        var options = new PdfAnalyzerOptions { MaxReadTime = TimeSpan.FromSeconds(code == EngineMessageCodes.DocumentTimeout ? 5 : 60) };
        var refusal = await RefusedAsync(bytes, options);
        Assert.Equal(code, refusal.Code);
        Assert.Equal(limit, refusal.Args.GetValueOrDefault("Limit"));
        Assert.Equal("Hello", (await AnalyzeAsync(PdfFile.Pages("Hello"))).Text);
    }

    /// <summary>
    /// A limit of the helper, so the same on every system. The stack of the main thread is not: Linux and macOS read 50 000 levels that
    /// ended the helper on Windows.
    /// </summary>
    [Fact]
    public async Task A_page_tree_deeper_than_its_limit_is_refused_on_every_system()
    {
        Assert.Equal("", (await AnalyzeAsync(PdfFile.PageTree(1_024))).Text);
        var refusal = await RefusedAsync(PdfFile.PageTree(1_025));
        Assert.Equal((EngineMessageCodes.DocumentTooComplex, "PageTreeDepth", "1024"), (refusal.Code, refusal.Args["Limit"], refusal.Args["Maximum"]));
    }

    /// <summary>
    /// Forms inside each other: PdfPig draws them with recursion, so 20 000 levels ended the stack of the reader. Now the levels are
    /// counted before a page is read.
    /// </summary>
    [Fact]
    public async Task Forms_deeper_than_their_limit_are_refused_on_every_system()
    {
        Assert.Equal("", (await AnalyzeAsync(PdfFile.Forms(100, 1))).Text);
        var refusal = await RefusedAsync(PdfFile.Forms(101, 1));
        Assert.Equal((EngineMessageCodes.DocumentTooComplex, "FormDepth", "100"), (refusal.Code, refusal.Args["Limit"], refusal.Args["Maximum"]));
    }

    /// <summary>PdfPig leaves out only a form that draws itself by its own name; two forms that draw each other ended the reader.</summary>
    [Fact]
    public async Task Forms_that_draw_each_other_are_refused_and_a_form_that_draws_itself_is_read()
    {
        var refusal = await RefusedAsync(PdfFile.FormLoop());
        Assert.Equal((EngineMessageCodes.DocumentTooComplex, "FormDepth"), (refusal.Code, refusal.Args["Limit"]));
        Assert.Equal("Hello", (await AnalyzeAsync(PdfFile.FormThatDrawsItself("Hello"))).Text);
    }

    [Fact]
    public async Task Marked_contents_inside_each_other_do_no_harm()
    {
        var watch = Stopwatch.StartNew();
        var document = await AnalyzeAsync(PdfFile.MarkedContents(200_000));
        output.WriteLine($"200 000 levels after {watch.Elapsed.TotalSeconds:0.0} s");
        Assert.Equal("\u0628", document.Text);
    }

    [Fact]
    public async Task Files_that_are_no_pdf_need_a_password_or_exceed_a_limit_are_refused()
    {
        Assert.Equal(EngineMessageCodes.DocumentDamaged, (await RefusedAsync([])).Code);
        Assert.Equal(EngineMessageCodes.DocumentDamaged, (await RefusedAsync("just text"u8.ToArray())).Code);
        Assert.Equal(EngineMessageCodes.DocumentDamaged, (await RefusedAsync("%PDF-1.7 and nothing else"u8.ToArray())).Code);
        Assert.Equal(EngineMessageCodes.DocumentEncrypted, (await RefusedAsync(PdfFile.Encrypted())).Code);

        var pages = PdfFile.Pages("one", "two", "three");
        var options = new PdfAnalyzerOptions { MaxPages = 3, MaxTextCharacters = 11 };
        Assert.Equal(3, (await AnalyzeAsync(pages, options)).Pages.Count);
        var refusal = await RefusedAsync(pages, options with { MaxPages = 2 });
        Assert.Equal((EngineMessageCodes.DocumentTooComplex, "MaxPages", "2"), (refusal.Code, refusal.Args["Limit"], refusal.Args["Maximum"]));
        refusal = await RefusedAsync(pages, options with { MaxTextCharacters = 10 });
        Assert.Equal((EngineMessageCodes.DocumentTooComplex, "MaxTextCharacters"), (refusal.Code, refusal.Args["Limit"]));
    }

    [Fact]
    public async Task A_helper_that_does_not_start_or_does_not_answer_is_no_fault_of_the_file()
    {
        var missing = new PdfHelperCommand(Path.Combine(AppContext.BaseDirectory, "no-such-helper"), []);
        Assert.Equal(EngineMessageCodes.DocumentReaderUnavailable, (await RefusedAsync(PdfFile.Pages("x"), new() { Helper = missing })).Code);
        // It starts, but it is no helper.
        var other = PdfHelperCommand.DotnetHost() with { Arguments = ["--version"] };
        Assert.Equal(EngineMessageCodes.DocumentReaderUnavailable, (await RefusedAsync(PdfFile.Pages("x"), new() { Helper = other })).Code);
        Assert.False(PdfHelper.RunIfRequested(["some", "other", "arguments"]));
    }

    [Fact]
    public async Task A_cancelled_analysis_ends_its_helper()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        cancellation.CancelAfter(TimeSpan.FromSeconds(2));
        var watch = Stopwatch.StartNew();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => AnalyzeAsync(PdfFile.Forms(10, 10), cancellationToken: cancellation.Token));
        // ReadAsync returns only after the process has ended.
        Assert.InRange(watch.Elapsed, TimeSpan.Zero, TimeSpan.FromMinutes(1));
    }

    /// <summary>A hostile file may have taken over the helper: what it writes is checked like any other foreign data.</summary>
    [Theory]
    [InlineData("null")]
    [InlineData("{\"Pages\":null}")]
    [InlineData("{\"Pages\":[null]}")]
    [InlineData("{\"Pages\":[{\"Number\":1,\"Text\":null}]}")]
    [InlineData("{\"Pages\":[{\"Number\":1}]}")]
    public void An_answer_that_the_helper_never_gives_is_refused(string answer) =>
        Assert.Null(PdfText.Parse(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(answer))));

    [Fact]
    public async Task A_helper_ends_when_the_app_is_gone()
    {
        var command = PdfHelperCommand.DotnetHost();
        using var process = Process.Start(new ProcessStartInfo(command.FileName, [.. command.Arguments, PdfHelper.Argument, "100", "1000", "32"])
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            CreateNoWindow = true,
        })!;
        var bytes = PdfFile.Forms(10, 10);
        await process.StandardInput.BaseStream.WriteAsync(BitConverter.GetBytes(bytes.Length), Ct);
        await process.StandardInput.BaseStream.WriteAsync(bytes, Ct);
        await process.StandardInput.BaseStream.FlushAsync(Ct);
        // Without the end of its input it would work on this file for hours.
        process.StandardInput.Close();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        limit.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            await process.WaitForExitAsync(limit.Token);
            Assert.Equal(2, process.ExitCode);
        }
        finally
        {
            process.Kill();
        }
    }

    private static PdfAnalyzer Analyzer(PdfAnalyzerOptions options) => (PdfAnalyzer)Assert.Single(PdfAnalyzers.Create(options));

    private static async Task<AnalyzedDocument> ReadAsync(IDocumentAnalyzer analyzer, byte[] bytes)
    {
        await using var content = SourceContent.FromStream(new MemoryStream(bytes));
        return await analyzer.AnalyzeAsync(DocumentKind.Pdf, content, Ct);
    }

    private static readonly PdfAnalyzerOptions OneReusedHelper = new() { MaxHelpers = 1, MaxDocumentsPerHelper = 100 };

    [Fact]
    public async Task A_helper_that_reads_several_documents_gives_what_one_helper_for_each_gives()
    {
        byte[][] files =
        [
            PdfFile.Pages("First page", "", "Third page"), PdfFile.Pages(""), PdfFile.MarkedContents(1_000),
            PdfFile.Glyphs([["\u0628", "\u0627"]], rightToLeft: true), PdfFile.FormThatDrawsItself("Hello"),
            .. Enumerable.Range(0, 10).Select(i => PdfFile.Pages($"Page {i}", $"Second page {i}")),
            // Real fonts: what the reader keeps of one file must not change the next.
            .. Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "ArabicCorpus"), "*.pdf").Order(StringComparer.Ordinal).Select(File.ReadAllBytes),
        ];
        var reused = Analyzer(OneReusedHelper);
        var once = Analyzer(new PdfAnalyzerOptions { MaxDocumentsPerHelper = 1 });
        foreach (var file in files)
        {
            var expected = await ReadAsync(once, file);
            var actual = await ReadAsync(reused, file);
            Assert.Equal((expected.Text, expected.Title), (actual.Text, actual.Title));
            Assert.Equal(expected.Pages, actual.Pages);
        }
        Assert.Equal((1, files.Length), (reused.HelpersStarted, once.HelpersStarted));
        // In parallel the order of the answers stays that of the documents.
        var parallel = Analyzer(new PdfAnalyzerOptions { MaxHelpers = 3, MaxDocumentsPerHelper = 100 });
        var texts = await Task.WhenAll(files.Select(async file => (await ReadAsync(parallel, file)).Text));
        Assert.Equal(await Task.WhenAll(files.Select(async file => (await ReadAsync(once, file)).Text)), texts);
        Assert.InRange(parallel.HelpersStarted, 1, 3);
    }

    /// <summary>A helper that crashes, hangs or runs out of memory ends; the next document gets a new one. A refusal of its own keeps it.</summary>
    [Theory]
    [InlineData("page tree with 50 000 levels", EngineMessageCodes.DocumentReaderCrashed, 2)]
    [InlineData("forms that draw each other a billion times", EngineMessageCodes.DocumentTimeout, 2)]
    [InlineData("5 million letters on a page", EngineMessageCodes.DocumentTooComplex, 2)]
    [InlineData("20 000 forms inside each other", EngineMessageCodes.DocumentTooComplex, 1)]
    [InlineData("needs a password", EngineMessageCodes.DocumentEncrypted, 1)]
    [InlineData("damaged", EngineMessageCodes.DocumentDamaged, 1)]
    public async Task With_reused_helpers_a_hostile_file_ends_only_its_own_helper(string name, string code, int helpers)
    {
        var bytes = name switch
        {
            "page tree with 50 000 levels" => PdfFile.PageTree(50_000),
            "forms that draw each other a billion times" => PdfFile.Forms(10, 10),
            "5 million letters on a page" => PdfFile.Letters(5_000_000),
            "20 000 forms inside each other" => PdfFile.Forms(20_000, 1),
            "needs a password" => PdfFile.Encrypted(),
            _ => "%PDF-1.7 and nothing else"u8.ToArray(),
        };
        var analyzer = Analyzer(OneReusedHelper with { MaxReadTime = TimeSpan.FromSeconds(code == EngineMessageCodes.DocumentTimeout ? 5 : 60) });
        Assert.Equal("Before", (await ReadAsync(analyzer, PdfFile.Pages("Before"))).Text);
        var refusal = await Assert.ThrowsAsync<SourceReadException>(() => ReadAsync(analyzer, bytes));
        output.WriteLine($"{name}: {refusal.EngineMessage}");
        Assert.Equal(code, refusal.EngineMessage.Code);
        Assert.Equal("After", (await ReadAsync(analyzer, PdfFile.Pages("After"))).Text);
        Assert.Equal(helpers, analyzer.HelpersStarted);
    }

    /// <summary>A stream whose length is not what it gives: <paramref name="length"/>, or the bytes when it is null.</summary>
    private sealed class ChangingStream(byte[] bytes, long? length = null, byte[]? growth = null) : MemoryStream(bytes.Length)
    {
        private bool _grown;

        public override long Length => length ?? base.Length;

        public static ChangingStream Of(byte[] bytes, long? length = null, byte[]? growth = null)
        {
            var stream = new ChangingStream(bytes, length, growth);
            stream.Write(bytes);
            stream.Position = 0;
            return stream;
        }

        /// <summary>Grows by <c>growth</c> once the first 2 KB were read, as a file that is written while it is read.</summary>
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (growth is not null && !_grown && Position > 2048)
            {
                _grown = true;
                var position = Position;
                Seek(0, SeekOrigin.End);
                Write(growth);
                Position = position;
            }
            return await base.ReadAsync(buffer, cancellationToken);
        }
    }

    /// <summary>
    /// The helper gets exactly the bytes it was told; a stream that gives fewer or more changed while it was read. Only this document fails,
    /// and its helper ends: it would take the rest for the next document.
    /// </summary>
    [Theory]
    [InlineData("shorter than its length")]
    [InlineData("longer than its length")]
    [InlineData("grows while it is sent")]
    public async Task A_document_that_changes_while_it_is_sent_ends_its_helper(string name)
    {
        var bytes = PdfFile.Pages(new string('x', 3_000), "Second page");
        var analyzer = Analyzer(OneReusedHelper);
        Assert.Equal("Before", (await ReadAsync(analyzer, PdfFile.Pages("Before"))).Text);
        await using (var content = SourceContent.FromStream(name switch
        {
            "shorter than its length" => ChangingStream.Of(bytes, bytes.Length + 100),
            "longer than its length" => ChangingStream.Of(bytes, bytes.Length - 100),
            _ => ChangingStream.Of(bytes, growth: PdfFile.Pages("Appended")),
        }))
        {
            var refusal = await Assert.ThrowsAsync<SourceReadException>(() => analyzer.AnalyzeAsync(DocumentKind.Pdf, content, Ct).AsTask());
            Assert.Equal(EngineMessageCodes.SourceDocumentChanged, refusal.EngineMessage.Code);
        }
        Assert.Equal("After", (await ReadAsync(analyzer, PdfFile.Pages("After"))).Text);
        Assert.Equal(2, analyzer.HelpersStarted);
    }

    /// <summary>The fake helper, which breaks the protocol when a file asks for it.</summary>
    internal static PdfHelperCommand FakeHelper
    {
        get
        {
            const string App = "ContextIndex.Engine.Analyzers.Pdf.FakeHelper";
            var folder = Path.Combine(
                PackageClosure.RepositoryRoot(), "tests", App,
                Path.GetRelativePath(Path.Combine(PackageClosure.RepositoryRoot(), "tests", typeof(PdfAnalyzerTests).Assembly.GetName().Name!), AppContext.BaseDirectory));
            return new PdfHelperCommand(PdfHelperCommand.DotnetHost().FileName, ["exec", Path.Combine(folder, App + ".dll")]);
        }
    }

    /// <summary>
    /// An answer to another request, or bytes nobody asked for, mean that the helper is not the one it was: the answer is refused, the helper
    /// ends and the next document gets a new one.
    /// </summary>
    [Fact]
    public async Task A_helper_that_answers_another_request_or_writes_unasked_ends()
    {
        var analyzer = Analyzer(OneReusedHelper with { Helper = FakeHelper });
        var before = PdfFile.Pages("Before");
        Assert.Equal($"fake {before.Length}", (await ReadAsync(analyzer, before)).Text);
        var refusal = await Assert.ThrowsAsync<SourceReadException>(() => ReadAsync(analyzer, PdfFile.Pages("WRONG-REQUEST")));
        Assert.Equal(EngineMessageCodes.DocumentReaderCrashed, refusal.EngineMessage.Code);
        var after = PdfFile.Pages("After");
        Assert.Equal($"fake {after.Length}", (await ReadAsync(analyzer, after)).Text);
        Assert.Equal(2, analyzer.HelpersStarted);

        var unasked = PdfFile.Pages("UNASKED");
        Assert.Equal($"fake {unasked.Length}", (await ReadAsync(analyzer, unasked)).Text);
        await Task.Delay(TimeSpan.FromSeconds(1), Ct);
        Assert.Equal($"fake {after.Length}", (await ReadAsync(analyzer, after)).Text);
        Assert.Equal(3, analyzer.HelpersStarted);
    }

    /// <summary>Secure by default: no two files share a process unless the host asks for it.</summary>
    [Fact]
    public async Task By_default_a_helper_reads_one_document()
    {
        Assert.Equal(1, new PdfAnalyzerOptions().MaxDocumentsPerHelper);
        var analyzer = Analyzer(new PdfAnalyzerOptions { MaxHelpers = 1 });
        var file = PdfFile.Pages("x");
        for (var i = 0; i < 3; i++)
        {
            await ReadAsync(analyzer, file);
        }
        Assert.Equal((3, 0), (analyzer.HelpersStarted, analyzer.IdleHelpers));
    }

    [Fact]
    public async Task A_helper_ends_after_its_documents_its_lifetime_or_a_time_without_work()
    {
        var file = PdfFile.Pages("x");
        var analyzer = Analyzer(OneReusedHelper with { MaxDocumentsPerHelper = 3 });
        for (var i = 0; i < 7; i++)
        {
            await ReadAsync(analyzer, file);
        }
        Assert.Equal(3, analyzer.HelpersStarted);

        analyzer = Analyzer(OneReusedHelper with { MaxHelperLifetime = TimeSpan.FromTicks(1) });
        await ReadAsync(analyzer, file);
        await ReadAsync(analyzer, file);
        Assert.Equal((2, 0), (analyzer.HelpersStarted, analyzer.IdleHelpers));

        analyzer = Analyzer(OneReusedHelper);
        var time = new ManualTime();
        analyzer.TimeProvider = time;
        await ReadAsync(analyzer, file);
        time.Advance(PdfAnalyzer.IdleTime - TimeSpan.FromTicks(1));
        Assert.Equal(1, analyzer.IdleHelpers);
        time.Advance(TimeSpan.FromTicks(1));
        var watch = Stopwatch.StartNew();
        while (analyzer.IdleHelpers > 0 && watch.Elapsed < TimeSpan.FromSeconds(30))
        {
            await Task.Delay(50, Ct);
        }
        Assert.Equal(0, analyzer.IdleHelpers);
        await ReadAsync(analyzer, file);
        Assert.Equal(2, analyzer.HelpersStarted);
        // The clock stands still otherwise, and the last helper would stay until the tests end.
        time.Advance(PdfAnalyzer.IdleTime);
    }

    [Fact]
    public void Wrong_limits_are_rejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => PdfAnalyzers.Create(new PdfAnalyzerOptions { MaxPages = 0 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => PdfAnalyzers.Create(new PdfAnalyzerOptions { MaxDocumentsPerHelper = 0 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => PdfAnalyzers.Create(new PdfAnalyzerOptions { MaxHelperLifetime = TimeSpan.Zero }));
        Assert.Throws<ArgumentOutOfRangeException>(() => PdfAnalyzers.Create(new PdfAnalyzerOptions { MaxReadTime = TimeSpan.Zero }));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => PdfAnalyzers.Create(new PdfAnalyzerOptions { MaxMemoryBytes = PdfAnalyzerOptions.MinMemoryBytes - 1 }));
    }

    [Fact]
    public void The_package_brings_one_managed_library_and_the_engine_does_not_know_it()
    {
        const string Package = "ContextIndex.Engine.Analyzers.Pdf";
        var closure = PackageClosure.Closure(Package);
        Assert.Empty(PackageClosure.FindBanned(closure));
        Assert.Equal(["PdfPig"], closure.Packages);
        Assert.Equal(["ContextIndex.Engine.Abstractions"], closure.Projects);
        Assert.Equal(["Microsoft.NETCore.App"], closure.FrameworkReferences);
        Assert.Empty(PackageClosure.MeasureDeployment(Package, "win-x64").NativeFiles);
        Assert.Empty(PackageClosure.MeasureDeployment(Package, "linux-arm64").NativeFiles);
        Assert.All(
            PackageClosure.OtherPackages(Package),
            project => Assert.DoesNotContain(Package, PackageClosure.Closure(project).Projects));
    }

    [Fact]
    public async Task In_a_run_only_the_hostile_file_fails_and_keeps_its_indexed_version()
    {
        var root = Directory.CreateTempSubdirectory("contextindex-engine-pdf-").FullName;
        try
        {
            void Write(string name, byte[] bytes) => File.WriteAllBytes(Path.Combine(root, name), bytes);
            Write("a.pdf", PdfFile.Pages("Harbour"));
            await using var engine = await EngineBuilder.Create()
                .UseStore(new InMemoryStoreFactory().Create("main")).AddAnalyzers(PdfAnalyzers.Create()).OpenAsync(Ct);
            engine.SetCollection(new CollectionSpec("c", [FileSource.Create(Guid.NewGuid(), root, ScanPolicy.Documents)]));
            await engine.SyncAsync("c", cancellationToken: Ct);

            Write("a.pdf", PdfFile.PageTree(50_000));
            Write("b.pdf", PdfFile.Pages("Garden", "Volcano"));
            var run = await engine.SyncAsync("c", cancellationToken: Ct);
            Assert.Null(run.Exception);
            Assert.Equal(IndexRunState.Completed, run.Run.State);
            var documents = Assert.Single(run.Sources).Documents;
            var rejected = Assert.Single(documents.Rejected);
            Assert.Equal(("a.pdf", EngineMessageCodes.DocumentReaderCrashed), (rejected.Key, rejected.Reason.Code));
            Assert.Equal(1, documents.Reindexed);
            Assert.Equal(2, Assert.Single(run.Run.Stages, stage => stage.Stage == EngineStage.Parse).Count);

            async Task<Citation> FindAsync(string text) =>
                Assert.Single((await engine.SearchAsync(new SearchQuery(text, ["c"], SearchMode.Keyword), Ct)).Hits).Citation;
            Assert.Equal("a.pdf", (await FindAsync("Harbour")).Passage.DocumentKey);
            var second = await FindAsync("Volcano");
            Assert.Equal(("b.pdf", 2), (second.Passage.DocumentKey, second.Page));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
