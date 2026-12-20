// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Text;
using ContextIndex.Engine.Analysis;
using ContextIndex.Engine.Sources;
using ContextIndex.Engine.Testing;

namespace ContextIndex.Engine.Analyzers.Pdf.Tests;

/// <summary>
/// Broken and hostile PDF files: every one is read or refused with a code. The memory is the one of the host process, not of the helper, whose
/// limit is <see cref="PdfAnalyzerOptions.MaxMemoryBytes"/>.
/// </summary>
[Collection(nameof(Robustness))]
public sealed class PdfRobustnessTests
{
    private const string Catalog = "<</Type/Catalog/Pages 2 0 R>>";
    private const string Pages = "<</Type/Pages/Kids[3 0 R]/Count 1>>";
    private const string Page = "<</Type/Page/Parent 2 0 R/MediaBox[0 0 600 800]/Contents 4 0 R/Resources<</Font<</F 5 0 R>>>>>>";
    private const string Font = "<</Type/Font/Subtype/Type1/BaseFont/Helvetica>>";
    private const string Text = "BT /F 12 Tf 50 700 Td (Hello) Tj ET";

    private static readonly PdfAnalyzerOptions Options = new() { MaxReadTime = TimeSpan.FromSeconds(10), MaxHelpers = 4 };

    private static readonly Dictionary<string, Func<byte[]>> Files = new(StringComparer.Ordinal)
    {
        ["page tree that contains itself"] = () => File(Catalog, "<</Type/Pages/Kids[2 0 R 2 0 R]/Count 1/Parent 2 0 R>>"),
        ["two page trees that contain each other"] = () => File(Catalog, "<</Type/Pages/Kids[3 0 R]/Count 1>>", "<</Type/Pages/Parent 2 0 R/Kids[2 0 R]/Count 1>>"),
        ["object that is itself"] = () => File(Catalog, Pages, Page, "4 0 R", Font),
        ["objects that are each other"] = () => File(Catalog, Pages, Page, "5 0 R", "4 0 R"),
        ["length of a stream that is the stream"] = () => File(Catalog, Pages, Page, "<</Length 4 0 R>>stream\n" + Text + "\nendstream", Font),
        ["huge length of a stream"] = () => File(Catalog, Pages, Page, "<</Length 9999999999999>>stream\n" + Text + "\nendstream", Font),
        ["negative length of a stream"] = () => File(Catalog, Pages, Page, "<</Length -5>>stream\n" + Text + "\nendstream", Font),
        ["two thousand million pages"] = () => File(Catalog, "<</Type/Pages/Kids[3 0 R]/Count 2147483647>>", Page, Content(Text), Font),
        ["negative number of pages"] = () => File(Catalog, "<</Type/Pages/Kids[3 0 R]/Count -1>>", Page, Content(Text), Font),
        ["font that is its own character map"] = () => File(
            Catalog, Pages, Page, Content(Text), "<</Type/Font/Subtype/Type0/BaseFont/A/Encoding 5 0 R/ToUnicode 5 0 R/DescendantFonts[5 0 R]>>"),
        ["character map of four thousand million characters"] = () => File(
            Catalog, Pages, Page, Content(Text), "<</Type/Font/Subtype/Type1/BaseFont/Helvetica/ToUnicode 6 0 R>>",
            Content("begincmap 1 begincodespacerange <00000000> <FFFFFFFF> endcodespacerange 1 beginbfrange <00000000> <FFFFFFFF> <0041> endbfrange endcmap")),
        ["picture with huge rows"] = () => PdfFile.Write(
            "", Ascii(Catalog), Ascii(Pages), Ascii(Page), PdfFile.Stream(
                "/Filter/FlateDecode/DecodeParms<</Predictor 15/Columns 2147483647/Colors 32/BitsPerComponent 16>>", PdfFile.Deflate(s => s.Write("abc"u8))), Ascii(Font)),
        ["a hundred filters"] = () => PdfFile.Write(
            "", Ascii(Catalog), Ascii(Pages), Ascii(Page), PdfFile.Stream($"/Filter[{string.Concat(Enumerable.Repeat("/ASCIIHexDecode", 100))}]", "41>"u8.ToArray()), Ascii(Font)),
        ["an unknown filter"] = () => PdfFile.Write("", Ascii(Catalog), Ascii(Pages), Ascii(Page), PdfFile.Stream("/Filter/Nonsense", "x"u8.ToArray()), Ascii(Font)),
        ["lists inside each other"] = () => File(Catalog, Pages, Page, new string('[', 200_000) + new string(']', 200_000), Font),
        ["dictionaries inside each other"] = () => File(Catalog, Pages, Page, HostileInput.Repeat("<</A", 400_000), Font),
        ["brackets inside each other in a text"] = () => File(Catalog, Pages, Page, Content("BT /F 12 Tf (" + new string('(', 500_000)), Font),
        ["lists inside each other in a page"] = () => File(Catalog, Pages, Page, Content(new string('[', 500_000)), Font),
        ["one line without an end"] = () => File(Catalog, Pages, Page, Content(new string('1', 5_000_000)), Font),
        ["catalog that is missing"] = () => File("null"),
        ["cross-reference table that names itself"] = () => WithTail("/Prev 9"),
        ["cross-reference table that is far outside"] = () => Encoding.Latin1.GetBytes("%PDF-1.7\n1 0 obj\n<<>>\nendobj\nstartxref\n99999999999999\n%%EOF"),
        ["cross-reference table with two thousand million rows"] = () => Encoding.Latin1.GetBytes(
            "%PDF-1.7\nxref\n0 2147483647\n0000000000 65535 f \ntrailer\n<</Size 2147483647/Root 1 0 R>>\nstartxref\n9\n%%EOF"),
        ["object stream that contains itself"] = () => PdfFile.Write(
            "", Ascii(Catalog), PdfFile.Stream("/Type/ObjStm/N 1/First 4/Extends 2 0 R", "2 0 <</Type/ObjStm>>"u8.ToArray())),
        ["object stream with a huge count"] = () => PdfFile.Write(
            "", Ascii(Catalog), PdfFile.Stream("/Type/ObjStm/N 2147483647/First 2147483647", "2 0 <<>>"u8.ToArray())),
        ["a million objects"] = () => Encoding.Latin1.GetBytes("%PDF-1.7\n" + string.Concat(Enumerable.Range(1, 300_000).Select(i => $"{i} 0 obj\n{i % 9 + 1} 0 R\nendobj\n")) + "trailer\n<</Root 1 0 R>>\n%%EOF"),
        ["zero bytes behind the signature"] = () => [.. "%PDF-1.7\n"u8, .. new byte[20_000_000]],
        ["the same signature again and again"] = () => Encoding.Latin1.GetBytes(HostileInput.Repeat("%PDF-1.7\n1 0 obj\n", 3_000_000)),
        ["endless startxref"] = () => Encoding.Latin1.GetBytes("%PDF-1.7\n" + HostileInput.Repeat("startxref\n0\n%%EOF\n", 3_000_000)),
        ["password with a circular reference"] = () => PdfFile.Write(
            "/Encrypt 6 0 R/ID 6 0 R", Ascii(Catalog), Ascii(Pages), Ascii(Page), Ascii(Content(Text)), Ascii(Font), Ascii("<</Filter/Standard/V 5/R 6/O 6 0 R/U 6 0 R/CF 6 0 R>>")),
    };

    public static TheoryData<string> Names => [.. Files.Keys];

    private static byte[] Ascii(string text) => PdfFile.Ascii(text);

    private static string Content(string content) => Encoding.Latin1.GetString(PdfFile.Stream("", Ascii(content)));

    private static byte[] File(params string[] objects) => PdfFile.Write("", [.. objects.Select(Ascii)]);

    private static byte[] WithTail(string trailer) => PdfFile.Write(trailer, Ascii(Catalog), Ascii(Pages), Ascii(Page), Ascii(Content(Text)), Ascii(Font));

    private static async Task<AnalyzedDocument> ReadAsync(IDocumentAnalyzer analyzer, byte[] bytes, CancellationToken cancellationToken)
    {
        await using var content = SourceContent.FromStream(new MemoryStream(bytes));
        return await analyzer.AnalyzeAsync(DocumentKind.Pdf, content, cancellationToken);
    }

    private static bool IsRefusal(Exception exception) => exception is SourceReadException refusal && refusal.EngineMessage.Code is
        EngineMessageCodes.DocumentDamaged or EngineMessageCodes.DocumentEncrypted or EngineMessageCodes.DocumentTooComplex
        or EngineMessageCodes.DocumentReaderCrashed or EngineMessageCodes.DocumentTimeout;

    [Theory]
    [MemberData(nameof(Names))]
    public async Task A_hostile_file_costs_the_host_little(string name)
    {
        var bytes = Files[name]();
        var analyzer = Assert.Single(PdfAnalyzers.Create(Options));
        var result = await HostileInput.MeasureAsync(
            $"pdf, {name} ({bytes.Length >> 10} KB)", token => ReadAsync(analyzer, bytes, token), TimeSpan.FromSeconds(60));
        Assert.True(result.Failure is null || IsRefusal(result.Failure), result.Failure?.ToString());
        Assert.InRange(result.PeakGrowthBytes, long.MinValue, 200L << 20);
    }

    [Fact]
    public async Task Damaged_files_are_read_or_refused_with_a_code()
    {
        var analyzer = Assert.Single(PdfAnalyzers.Create(Options));
        var inputs = HostileInput.Damaged(PdfFile.Pages("First page", "Second page"), HostileInput.Rounds(40))
            .Select((input, i) => (input, i)).GroupBy(pair => pair.i % 4, pair => pair.input).ToList();
        // Four helpers at a time: starting one takes most of the time.
        await HostileInput.ReadAllAsync(
            "pdf, damaged", inputs.Select(group => ($"group {group.Key}", new[] { (byte)group.Key })),
            (group, token) => Task.WhenAll(inputs.SelectMany(g => g).Where((_, i) => i % inputs.Count == group[0]).Select(async input =>
            {
                try
                {
                    await ReadAsync(analyzer, input.Bytes, token);
                }
                catch (Exception exception) when (IsRefusal(exception))
                {
                }
            })),
            IsRefusal, TimeSpan.FromMinutes(5));
    }
}
