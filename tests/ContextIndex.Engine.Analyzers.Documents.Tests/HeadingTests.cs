// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Text;
using ContextIndex.Engine.Indexing;
using ContextIndex.Engine.Storage;
using ContextIndex.Engine.Testing;
using ContextIndex.Engine.Text;

namespace ContextIndex.Engine.Analyzers.Documents.Tests;

/// <summary>Every heading of a document (<see cref="StoredDocument.Headings"/>) and <see cref="SectionSplit.OnEveryHeading"/>.</summary>
public sealed class HeadingTests
{
    private static readonly ChunkerOptions EveryHeading = new() { SectionSplit = SectionSplit.OnEveryHeading };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Indexed(StoredDocument Document, IReadOnlyList<StoredChunk> Chunks)
    {
        public IReadOnlyList<DocumentHeading> Headings => Document.Headings;
    }

    private static async Task<Dictionary<string, Indexed>> IndexAsync(
        ScriptedConnector connector, ChunkerOptions? chunking = null, bool analyzers = true, int? bufferBytes = null)
    {
        await using var store = new InMemoryStoreFactory().Create("main");
        var options = new EngineOptions();
        if (bufferBytes is { } bytes)
        {
            options = options with { Indexing = options.Indexing with { MaxBufferedBytes = bytes } };
        }
        var builder = EngineBuilder.Create(options).UseStore(store);
        if (analyzers)
        {
            builder.AddAnalyzers(DocumentAnalyzers.Default);
        }
        await using var engine = await builder.OpenAsync(Ct);
        engine.SetCollection(new CollectionSpec(
            "main", [ConnectorSource.Create(Guid.NewGuid(), connector) with { KeysArePaths = true, Chunking = chunking ?? ChunkerOptions.Default }]));
        Assert.Null((await engine.SyncAsync("main", cancellationToken: Ct)).Exception);
        var found = new Dictionary<string, Indexed>(StringComparer.Ordinal);
        foreach (var document in (await store.ListDocumentsAsync(new DocumentListQuery("main"), Ct)).Items)
        {
            found[document.Key] = new Indexed(document, await store.GetDocumentChunkPageAsync(document.Id, 0, 1000, Ct));
        }
        return found;
    }

    private static async Task<Indexed> IndexAsync(
        string key, string text, ChunkerOptions? chunking = null, bool analyzers = true, int? bufferBytes = null)
    {
        var connector = new ScriptedConnector();
        connector.SetBytes(key, Encoding.UTF8.GetBytes(text));
        return (await IndexAsync(connector, chunking, analyzers, bufferBytes))[key];
    }

    /// <summary>40 headings of three levels, each with one short sentence.</summary>
    private static (string Text, (int Level, string Title)[] Headings) Book()
    {
        var headings = Enumerable.Range(1, 40).Select(i => (Level: i % 10 == 1 ? 1 : i % 2 == 0 ? 2 : 3, Title: $"Part {i}")).ToArray();
        return (string.Concat(headings.Select((h, i) => $"{new string('#', h.Level)} {h.Title}\n\nSentence {i + 1}.\n\n")), headings);
    }

    private static void AssertPlaced(Indexed indexed)
    {
        Assert.Equal(Enumerable.Range(0, indexed.Headings.Count), indexed.Headings.Select(h => h.Order));
        Assert.All(indexed.Headings, heading =>
            Assert.Contains(heading.Title, indexed.Chunks.Single(c => c.Ordinal == heading.ChunkOrdinal).Text));
    }

    [Theory]
    [InlineData(true, false, null)]
    [InlineData(false, false, null)]
    [InlineData(true, true, null)]
    [InlineData(false, false, 64)]
    public async Task All_40_headings_of_a_markdown_document_are_listed(bool analyzers, bool everyHeading, int? bufferBytes)
    {
        var (text, expected) = Book();

        var indexed = await IndexAsync("book.md", text, everyHeading ? EveryHeading : null, analyzers, bufferBytes);

        Assert.Equal(expected, indexed.Headings.Select(h => (h.Level, h.Title)));
        AssertPlaced(indexed);
        // By size the headings share passages; the list does not depend on that.
        Assert.Equal(everyHeading, indexed.Chunks.Count == 40);
    }

    [Fact]
    public async Task The_headings_of_a_word_document_are_listed_with_the_level_of_their_style()
    {
        var body = string.Concat(Enumerable.Range(1, 40).Select(i =>
            OfficeFile.Paragraph($"Kapitel {i}", i % 2 == 1 ? "berschrift1" : "berschrift2") + OfficeFile.Paragraph($"Text {i}.")));
        var connector = new ScriptedConnector();
        connector.SetBytes("book.docx", OfficeFile.Word(body).ToBytes());

        var indexed = (await IndexAsync(connector))["book.docx"];

        Assert.Equal(
            Enumerable.Range(1, 40).Select(i => (Level: i % 2 == 1 ? 1 : 2, Title: $"Kapitel {i}")),
            indexed.Headings.Select(h => (h.Level, h.Title)));
        Assert.True(indexed.Chunks.Count < 40);
        AssertPlaced(indexed);
    }

    /// <summary>Without a styles part there is nothing to translate a style id into a level through, but Word's own built-in ids
    /// ("Heading1", "Title") already name the level themselves, the same way their display name would.</summary>
    [Fact]
    public async Task A_word_document_without_a_styles_part_still_finds_its_built_in_headings()
    {
        var body = OfficeFile.Paragraph("Book", "Title") + OfficeFile.Paragraph("Chapter 1", "Heading1") + OfficeFile.Paragraph("Text.")
            + OfficeFile.Paragraph("Section 1", "Heading2") + OfficeFile.Paragraph("More text.");
        var connector = new ScriptedConnector();
        connector.SetBytes("book.docx", OfficeFile.WordWithoutStyles(body).ToBytes());

        var indexed = (await IndexAsync(connector))["book.docx"];

        Assert.Equal(
            [(1, "Book"), (1, "Chapter 1"), (2, "Section 1")],
            indexed.Headings.Select(h => (h.Level, h.Title)));
    }

    [Fact]
    public async Task Underlined_headings_and_headings_in_html_are_listed()
    {
        var connector = new ScriptedConnector();
        connector.Set("a.md", "Title\n=====\n\ntext\n\n```\n# no heading\n```\n\nSub\n---\n\ntext\n");
        connector.Set("b.html", "<html><body><h1>One</h1><p>text</p><h3>Two</h3><p>text</p></body></html>");

        var indexed = await IndexAsync(connector);

        Assert.Equal([(1, "Title"), (2, "Sub")], indexed["a.md"].Headings.Select(h => (h.Level, h.Title)));
        Assert.Equal([(1, "One"), (3, "Two")], indexed["b.html"].Headings.Select(h => (h.Level, h.Title)));
    }

    [Theory]
    [InlineData("empty.md", "")]
    [InlineData("plain.md", "Only text.\n\nMore text.\n")]
    [InlineData("code.cs", "class A\n{\n    void B()\n    {\n    }\n}\n")]
    public async Task A_document_without_headings_lists_none(string key, string text)
    {
        var indexed = await IndexAsync(key, text, EveryHeading);

        Assert.Empty(indexed.Headings);
        Assert.DoesNotContain("engine.headings", indexed.Document.Attributes.Keys);
        Assert.Equal(text.Length == 0 ? 0 : 1, indexed.Chunks.Count);
    }

    [Fact]
    public async Task Ten_short_page_documents_give_ten_passages_each_with_its_own_page_only()
    {
        var connector = new ScriptedConnector();
        for (var page = 1; page <= 10; page++)
        {
            connector.Set($"book/page-{page:00}.md", $"# Page {page}\n\nWords of sheet{page} only.\n");
        }

        var indexed = await IndexAsync(connector, EveryHeading);

        Assert.Equal(10, indexed.Count);
        for (var page = 1; page <= 10; page++)
        {
            var chunk = Assert.Single(indexed[$"book/page-{page:00}.md"].Chunks);
            Assert.Equal($"# Page {page}\n\nWords of sheet{page} only.", chunk.Text.TrimEnd());
            Assert.Equal([$"Page {page}"], chunk.HeadingPath!);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Short_pages_of_one_document_stay_apart_only_when_asked(bool analyzers)
    {
        var text = string.Concat(Enumerable.Range(1, 10).Select(page => $"## Page {page}\n\nWords of sheet{page} only.\n\n"));

        var joined = await IndexAsync("book.md", text, null, analyzers);
        var split = await IndexAsync("book.md", text, EveryHeading, analyzers);

        Assert.True(joined.Chunks.Count < 10);
        Assert.Equal(10, split.Chunks.Count);
        Assert.All(split.Chunks.Select((chunk, i) => (chunk, Page: i + 1)), pair =>
        {
            Assert.Equal($"## Page {pair.Page}\n\nWords of sheet{pair.Page} only.", pair.chunk.Text.TrimEnd());
            Assert.Equal([$"Page {pair.Page}"], pair.chunk.HeadingPath!);
        });
    }

    [Fact]
    public async Task A_heading_directly_after_a_heading_keeps_its_own_passage()
    {
        var indexed = await IndexAsync("a.md", "\n\n# One\n## Two\n\n\n### Three\ntext\n", EveryHeading);

        Assert.Equal(["# One", "## Two", "### Three\ntext"], indexed.Chunks.Select(c => c.Text.Trim()));
        Assert.Equal(["One", "One > Two", "One > Two > Three"], indexed.Chunks.Select(c => string.Join(" > ", c.HeadingPath!)));
        Assert.Equal([0, 1, 2], indexed.Headings.Select(h => h.ChunkOrdinal));
        // The blank lines before the first heading go with it.
        Assert.Equal(1, indexed.Chunks[0].Lines!.Value.Start);
        Assert.Equal([3, 4, 7], indexed.Headings.Select(h => h.Line));
    }

    [Fact]
    public async Task A_heading_s_line_is_left_out_without_line_numbers()
    {
        var indexed = await IndexAsync("a.md", "# One\ntext\n", EveryHeading with { LineNumbers = false });

        Assert.Equal(0, Assert.Single(indexed.Headings).Line);
    }

    [Fact]
    public async Task A_long_section_is_cut_and_never_reaches_into_the_next()
    {
        var text = "intro\n\n# Long\n" + string.Concat(Enumerable.Repeat("a line of the long section\n", 400)) + "# Short\nend\n";

        var indexed = await IndexAsync("a.md", text, EveryHeading);

        Assert.Equal("intro", indexed.Chunks[0].Text.Trim());
        Assert.Null(indexed.Chunks[0].HeadingPath);
        Assert.True(indexed.Chunks.Count > 4);
        Assert.All(indexed.Chunks.Skip(1).SkipLast(1), chunk => Assert.Equal(["Long"], chunk.HeadingPath!));
        Assert.All(indexed.Chunks.SkipLast(1), chunk => Assert.DoesNotContain("# Short", chunk.Text));
        Assert.Equal("# Short\nend", indexed.Chunks[^1].Text.Trim());
        Assert.Equal([1, indexed.Chunks[^1].Ordinal], indexed.Headings.Select(h => h.ChunkOrdinal));
    }

    [Fact]
    public async Task A_heading_is_placed_right_when_the_passage_before_it_is_cut_at_the_maximum()
    {
        // The heading line is what makes the passage too large: it moves to the next one.
        var text = string.Concat(Enumerable.Repeat(new string('x', 99) + "\n", 4)) + "## " + new string('h', 150) + "\ntext\n";

        var indexed = await IndexAsync("a.md", text, new ChunkerOptions { TargetCharacters = 500, MaxCharacters = 500 }, analyzers: false);

        Assert.Equal(1, Assert.Single(indexed.Headings).ChunkOrdinal);
        AssertPlaced(indexed);
    }

    [Fact]
    public async Task A_source_that_opts_in_later_is_cut_again_and_gets_the_same_passages_as_a_new_one()
    {
        await using var store = new InMemoryStoreFactory().Create("main");
        await using var engine = await EngineBuilder.Create(new EngineOptions()).UseStore(store).OpenAsync(Ct);
        var connector = new ScriptedConnector();
        connector.Set("a.md", "## One\n\ntext\n\n## Two\n\ntext\n");
        var source = ConnectorSource.Create(Guid.NewGuid(), connector) with { KeysArePaths = true };

        async Task<int> SyncAsync(ChunkerOptions chunking)
        {
            engine.SetCollection(new CollectionSpec("main", [source with { Chunking = chunking }]));
            Assert.Null((await engine.SyncAsync("main", cancellationToken: Ct)).Exception);
            var document = Assert.Single((await store.ListDocumentsAsync(new DocumentListQuery("main"), Ct)).Items);
            Assert.Equal(["One", "Two"], document.Headings.Select(h => h.Title));
            return document.ChunkCount;
        }

        Assert.Equal(1, await SyncAsync(ChunkerOptions.Default));
        Assert.Equal(2, await SyncAsync(EveryHeading));
        Assert.Equal(1, await SyncAsync(ChunkerOptions.Default));
    }

    [Fact]
    public void TextChunker_cuts_at_every_heading_when_asked()
    {
        var headings = new TextHeading[] { new(1, 3, "A"), new(3, 3, "B") };

        Assert.Single(TextChunker.Chunk("A\nx\nB\ny\n", headings));
        Assert.Equal(["A\nx", "B\ny"], TextChunker.Chunk("A\nx\nB\ny\n", headings, EveryHeading).Select(c => c.Text));
    }
}
