// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;
using ContextIndex.Engine.Analysis;
using ContextIndex.Engine.Sources;

namespace ContextIndex.Engine.Analyzers.Documents.Tests;

/// <summary>
/// Damaged and hostile files: every one ends in an error of its own document, soon and without much memory. A stack
/// overflow would end the test process.
/// </summary>
public sealed class HostileDocumentTests
{
    private const string WordStart = "<w:document xmlns:w=\"w\"><w:body>";

    private static readonly byte[] Compound = [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1, 0, 0, 0, 0];

    private static async Task<SourceReadException> RefusedAsync(string kind, byte[] bytes, string code, string? limit = null, DocumentAnalyzerOptions? options = null)
    {
        var exception = await Assert.ThrowsAsync<SourceReadException>(() => AnalyzerTests.AnalyzeAsync(kind, bytes, options));
        Assert.Equal(code, exception.ErrorCode());
        Assert.Equal(kind, exception.EngineMessage.Args["Format"]);
        Assert.DoesNotContain("{", exception.Message, StringComparison.Ordinal);
        if (limit is not null)
        {
            Assert.Equal(limit, exception.EngineMessage.Args["Limit"]);
        }
        return exception;
    }

    private static void Repeat(Stream stream, string text, long characters)
    {
        var block = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat(text, Math.Max(1, 100_000 / text.Length))));
        for (long written = 0; written < characters; written += block.Length)
        {
            stream.Write(block);
        }
    }

    private static byte[] WordWith(Action<Stream> body) => OfficeFile.Word("").Part("word/document.xml", stream =>
    {
        stream.Write(Encoding.UTF8.GetBytes(WordStart));
        body(stream);
    }).ToBytes();

    [Theory]
    [InlineData("docx")]
    [InlineData("pptx")]
    [InlineData("xlsx")]
    public async Task A_file_that_is_no_office_file_or_has_a_password_is_refused(string kind)
    {
        await RefusedAsync(kind, [], EngineMessageCodes.DocumentDamaged);
        await RefusedAsync(kind, "just text"u8.ToArray(), EngineMessageCodes.DocumentDamaged);
        await RefusedAsync(kind, "PK\u0003\u0004 and no directory"u8.ToArray(), EngineMessageCodes.DocumentDamaged);
        await RefusedAsync(kind, Compound, EngineMessageCodes.DocumentEncrypted);
        await RefusedAsync(kind, new OfficeFile().Part("readme.txt", "a zip file").ToBytes(), EngineMessageCodes.DocumentDamaged);
        var other = kind == "docx" ? OfficeFile.PowerPoint("") : OfficeFile.Word("");
        await RefusedAsync(kind, other.ToBytes(), EngineMessageCodes.DocumentDamaged);
    }

    [Fact]
    public async Task Every_cut_and_every_wrong_byte_fails_or_reads_but_never_hangs_or_crashes()
    {
        byte[][] files =
        [
            OfficeFile.Word(OfficeFile.Paragraph("Hello", "berschrift1")).Title("T").ToBytes(),
            OfficeFile.Excel(["<t>a</t>"], ("S", "<row><c t=\"s\"><v>0</v></c></row>")).ToBytes(),
            OfficeFile.PowerPoint(OfficeFile.Shape("title", "Hello")).ToBytes(),
        ];
        string[] kinds = ["docx", "xlsx", "pptx"];
        var random = new Random(7);
        for (var i = 0; i < files.Length; i++)
        {
            for (var round = 0; round < 400; round++)
            {
                var bytes = round % 4 == 0 ? files[i][..random.Next(files[i].Length)] : [.. files[i]];
                for (var change = 0; change < round % 4; change++)
                {
                    bytes[random.Next(bytes.Length)] = (byte)random.Next(256);
                }
                try
                {
                    await AnalyzerTests.AnalyzeAsync(kinds[i], bytes);
                }
                catch (Exception exception) when (exception is not (OutOfMemoryException or NullReferenceException or IndexOutOfRangeException))
                {
                    // The engine reports any exception as a damaged document.
                }
            }
        }
    }

    [Fact]
    public async Task A_bomb_is_stopped_by_its_unpacked_size()
    {
        var options = new DocumentAnalyzerOptions { MaxUnpackedBytes = 5_000_000 };
        var bomb = WordWith(stream => Repeat(stream, "<w:p/>", 30_000_000));
        Assert.InRange(bomb.Length, 1, 1_000_000);
        await RefusedAsync("docx", bomb, EngineMessageCodes.DocumentTooComplex, nameof(options.MaxUnpackedBytes), options);

        // The directory says the part is small. What comes out counts, or the part is cut there and no longer well-formed.
        var name = Encoding.ASCII.GetBytes("word/document.xml");
        var entry = bomb.AsSpan().LastIndexOf(name) - 46;
        BinaryPrimitives.WriteUInt32LittleEndian(bomb.AsSpan(entry + 24), 1000);
        await Assert.ThrowsAnyAsync<Exception>(() => AnalyzerTests.AnalyzeAsync("docx", bomb, options));

        // Many sheets may share one part: it counts every time.
        var rows = string.Concat(Enumerable.Repeat("<row><c><f>1</f></c></row>", 10_000));
        var workbook = OfficeFile.Excel([], [.. Enumerable.Range(0, 100).Select(i => ($"S{i}", i == 0 ? rows : ""))]).Relationships(
            "xl/_rels/workbook.xml.rels", [.. Enumerable.Range(0, 100).Select(i => ($"s{i}", "worksheet", "worksheets/sheet0.xml"))]);
        await RefusedAsync("xlsx", workbook.ToBytes(), EngineMessageCodes.DocumentTooComplex, nameof(options.MaxUnpackedBytes), options);
    }

    [Fact]
    public async Task Pictures_do_not_count_as_unpacked()
    {
        var file = OfficeFile.Word(OfficeFile.Paragraph("text")).Part("word/media/image1.bmp", stream => Repeat(stream, "0", 3_000_000));
        var options = new DocumentAnalyzerOptions { MaxUnpackedBytes = 100_000 };
        Assert.Equal("text", (await AnalyzerTests.AnalyzeAsync("docx", file.ToBytes(), options)).Text);
    }

    [Fact]
    public async Task Too_much_text_is_refused_and_not_cut()
    {
        var options = new DocumentAnalyzerOptions { MaxTextCharacters = 1000 };
        var paragraph = OfficeFile.Paragraph(new string('x', 400));
        Assert.Equal(802, (await AnalyzerTests.AnalyzeAsync("docx", OfficeFile.Word(paragraph + paragraph).ToBytes(), options)).Text.Length);
        const string Limit = nameof(options.MaxTextCharacters);
        await RefusedAsync("docx", OfficeFile.Word(paragraph + paragraph + paragraph).ToBytes(), EngineMessageCodes.DocumentTooComplex, Limit, options);
        var longText = new string('x', 1001);
        await RefusedAsync("docx", OfficeFile.Word(OfficeFile.Paragraph(longText)).ToBytes(), EngineMessageCodes.DocumentTooComplex, Limit, options);
        await RefusedAsync("pptx", OfficeFile.PowerPoint(OfficeFile.Shape("title", longText)).ToBytes(), EngineMessageCodes.DocumentTooComplex, Limit, options);
        await RefusedAsync("html", Encoding.UTF8.GetBytes("<p>" + longText), EngineMessageCodes.DocumentTooComplex, Limit, options);
        // One shared text used by many cells.
        var cells = string.Concat(Enumerable.Repeat("<row><c t=\"s\"><v>0</v></c></row>", 5));
        await RefusedAsync(
            "xlsx", OfficeFile.Excel([$"<t>{longText[..400]}</t>"], ("S", cells)).ToBytes(), EngineMessageCodes.DocumentTooComplex, Limit, options);
        await RefusedAsync(
            "xlsx", OfficeFile.Excel([], ("S", "<row>" + string.Concat(Enumerable.Repeat("<c><v>1</v></c>", 20)) + "</row>")).ToBytes(),
            EngineMessageCodes.DocumentTooComplex, nameof(options.MaxCells), new DocumentAnalyzerOptions { MaxCells = 10 });
    }

    [Fact]
    public async Task Deep_nesting_endless_texts_and_countless_names_are_refused()
    {
        await RefusedAsync("docx", WordWith(stream => Repeat(stream, "<w:p>", 5_000_000)), EngineMessageCodes.DocumentTooComplex, "Depth");
        // Also inside an element that is passed over.
        await RefusedAsync(
            "docx", WordWith(stream => Repeat(stream, "<w:del>", 5_000_000)), EngineMessageCodes.DocumentTooComplex, "Depth");
        await RefusedAsync(
            "docx", WordWith(stream =>
            {
                stream.Write("<w:x a=\""u8);
                Repeat(stream, "y", 5_000_000);
            }), EngineMessageCodes.DocumentTooComplex, "TextLength");
        await RefusedAsync(
            "docx", WordWith(stream =>
            {
                stream.Write("<w:x><![CDATA["u8);
                Repeat(stream, "<w:p>]]</w:p>", 5_000_000);
            }), EngineMessageCodes.DocumentTooComplex, "TextLength");
        await RefusedAsync(
            "docx", WordWith(stream => stream.Write(Encoding.UTF8.GetBytes(string.Concat(Enumerable.Range(0, 50_000).Select(i => $"<n{i}/>"))))),
            EngineMessageCodes.DocumentTooComplex, "Names");
        var entities = "<!DOCTYPE x [<!ENTITY a \"aaaa\"><!ENTITY b \"&a;&a;\">]><w:document xmlns:w=\"w\">&b;</w:document>";
        await Assert.ThrowsAnyAsync<Exception>(
            () => AnalyzerTests.AnalyzeAsync("docx", OfficeFile.Word("").Part("word/document.xml", entities).ToBytes()));
    }

    [Fact]
    public async Task The_directory_of_the_archive_is_counted_before_it_is_loaded()
    {
        var file = OfficeFile.Word(OfficeFile.Paragraph("text"));
        for (var i = 0; i < 300; i++)
        {
            file.Part($"extra/{i}", "");
        }
        var bytes = file.ToBytes();
        Assert.Equal("text", (await AnalyzerTests.AnalyzeAsync("docx", bytes)).Text);
        var options = new DocumentAnalyzerOptions { MaxArchiveEntries = 100 };
        await RefusedAsync("docx", bytes, EngineMessageCodes.DocumentTooComplex, nameof(options.MaxArchiveEntries), options);

        // The number in the end record is not trusted.
        var end = bytes.AsSpan().LastIndexOf("PK\u0005\u0006"u8);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(end + 8), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(end + 10), 1);
        await RefusedAsync("docx", bytes, EngineMessageCodes.DocumentTooComplex, nameof(options.MaxArchiveEntries), options);
    }

    [Fact]
    public async Task The_directory_of_a_zip64_archive_is_counted_too()
    {
        var file = OfficeFile.Word(OfficeFile.Paragraph("text"));
        for (var i = 0; i < 300; i++)
        {
            file.Part($"extra/{i}", "");
        }
        var bytes = file.ToBytes();
        var end = bytes.AsSpan().LastIndexOf("PK\u0005\u0006"u8);
        var directory = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(end + 16));
        var size = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(end + 12));

        // The ordinary end record names an empty place, and only its number of entries sends .NET to the ZIP64 record with the real one.
        var record = new byte[56];
        "PK\u0006\u0006"u8.CopyTo(record);
        BinaryPrimitives.WriteInt64LittleEndian(record.AsSpan(4), 44);
        BinaryPrimitives.WriteInt64LittleEndian(record.AsSpan(24), 306);
        BinaryPrimitives.WriteInt64LittleEndian(record.AsSpan(32), 306);
        BinaryPrimitives.WriteInt64LittleEndian(record.AsSpan(40), size);
        BinaryPrimitives.WriteInt64LittleEndian(record.AsSpan(48), directory);
        var locator = new byte[20];
        "PK\u0006\u0007"u8.CopyTo(locator);
        BinaryPrimitives.WriteInt64LittleEndian(locator.AsSpan(8), end);
        BinaryPrimitives.WriteInt32LittleEndian(locator.AsSpan(16), 1);
        var last = bytes[end..];
        BinaryPrimitives.WriteUInt16LittleEndian(last.AsSpan(8), ushort.MaxValue);
        BinaryPrimitives.WriteUInt16LittleEndian(last.AsSpan(10), ushort.MaxValue);
        BinaryPrimitives.WriteUInt32LittleEndian(last.AsSpan(16), (uint)end);
        byte[] zip64 = [.. bytes[..end], .. record, .. locator, .. last];

        var options = new DocumentAnalyzerOptions { MaxArchiveEntries = 100 };
        await RefusedAsync("docx", zip64, EngineMessageCodes.DocumentTooComplex, nameof(options.MaxArchiveEntries), options);
    }

    [Fact]
    public async Task White_space_shared_by_many_cells_is_read_once()
    {
        var cells = string.Concat(Enumerable.Repeat("<row><c t=\"s\"><v>0</v></c></row>", 200_000));
        var file = OfficeFile.Excel([$"<t xml:space=\"preserve\">{new string(' ', 1_500_000)}</t>"], ("S", cells)).ToBytes();
        var watch = Stopwatch.StartNew();
        await AnalyzerTests.AnalyzeAsync("xlsx", file);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), watch.Elapsed.ToString());
    }

    [Fact]
    public async Task A_tag_with_countless_attributes_is_read_in_linear_time()
    {
        var html = Encoding.UTF8.GetBytes("<p " + string.Concat(Enumerable.Range(0, 400_000).Select(i => $"a{i} ")) + ">text</p>");
        var watch = Stopwatch.StartNew();
        Assert.Equal("text", (await AnalyzerTests.AnalyzeAsync("html", html)).Text);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), watch.Elapsed.ToString());
    }

    [Theory]
    [InlineData("<div>")]
    [InlineData("<table><tr><td>")]
    [InlineData("<a b=c ")]
    [InlineData("<!--")]
    [InlineData("<svg><title>")]
    [InlineData("&#x41;")]
    [InlineData("</p><")]
    public async Task Html_of_any_shape_is_read_without_a_tree(string piece)
    {
        var html = Encoding.UTF8.GetBytes("<p>start</p>" + string.Concat(Enumerable.Repeat(piece, 2_000_000 / piece.Length)));
        Assert.StartsWith("start", (await AnalyzerTests.AnalyzeAsync("html", html)).Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("docx")]
    [InlineData("xlsx")]
    [InlineData("pptx")]
    [InlineData("html")]
    [InlineData("markdown")]
    public async Task Every_analyzer_stops_when_it_is_told_to(string kind)
    {
        var bytes = kind switch
        {
            "docx" => OfficeFile.Word("").ToBytes(),
            "xlsx" => OfficeFile.Excel([]).ToBytes(),
            "pptx" => OfficeFile.PowerPoint("").ToBytes(),
            _ => "text"u8.ToArray(),
        };
        var analyzer = DocumentAnalyzers.Default.Single(a => a.Formats.Any(format => format.Kind == kind));
        await using var content = SourceContent.FromStream(new MemoryStream(bytes));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            async () => await analyzer.AnalyzeAsync(kind, content, new CancellationToken(canceled: true)));
    }
}

internal static class ErrorCodes
{
    public static string ErrorCode(this SourceReadException exception) => ((IEngineMessageException)exception).ErrorCode;
}
