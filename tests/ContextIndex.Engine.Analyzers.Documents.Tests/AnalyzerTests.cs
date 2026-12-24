// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Text;
using ContextIndex.Engine.Analysis;
using ContextIndex.Engine.Facts;
using ContextIndex.Engine.Sources;

namespace ContextIndex.Engine.Analyzers.Documents.Tests;

/// <summary>The text and structure each analyzer finds.</summary>
public sealed class AnalyzerTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    internal static async Task<AnalyzedDocument> AnalyzeAsync(string kind, byte[] bytes, DocumentAnalyzerOptions? options = null)
    {
        var analyzer = DocumentAnalyzers.Create(options).Single(a => a.Formats.Any(format => format.Kind == kind));
        await using var content = SourceContent.FromStream(new MemoryStream(bytes));
        return await analyzer.AnalyzeAsync(kind, content, Ct);
    }

    private static Task<AnalyzedDocument> AnalyzeAsync(string kind, string text) => AnalyzeAsync(kind, Encoding.UTF8.GetBytes(text));

    /// <summary>The headings as "line:level:title".</summary>
    private static string[] Headings(AnalyzedDocument document)
    {
        var lines = document.Text.Split('\n');
        Assert.All(document.Headings, heading => Assert.InRange(heading.Line, 1, lines.Length));
        return [.. document.Headings.Select(heading => $"{heading.Line}:{heading.Level}:{heading.Title}")];
    }

    [Fact]
    public async Task Word_paragraphs_headings_and_tables_keep_their_order()
    {
        static string Row(params string[] cells) =>
            $"<w:tr>{string.Concat(cells.Select(cell => $"<w:tc><w:tcPr/>{OfficeFile.Paragraph(cell)}</w:tc>"))}</w:tr>";
        var file = OfficeFile.Word(
            OfficeFile.Paragraph("Handbook", "Titel")
            + OfficeFile.Paragraph("كَتَبَ الولدُ \U0001F600 &amp; &lt;b&gt;")
            + OfficeFile.Paragraph("Setup", "berschrift1")
            + OfficeFile.Paragraph("Company", "Firma")
            + $"<w:tbl>{Row("Name", "Size")}{Row("", "")}{Row("a", "")}{Row("", "2")}</w:tbl>"
            + OfficeFile.Paragraph("Circular style", "Kreis")
            + "<w:p><w:pPr><w:outlineLvl w:val=\"0\"/></w:pPr><w:r><w:t>Outline</w:t></w:r></w:p>"
            + "<w:p><w:pPr><w:pStyle w:val=\"berschrift1\"/><w:outlineLvl w:val=\"9\"/></w:pPr><w:r><w:t>Body text</w:t></w:r></w:p>");
        var document = await AnalyzeAsync("docx", file.ToBytes());
        Assert.Equal(
            "Handbook\n\nكَتَبَ الولدُ \U0001F600 & <b>\n\nSetup\n\nCompany\n\nName | Size\na | \n | 2\n\nCircular style\n\nOutline\n\nBody text".Replace("a | \n", "a |\n"),
            document.Text);
        Assert.Equal(["1:1:Handbook", "5:1:Setup", "7:2:Company", "15:1:Outline"], Headings(document));
        Assert.Equal("Handbook", document.Title);
        Assert.False(document.HasSourceLines);
        Assert.Equal("From the properties", (await AnalyzeAsync("docm", file.Title(" From the\n properties ").ToBytes())).Title);
    }

    /// <summary>The numbered sections of <see cref="SectionFactExtractor"/> in what the analyzers find.</summary>
    [Fact]
    public async Task Numbered_headings_of_Markdown_and_Word_become_sections()
    {
        static async Task<string[]> SectionsAsync(string kind, AnalyzedDocument document) =>
        [
            .. (await new SectionFactExtractor().ExtractAsync(
                new FactDocument("c", Guid.Empty, "a", kind, document.Text) { Headings = document.Headings }, Ct))
                .Select(fact => $"{fact.Key}|{fact.Name}|{fact.Parent}|{fact.Lines}"),
        ];
        var markdown = await AnalyzeAsync("markdown", "# Contract\n\n## 4. Payment\n\nText\n\n### 4.2 Due date\n\nThirty days.\n\n## § 12 End\n");
        var expected = new LineRange(3, 10);
        Assert.Equal([$"4|Payment||{expected}", $"4.2|Due date|4|{new LineRange(7, 10)}", $"§ 12|End||{new LineRange(11, 11)}"],
            await SectionsAsync("markdown", markdown));
        var word = OfficeFile.Word(
            OfficeFile.Paragraph("4 Payment", "berschrift1") + OfficeFile.Paragraph("Text") + OfficeFile.Paragraph("4.2 Due date", "Firma"));
        Assert.Equal([$"4|Payment||{new LineRange(1, 5)}", $"4.2|Due date|4|{new LineRange(5, 5)}"],
            await SectionsAsync("docx", await AnalyzeAsync("docx", word.ToBytes())));
    }

    [Fact]
    public async Task Word_text_is_what_the_reader_sees_and_only_once()
    {
        var file = OfficeFile.Word(
            "<w:p><w:pPr><w:tabs><w:tab w:val=\"left\"/></w:tabs><w:pPrChange><w:pPr><w:pStyle w:val=\"berschrift1\"/></w:pPr></w:pPrChange></w:pPr>"
            + "<w:r><w:t>A</w:t><w:tab/><w:t>B</w:t><w:br/><w:t>C</w:t><w:noBreakHyphen/><w:t>D</w:t></w:r>"
            + "<w:del><w:r><w:delText>deleted</w:delText></w:r></w:del><w:moveFrom><w:r><w:t>moved away</w:t></w:r></w:moveFrom>"
            + "<w:r><w:instrText>PAGEREF x</w:instrText></w:r><w:ins><w:r><w:t> inserted</w:t></w:r></w:ins></w:p>"
            + "<w:p><w:r><w:t>outside</w:t><mc:AlternateContent><mc:Choice><w:txbxContent>" + OfficeFile.Paragraph("in the box")
            + "</w:txbxContent></mc:Choice><mc:Fallback>" + OfficeFile.Paragraph("in the box") + "</mc:Fallback></mc:AlternateContent></w:r></w:p>"
            + "<w:tbl><w:tr><w:tc>" + OfficeFile.Paragraph("outer")
            + "<w:tbl><w:tr><w:tc>" + OfficeFile.Paragraph("inner 1") + "</w:tc><w:tc>" + OfficeFile.Paragraph("inner 2")
            + "</w:tc></w:tr></w:tbl></w:tc><w:tc>" + OfficeFile.Paragraph("next") + "</w:tc></w:tr></w:tbl>");
        var document = await AnalyzeAsync("docx", file.ToBytes());
        Assert.Equal("A\tB\nC-D inserted\n\nin the box\n\noutside\n\nouter inner 1 inner 2 | next", document.Text);
        Assert.Empty(document.Headings);
    }

    [Fact]
    public async Task Word_footnotes_follow_the_paragraph_or_table_that_refers_to_them()
    {
        static string Reference(string id) => $"<w:r><w:footnoteReference w:id=\"{id}\"/></w:r>";
        static string Note(string id, string paragraphs, string type = "") => $"<w:footnote w:id=\"{id}\"{type}>{paragraphs}</w:footnote>";
        var file = OfficeFile.Word(
                $"<w:p><w:r><w:t>First</w:t></w:r>{Reference("2")}<w:r><w:t> sentence.</w:t></w:r>{Reference("3")}</w:p>"
                + $"<w:tbl><w:tr><w:tc><w:p><w:r><w:t>cell</w:t></w:r>{Reference("4")}</w:p></w:tc><w:tc>{OfficeFile.Paragraph("next")}</w:tc></w:tr></w:tbl>"
                + $"<w:p><w:r><w:t>Again</w:t></w:r>{Reference("2")}{Reference("99")}{Reference("0")}</w:p>")
            .Relationships(
                "word/_rels/document.xml.rels", ("r1", "styles", "styles.xml"), ("r2", "footnotes", "footnotes.xml"), ("r3", "comments", "comments.xml"))
            .Part("word/comments.xml", $"<w:comments xmlns:w=\"w\"><w:comment w:id=\"2\">{OfficeFile.Paragraph("internal")}</w:comment></w:comments>")
            .Part("word/footnotes.xml", "<w:footnotes xmlns:w=\"w\">"
                + Note("0", OfficeFile.Paragraph("line"), " w:type=\"separator\"")
                + Note("2", "<w:p><w:r><w:footnoteRef/></w:r><w:r><w:t> كتاب</w:t></w:r><w:del><w:r><w:t>deleted</w:t></w:r></w:del></w:p>" + OfficeFile.Paragraph("page 7"))
                + Note("3", OfficeFile.Paragraph("Third"))
                + Note("4", OfficeFile.Paragraph("of the cell"))
                + Note("5", OfficeFile.Paragraph("nobody refers to it"))
                + "</w:footnotes>");
        var document = await AnalyzeAsync("docx", file.ToBytes());
        Assert.Equal("First sentence.\n\n كتاب\n\npage 7\n\nThird\n\ncell | next\n\nof the cell\n\nAgain", document.Text);

        // Together they may not be longer than a document either.
        var notes = string.Concat(Enumerable.Range(0, 5).Select(i => Note($"{i}", OfficeFile.Paragraph(new string('x', 300)))));
        file.Part("word/footnotes.xml", $"<w:footnotes xmlns:w=\"w\">{notes}</w:footnotes>");
        var refusal = await Assert.ThrowsAsync<SourceReadException>(
            () => AnalyzeAsync("docx", file.ToBytes(), new DocumentAnalyzerOptions { MaxTextCharacters = 1000 }));
        Assert.Equal(EngineMessageCodes.DocumentTooComplex, refusal.ErrorCode());
    }

    [Fact]
    public async Task Slides_are_pages_with_title_text_tables_and_notes()
    {
        const string Table = "<p:graphicFrame><a:tbl><a:tr><a:tc><a:txBody><a:p><a:r><a:t>x</a:t></a:r></a:p></a:txBody></a:tc>"
            + "<a:tc><a:txBody><a:p><a:r><a:t>y</a:t></a:r></a:p></a:txBody></a:tc></a:tr></a:tbl></p:graphicFrame>";
        var file = OfficeFile.PowerPoint(
                OfficeFile.Shape("body", "First point", "Second point") + OfficeFile.Shape("ctrTitle", "Welcome", "all"),
                "",
                OfficeFile.Shape(null, "No title here") + Table)
            .Relationships("ppt/slides/_rels/slide1.xml.rels", ("n", "notesSlide", "../notesSlides/notesSlide1.xml"))
            .Part("ppt/notesSlides/notesSlide1.xml", OfficeFile.Slide(OfficeFile.Shape("body", "Say hello") + OfficeFile.Shape("sldNum", "1")));
        var document = await AnalyzeAsync("pptx", file.ToBytes());
        Assert.Equal("Welcome all\n\nFirst point\nSecond point\n\nSay hello\n\nNo title here\nx | y", document.Text);
        Assert.Equal(["1:1:Welcome all"], Headings(document));
        Assert.Equal([(1, 1), (8, 3)], document.Pages.Select(page => (page.Line, page.Number)));
        Assert.Equal("Welcome all", document.Title);
    }

    [Fact]
    public async Task Sheets_are_sections_and_rows_are_lines()
    {
        var file = OfficeFile.Excel(
            ["<t>Name</t>", "<r><t>Rich </t></r><r><t>text</t></r><rPh><t>phonetic</t></rPh>"],
            ("Prices", "<row><c t=\"s\"><v>0</v></c><c t=\"s\"><v>1</v></c></row><row><c/><c><v>12.5</v></c></row><row/>"
                + "<row><c t=\"b\"><v>1</v></c><c t=\"inlineStr\"><is><t>inline</t></is></c><c t=\"str\"><f>A1</f><v>result</v></c></row>"
                + "<row><c t=\"s\"><v>99</v></c><c t=\"s\"><v>-1</v></c></row>"),
            ("Empty", ""),
            ("أسعار", "<row><c><v>7</v></c></row>"));
        var document = await AnalyzeAsync("xlsx", file.ToBytes());
        Assert.Equal("Prices\n\nName | Rich text\n12.5\nTRUE | inline | result\n\nEmpty\n\nأسعار\n\n7", document.Text);
        Assert.Equal(["1:1:Prices", "7:1:Empty", "9:1:أسعار"], Headings(document));
        Assert.Null(document.Title);
        Assert.Equal("Price list", (await AnalyzeAsync("xlsx", file.Title("Price list").ToBytes())).Title);
    }

    [Fact]
    public async Task Html_gives_the_visible_text_with_headings_lists_and_tables()
    {
        var document = await AnalyzeAsync("html", """
            <!DOCTYPE html><html><head><title> The
             page </title><style>p { color: red }</style><script>if (a < b) document.write("<p>no</p>");</script></head>
            <body><nav><a href="x">Home</a></nav><h1>Main <em>title</em></h1>
            <p>Caf&eacute; &amp;   tea<br>second &#x1F600; line<!-- hidden --></p>unclosed<p>next
            <noscript><p>no script</p></noscript>
            <ul><li>one<li><p>two</p></ul>
            <h3>Table</h3><table><tr><th>Name</th><th>Size</th></tr><tr><td><p>a</p></td><td></td></tr><tr><td></td><td></td></tr></table>
            <svg><title>picture</title></svg>
            <pre>  keep
                this</pre><textarea>typed <b></textarea></body></html>
            """);
        Assert.Equal(
            "Home\n\nMain title\n\nCafé & tea\nsecond \U0001F600 line\n\nunclosed\n\nnext\n\none\ntwo\n\nTable\n\nName | Size\na |\n\n  keep\n    this\n\ntyped <b>",
            document.Text);
        Assert.Equal(["3:1:Main title", "15:3:Table"], Headings(document));
        Assert.Equal("The page", document.Title);
    }

    [Theory]
    [InlineData("windows-1256", "<meta charset=windows-1256>")]
    [InlineData("windows-1254", "<meta http-equiv=\"Content-Type\" content=\"text/html; charset=windows-1254\">")]
    [InlineData("utf-8", "<meta charset=\"windows-1256\">")]
    [InlineData("windows-1252", "<meta charset=\"no-such-encoding\">")]
    public async Task Html_is_read_in_the_encoding_it_names_unless_it_is_utf8(string encoding, string meta)
    {
        var word = encoding switch { "windows-1256" or "utf-8" => "كتب", "windows-1254" => "ışık", _ => "Café" };
        var bytes = (CodePagesEncodingProvider.Instance.GetEncoding(encoding) ?? Encoding.UTF8).GetBytes($"<html>{meta}<p>{word}</p>");
        Assert.Equal(word, (await AnalyzeAsync("html", bytes)).Text);
    }

    [Fact]
    public async Task Markdown_keeps_its_text_and_finds_every_kind_of_heading()
    {
        const string Text = "---\r\ntitle: \"The guide\"\r\n# not a heading\r\n---\r\n# C#\r\ntext\r\n\r\nUnder *line*\r\n===\r\nSecond\r\n---\r\n\r\n"
            + "## Closed ##\n```\n# code\n~~~\n```\n- item\n---\n| a |\n|---|\ntwo lines\nof text\n---\n#hashtag\n    # indented\n#\n";
        var document = await AnalyzeAsync("markdown", Text);
        Assert.Equal(Text, document.Text);
        Assert.True(document.HasSourceLines);
        Assert.Equal("The guide", document.Title);
        Assert.Equal(["5:1:C#", "8:1:Under *line*", "10:2:Second", "13:2:Closed"], Headings(document));

        Assert.Equal("One", (await AnalyzeAsync("markdown", "---\nno end\n\n## Zero\n# One")).Title);
        Assert.Empty((await AnalyzeAsync("markdown", "")).Headings);
    }
}
