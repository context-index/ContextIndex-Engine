// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Buffers.Binary;
using System.Text;
using ContextIndex.Engine.Analysis;
using ContextIndex.Engine.Sources;
using ContextIndex.Engine.Testing;

namespace ContextIndex.Engine.Analyzers.Documents.Tests;

/// <summary>
/// Broken and hostile Office, HTML and Markdown files, read directly and not through an index run: every one is read or ends in a
/// <see cref="SourceReadException"/> with a code, in bounded time and memory.
/// </summary>
[Collection(nameof(Robustness))]
public sealed class DocumentRobustnessTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(60);

    private static Task<AnalyzedDocument> ReadAsync(string kind, byte[] bytes, CancellationToken cancellationToken, DocumentAnalyzerOptions? options = null) =>
        ReadAsync(kind, new MemoryStream(bytes), cancellationToken, options);

    private static async Task<AnalyzedDocument> ReadAsync(string kind, Stream stream, CancellationToken cancellationToken, DocumentAnalyzerOptions? options = null)
    {
        var analyzer = DocumentAnalyzers.Create(options).Single(a => a.Formats.Any(format => format.Kind == kind));
        await using var content = SourceContent.FromStream(stream);
        return await analyzer.AnalyzeAsync(kind, content, cancellationToken);
    }

    private static bool IsRefusal(Exception exception) => exception is SourceReadException refusal
        && refusal.ErrorCode() is EngineMessageCodes.DocumentDamaged or EngineMessageCodes.DocumentTooComplex or EngineMessageCodes.DocumentEncrypted;

    private static byte[] Valid(string kind) => kind switch
    {
        "docx" => OfficeFile.Word(OfficeFile.Paragraph("Hello", "berschrift1") + OfficeFile.Paragraph("World")).Title("T").ToBytes(),
        "xlsx" => OfficeFile.Excel(["<t>a</t>"], ("S", "<row><c t=\"s\"><v>0</v></c><c><v>1</v></c></row>")).Title("T").ToBytes(),
        "pptx" => OfficeFile.PowerPoint(OfficeFile.Shape("title", "Hello"), OfficeFile.Shape(null, "World")).ToBytes(),
        "html" => "<!doctype html><html><head><meta charset=windows-1252><title>T</title></head><body><h1>A</h1><p>b &amp; c</p></body></html>"u8.ToArray(),
        _ => "---\ntitle: T\n---\n# A\n\n```\ncode\n```\n\nUnder\n=====\n\n- item\n"u8.ToArray(),
    };

    [Theory]
    [InlineData("docx")]
    [InlineData("xlsx")]
    [InlineData("pptx")]
    [InlineData("html")]
    [InlineData("markdown")]
    public Task Damaged_files_are_read_or_refused_with_a_code(string kind) => HostileInput.ReadAllAsync(
        $"documents {kind}, damaged", HostileInput.Damaged(Valid(kind), HostileInput.Rounds(400)), (bytes, token) => ReadAsync(kind, bytes, token), IsRefusal,
        Limit);

    /// <summary>Damage inside the XML, not only in the archive around it.</summary>
    [Fact]
    public Task Damaged_parts_are_read_or_refused_with_a_code()
    {
        var part = Encoding.UTF8.GetBytes(
            "<w:document xmlns:w=\"w\"><w:body><w:tbl><w:tr><w:tc><w:p><w:r><w:t>a&#x41;&amp;</w:t></w:r></w:p></w:tc></w:tr></w:tbl></w:body></w:document>");
        return HostileInput.ReadAllAsync(
            "documents docx, damaged XML",
            HostileInput.Damaged(part, HostileInput.Rounds(400)).Select(
                input => (input.Name, OfficeFile.Word("").Part("word/document.xml", stream => stream.Write(input.Bytes)).ToBytes())),
            (bytes, token) => ReadAsync("docx", bytes, token), IsRefusal, Limit);
    }

    [Fact]
    public Task An_archive_that_lies_about_its_entries_is_refused_with_a_code()
    {
        // Fields of an entry in the directory: flags, method, packed size, unpacked size, offset.
        var fields = new (string Name, int Offset, uint Value)[]
        {
            ("a password", 8, 1), ("an unknown method", 10, 99), ("a huge packed size", 20, 0xFFFFFFF0), ("a huge unpacked size", 24, 0xFFFFFFF0),
            ("a size of ZIP64", 24, uint.MaxValue), ("an offset outside", 42, 0xFFFFFFF0), ("no size", 24, 0),
        };
        var inputs = fields.Select(field =>
        {
            var bytes = Valid("docx");
            var entry = bytes.AsSpan().LastIndexOf("word/document.xml"u8) - 46;
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(entry + field.Offset), field.Value);
            return (field.Name, bytes);
        });
        return HostileInput.ReadAllAsync("documents docx, lying directory", inputs, (bytes, token) => ReadAsync("docx", bytes, token), IsRefusal, Limit);
    }

    [Fact]
    public async Task Names_that_lead_out_of_the_archive_reach_no_file()
    {
        var folder = Directory.CreateTempSubdirectory("contextindex-engine-robust-").FullName;
        try
        {
            var outside = Path.Combine(folder, "outside.xml");
            await File.WriteAllTextAsync(outside, "<w:document xmlns:w=\"w\"><w:body><w:p><w:r><w:t>secret</w:t></w:r></w:p></w:body></w:document>");
            foreach (var target in new[] { "../../../../../../outside.xml", outside, outside.Replace('\\', '/'), "file:///" + outside.Replace('\\', '/'), "/etc/passwd", "\\\\server\\share\\x.xml" })
            {
                var file = OfficeFile.Word(OfficeFile.Paragraph("text")).Part(target, "<x/>")
                    .Relationships("_rels/.rels", ("r1", "officeDocument", target));
                var result = await HostileInput.MeasureAsync("documents docx, path outside the archive", async token =>
                    Assert.DoesNotContain("secret", (await ReadAsync("docx", file.ToBytes(), token)).Text, StringComparison.Ordinal), Limit);
                Assert.True(result.Failure is null || IsRefusal(result.Failure), result.Failure?.ToString());
            }
            Assert.Equal([outside], Directory.GetFileSystemEntries(folder));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>Parts that name themselves or each other.</summary>
    [Fact]
    public Task Circular_references_end() => HostileInput.ReadAllAsync(
        "documents, circular references",
        [
            ("docx", OfficeFile.Word(OfficeFile.Paragraph("a")).Relationships(
                "word/_rels/document.xml.rels", ("r1", "styles", "document.xml"), ("r2", "footnotes", "document.xml"), ("r3", "header", "document.xml")).ToBytes()),
            ("docx", OfficeFile.Word("").Part("word/styles.xml", "<w:styles xmlns:w=\"w\"><w:style w:styleId=\"a\"><w:basedOn w:val=\"b\"/></w:style>"
                + "<w:style w:styleId=\"b\"><w:basedOn w:val=\"a\"/></w:style></w:styles>")
                .Part("word/document.xml", "<w:document xmlns:w=\"w\"><w:body>" + OfficeFile.Paragraph("x", "a") + "</w:body></w:document>").ToBytes()),
            ("xlsx", OfficeFile.Excel([], ("S", "<row><c><v>1</v></c></row>")).Relationships(
                "xl/_rels/workbook.xml.rels", ("strings", "sharedStrings", "workbook.xml"), ("s0", "worksheet", "workbook.xml")).ToBytes()),
            ("pptx", OfficeFile.PowerPoint("").Relationships(
                "ppt/_rels/presentation.xml.rels", ("rId1", "slide", "presentation.xml"), ("rId2", "slide", "presentation.xml")).ToBytes()),
        ],
        (bytes, token) => Task.WhenAll(new[] { "docx", "xlsx", "pptx" }.Select(async kind =>
        {
            try
            {
                await ReadAsync(kind, bytes, token);
            }
            catch (SourceReadException refusal) when (IsRefusal(refusal))
            {
            }
        })),
        IsRefusal, Limit);

    /// <summary>HTML pages of one piece again and again, close to the sizes the analyzer accepts.</summary>
    [Theory]
    [InlineData("<div>")]
    [InlineData("<a b=c ")]
    [InlineData("<b a1 a2 a3 a4 a5>")]
    [InlineData(" x")]
    [InlineData("&")]
    [InlineData("&aaaaaaaaaa")]
    [InlineData("&#x41;")]
    [InlineData("&#xFFFFFFFFFF;")]
    [InlineData("<!--")]
    [InlineData("<!doctype ")]
    [InlineData("<![CDATA[")]
    [InlineData("<svg><![CDATA[")]
    [InlineData("<script><!--<script>")]
    [InlineData("<textarea>")]
    [InlineData("<title>")]
    [InlineData("<pre>\n")]
    [InlineData("<h1></h1>")]
    [InlineData("<table><tr><td>")]
    [InlineData("</p><")]
    [InlineData("\0")]
    [InlineData("\uFFFF")]
    public async Task Large_html_of_any_shape_costs_linear_time(string piece)
    {
        var bytes = Encoding.UTF8.GetBytes("<p>start" + HostileInput.Repeat(piece, 7_000_000));
        var result = await HostileInput.MeasureAsync($"documents html, 7 MB of '{Show(piece)}'", token => ReadAsync("html", bytes, token), Limit);
        Assert.True(result.Failure is null || IsRefusal(result.Failure), result.Failure?.ToString());
        Assert.InRange(result.PeakGrowthBytes, long.MinValue, 1L << 30);
    }

    /// <summary>One attribute name, value, tag name or comment as long as the file.</summary>
    [Theory]
    [InlineData("<a ", "b1 ")]
    [InlineData("<a b=\"", "x")]
    [InlineData("<", "x")]
    [InlineData("<a ", "x")]
    [InlineData("<!--", "-")]
    [InlineData("&", "x")]
    [InlineData("&#", "1")]
    [InlineData("<meta ", "charset ")]
    public async Task One_endless_token_of_html_costs_linear_time(string start, string piece)
    {
        var bytes = Encoding.UTF8.GetBytes(start + HostileInput.Repeat(piece, 7_000_000));
        var result = await HostileInput.MeasureAsync($"documents html, '{start}' and 7 MB of '{piece}'", token => ReadAsync("html", bytes, token), Limit);
        Assert.True(result.Failure is null || IsRefusal(result.Failure), result.Failure?.ToString());
    }

    /// <summary>Every attribute has another name, so that a check for repeated names finds none.</summary>
    [Fact]
    public async Task Countless_attributes_of_html_cost_linear_time()
    {
        var html = new StringBuilder("<a");
        for (var i = 0; html.Length < 4_000_000; i++)
        {
            html.Append(" a").Append(i);
        }
        var bytes = Encoding.UTF8.GetBytes(html.Append('>').ToString());
        var result = await HostileInput.MeasureAsync("documents html, 4 MB of attributes with different names", token => ReadAsync("html", bytes, token), Limit);
        Assert.True(result.Failure is null || IsRefusal(result.Failure), result.Failure?.ToString());
    }

    [Theory]
    [InlineData("> ")]
    [InlineData("- ")]
    [InlineData("[")]
    [InlineData("`")]
    [InlineData("```\n")]
    [InlineData("#")]
    [InlineData("a\n=\n")]
    [InlineData("\n")]
    [InlineData("x")]
    public async Task Large_markdown_of_any_shape_costs_linear_time(string piece)
    {
        var bytes = Encoding.UTF8.GetBytes(HostileInput.Repeat(piece, 8_000_000));
        var result = await HostileInput.MeasureAsync($"documents markdown, 8 MB of '{Show(piece)}'", token => ReadAsync("markdown", bytes, token), Limit);
        Assert.Null(result.Failure);
    }

    /// <summary>Packed to a thousandth: the limit for the unpacked parts ends it, and the memory does not grow with the claim.</summary>
    [Theory]
    [InlineData("<w:p><w:r><w:t>x</w:t></w:r></w:p>")]
    [InlineData("<w:p/>")]
    [InlineData("<!-- x -->")]
    [InlineData(" ")]
    public async Task A_zip_bomb_stops_at_the_default_limits(string piece)
    {
        var block = Encoding.UTF8.GetBytes(HostileInput.Repeat(piece, 1 << 20));
        var bomb = OfficeFile.Word("").Part("word/document.xml", stream =>
        {
            stream.Write("<w:document xmlns:w=\"w\"><w:body>"u8);
            for (var i = 0; i < 1500; i++)
            {
                stream.Write(block);
            }
        }).ToBytes();
        var result = await HostileInput.MeasureAsync(
            $"documents docx, {bomb.Length >> 10} KB that unpack to 1.5 GB of '{piece}'", token => ReadAsync("docx", bomb, token), Limit);
        Assert.Equal(EngineMessageCodes.DocumentTooComplex, Assert.IsType<SourceReadException>(result.Failure).ErrorCode());
        Assert.InRange(result.PeakGrowthBytes, long.MinValue, 600L << 20);
    }

    /// <summary>
    /// The time limit of a run only works when the analyzer notices it. The input itself cancels the read, at a fixed byte and not after
    /// a time, so the speed of the machine does not matter: a read that goes on to its normal end fails, and <see cref="Limit"/> only ends
    /// one that hangs.
    /// </summary>
    [Theory]
    [InlineData("html")]
    [InlineData("markdown")]
    [InlineData("docx")]
    public async Task A_running_read_notices_its_cancellation(string kind)
    {
        var bytes = kind switch
        {
            "html" => Encoding.UTF8.GetBytes(HostileInput.Repeat("<p>a</p>", 4_000_000)),
            "markdown" => Encoding.UTF8.GetBytes(HostileInput.Repeat("a\n", 1_000_000)),
            // Different texts, so that the packed part is much longer than what is read at once from the middle or the end of the file.
            _ => OfficeFile.Word(string.Concat(Enumerable.Range(0, 300_000).Select(i => OfficeFile.Paragraph($"{i * 7919L % 1_000_003}")))).ToBytes(),
        };
        var noticed = false;
        var result = await HostileInput.MeasureAsync($"documents {kind}, cancelled in the middle of the input", async token =>
        {
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
            try
            {
                await ReadAsync(kind, new CancellingStream(bytes, bytes.Length / 2, cancellation), cancellation.Token);
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                noticed = true;
            }
            Assert.True(cancellation.IsCancellationRequested, "The middle of the input was never read.");
        }, Limit);
        Assert.Null(result.Failure);
        Assert.True(noticed, "The read went on to its normal end after the cancellation.");
    }

    /// <summary>Cancels when the byte at a position is read.</summary>
    private sealed class CancellingStream(byte[] bytes, long position, CancellationTokenSource cancellation) : MemoryStream(bytes, writable: false)
    {
        public override int Read(byte[] buffer, int offset, int count)
        {
            var start = Position;
            var read = base.Read(buffer, offset, count);
            if (start <= position && position < start + read)
            {
                cancellation.Cancel();
            }
            return read;
        }
    }

    private static string Show(string piece) => piece.Replace("\0", "NUL", StringComparison.Ordinal).Replace("\n", "\\n", StringComparison.Ordinal);
}
