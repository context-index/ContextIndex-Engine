// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Text;
using ContextIndex.Engine.Indexing;
using ContextIndex.Engine.Runs;
using ContextIndex.Engine.Sources;
using ContextIndex.Engine.Testing;

namespace ContextIndex.Engine.Tests;

/// <summary>Reader views: the sections of an indexed document with their level and lines, and lines read from the source.</summary>
public sealed class ReaderViewTests
{
    private const string Collection = "books";

    private static readonly Guid SourceId = Guid.Parse("6f1c1a52-6d0e-4c43-9a37-1f6f0c5d2b10");

    /// <summary>
    /// Eight lines with Windows line breaks; the final break starts no ninth line. Every section is longer than a passage, so that each heading
    /// starts one.
    /// </summary>
    private static readonly string[] BookLines =
        ["# Chapter 1", Words("intro"), "## Lesson 1", Words("first"), "## Lesson 2", Words("second"), "# Chapter 2", Words("end")];

    private static readonly string Book = string.Concat(BookLines.Select(line => line + "\r\n"));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Words(string word) => string.Join(' ', Enumerable.Repeat(word, 1300 / (word.Length + 1)));

    private static string LinesOf(int start, int end) => string.Join('\n', BookLines[(start - 1)..end]);

    private static async Task<(IndexEngine Engine, Connector Connector)> IndexAsync()
    {
        var connector = new Connector();
        connector.Set("book.md", () => SourceContent.FromText(Book));
        var engine = await EngineBuilder.Create().UseStore(new InMemoryIndexStore()).OpenAsync(Ct);
        engine.SetCollection(new CollectionSpec(Collection, [ConnectorSource.Create(SourceId, connector) with { KeysArePaths = true }]));
        Assert.Equal(IndexRunState.Completed, (await engine.SyncAsync(Collection, cancellationToken: Ct)).Run.State);
        return (engine, connector);
    }

    [Fact]
    public async Task The_sections_of_a_document_have_their_level_and_lines_and_the_lines_read_them()
    {
        var (engine, _) = await IndexAsync();
        await using var disposing = engine;
        var document = await engine.Store!.FindDocumentAsync(Collection, SourceId, "book.md", Ct);
        var sections = await engine.Store.GetSectionsAsync(document!.Id, Ct);
        Assert.Equal(
            ["Chapter 1", "Chapter 1/Lesson 1", "Chapter 1/Lesson 2", "Chapter 2"],
            sections.Select(section => string.Join('/', section.HeadingPath)));
        Assert.Equal([1, 2, 2, 1], sections.Select(section => section.Level));
        Assert.Equal(
            [new LineRange(1, 6), new LineRange(3, 4), new LineRange(5, 6), new LineRange(7, 8)],
            sections.Select(section => section.Lines!.Value));

        var lesson = await engine.ReadLinesAsync(Collection, SourceId, "book.md", sections[1].Lines!.Value, cancellationToken: Ct);
        Assert.Equal(new SourceLines(LinesOf(3, 4), new LineRange(3, 4), Truncated: false), lesson);
        Assert.StartsWith("## Lesson 1\nfirst first", lesson!.Text, StringComparison.Ordinal);
        var chapter = await engine.ReadLinesAsync(Collection, SourceId, "book.md", sections[0].Lines!.Value, cancellationToken: Ct);
        Assert.Equal(LinesOf(1, 6), chapter!.Text);
        Assert.False(chapter.EndOfDocument);
        Assert.Equal("## Lesson 2", (await engine.ReadLinesAsync(Collection, SourceId, "book.md", new LineRange(5, 5), cancellationToken: Ct))!.Text);
    }

    [Fact]
    public async Task A_range_past_the_end_is_shortened_and_says_so()
    {
        var (engine, _) = await IndexAsync();
        await using var disposing = engine;
        var end = await engine.ReadLinesAsync(Collection, SourceId, "book.md", new LineRange(7, 20), cancellationToken: Ct);
        Assert.Equal(new SourceLines(LinesOf(7, 8), new LineRange(7, 8), Truncated: false) { EndOfDocument = true }, end);
        var exact = await engine.ReadLinesAsync(Collection, SourceId, "book.md", new LineRange(8, 8), cancellationToken: Ct);
        Assert.False(exact!.EndOfDocument);
        foreach (var beyond in new[] { new LineRange(9, 12), new LineRange(int.MaxValue - 5, int.MaxValue) })
        {
            var nothing = await engine.ReadLinesAsync(Collection, SourceId, "book.md", beyond, cancellationToken: Ct);
            Assert.Equal(new SourceLines("", null, Truncated: false) { EndOfDocument = true }, nothing);
        }
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(-1, 3)]
    [InlineData(int.MinValue, int.MaxValue)]
    [InlineData(5, 4)]
    [InlineData(1, SourceLines.MaxLines + 1)]
    [InlineData(1, int.MaxValue)]
    public async Task Hostile_ranges_are_refused_before_anything_is_read(int start, int end)
    {
        var (engine, connector) = await IndexAsync();
        await using var disposing = engine;
        connector.Reads = 0;
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            async () => await engine.ReadLinesAsync(Collection, SourceId, "book.md", new LineRange(start, end), cancellationToken: Ct));
        Assert.Equal(0, connector.Reads);
        Assert.NotNull(await engine.ReadLinesAsync(Collection, SourceId, "book.md", new LineRange(1, SourceLines.MaxLines), cancellationToken: Ct));
    }

    [Fact]
    public async Task Only_documents_of_the_index_are_read()
    {
        var (engine, connector) = await IndexAsync();
        await using var disposing = engine;
        // In the source, but not indexed: for example left out by an ignore rule after the last run.
        connector.Set("secret.md", () => SourceContent.FromText("password"));
        connector.Reads = 0;
        Assert.Null(await engine.ReadLinesAsync(Collection, SourceId, "secret.md", new LineRange(1, 1), cancellationToken: Ct));
        Assert.Null(await engine.ReadLinesAsync(Collection, SourceId, "missing.md", new LineRange(1, 1), cancellationToken: Ct));
        Assert.Equal(0, connector.Reads);
        await Assert.ThrowsAsync<ArgumentException>(
            async () => await engine.ReadLinesAsync(Collection, Guid.NewGuid(), "book.md", new LineRange(1, 1), cancellationToken: Ct));
        await Assert.ThrowsAsync<ArgumentException>(
            async () => await engine.ReadLinesAsync("other", SourceId, "book.md", new LineRange(1, 1), cancellationToken: Ct));
    }

    [Fact]
    public async Task A_large_document_is_read_only_up_to_the_last_asked_line()
    {
        var (engine, connector) = await IndexAsync();
        await using var disposing = engine;
        var content = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Range(1, 600_000).Select(line => $"line {line}\n")));
        var read = 0L;
        connector.Set("book.md", () => SourceContent.FromStream(new CountingStream(content, count => read += count)));
        var lines = await engine.ReadLinesAsync(Collection, SourceId, "book.md", new LineRange(10, 12), cancellationToken: Ct);
        Assert.Equal(new SourceLines("line 10\nline 11\nline 12", new LineRange(10, 12), Truncated: false), lines);
        // The buffer of the first look (1 MiB) and a little more, not the whole document.
        Assert.InRange(read, 1024 * 1024, 1024 * 1024 * 3 / 2);
        Assert.True(content.Length > 6 * 1024 * 1024);
    }

    [Fact]
    public async Task A_very_long_line_is_cut_and_marked()
    {
        var (engine, connector) = await IndexAsync();
        await using var disposing = engine;
        var line = new string('x', SourceLines.MaxCharacters + 10);
        connector.Set("book.md", () => SourceContent.FromText("first\n" + line + "\nlast\n"));
        var lines = await engine.ReadLinesAsync(Collection, SourceId, "book.md", new LineRange(1, 3), cancellationToken: Ct);
        Assert.True(lines!.Truncated);
        Assert.Equal(SourceLines.MaxCharacters, lines.Text.Length);
        Assert.Equal(new LineRange(1, 2), lines.Lines);
        Assert.StartsWith("first\nxxx", lines.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Content_that_is_no_text_any_more_is_refused()
    {
        var (engine, connector) = await IndexAsync();
        await using var disposing = engine;
        connector.Set("book.md", () => SourceContent.FromStream(new MemoryStream([0x50, 0x4B, 0x03, 0x04, 0, 0, 0, 0, 0x14, 0])));
        var refusal = await Assert.ThrowsAsync<SourceReadException>(
            async () => await engine.ReadLinesAsync(Collection, SourceId, "book.md", new LineRange(1, 1), cancellationToken: Ct));
        Assert.Equal(EngineMessageCodes.DocumentNotText, refusal.EngineMessage.Code);
        connector.Set("book.md", () => throw new IOException("the disk is gone"));
        var unreadable = await Assert.ThrowsAsync<SourceReadException>(
            async () => await engine.ReadLinesAsync(Collection, SourceId, "book.md", new LineRange(1, 1), cancellationToken: Ct));
        Assert.Equal(EngineMessageCodes.SourceDocumentUnreadable, unreadable.EngineMessage.Code);
    }

    [Fact]
    public async Task A_document_that_is_no_valid_utf8_is_read_as_the_index_reads_it()
    {
        // Windows-1252 bytes: as for the index, a small document that is not UTF-8 is read in the fallback encoding.
        var bytes = new byte[] { (byte)'a', (byte)'\n', 0xE4, (byte)'b', (byte)'\n' };
        var connector = new Connector();
        connector.Set("a.txt", () => SourceContent.FromStream(new MemoryStream(bytes)));
        var lines = await SourceLineReader.ReadAsync(connector, new SourceEntry("a.txt", null), new LineRange(2, 2), 1024, Ct);
        Assert.Equal("äb", lines.Text);
    }

    /// <summary>A source whose documents a test replaces at any time.</summary>
    private sealed class Connector : ISourceConnector
    {
        private readonly Dictionary<string, Func<SourceContent>> _documents = new(StringComparer.Ordinal);

        public string Id => "test";

        public int Reads { get; set; }

        public void Set(string key, Func<SourceContent> open) => _documents[key] = open;

        public ValueTask<SourceScan> ScanAsync(CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(new SourceScan([.. _documents.Keys.Order(StringComparer.Ordinal).Select(key => new SourceEntry(key, "1"))]));

        public ValueTask<SourceContent> ReadAsync(SourceEntry entry, CancellationToken cancellationToken = default)
        {
            Reads++;
            return ValueTask.FromResult(_documents[entry.Key]());
        }
    }

    /// <summary>Counts the bytes a reader takes. The asynchronous reads of a memory stream call these two.</summary>
    private sealed class CountingStream(byte[] content, Action<int> counted) : MemoryStream(content, writable: false)
    {
        public override int Read(byte[] buffer, int offset, int count) => Counted(base.Read(buffer, offset, count));

        public override int Read(Span<byte> buffer) => Counted(base.Read(buffer));

        private int Counted(int read)
        {
            counted(read);
            return read;
        }
    }
}
