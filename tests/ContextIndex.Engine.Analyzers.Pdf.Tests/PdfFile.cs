// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Globalization;
using System.IO.Compression;
using System.Text;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Outline;
using UglyToad.PdfPig.Outline.Destinations;
using UglyToad.PdfPig.Writer;

namespace ContextIndex.Engine.Analyzers.Pdf.Tests;

/// <summary>Makes PDF files in memory, also hostile ones.</summary>
internal static class PdfFile
{
    /// <summary>
    /// A file of pages, some with text and some blank (an empty one of <paramref name="pageTexts"/>), with bookmarks that point to pages by
    /// number (1-based), outermost first.
    /// </summary>
    public static byte[] Outline(IReadOnlyList<string> pageTexts, params (string Title, int Level, int PageNumber)[] bookmarks)
    {
        var builder = new PdfDocumentBuilder();
        var font = builder.AddStandard14Font(Standard14Font.Helvetica);
        foreach (var text in pageTexts)
        {
            var page = builder.AddPage(600, 800);
            if (!string.IsNullOrEmpty(text))
            {
                page.AddText(text, 12, new PdfPoint(50, 700), font);
            }
        }
        builder.Bookmarks = new Bookmarks(
        [
            .. bookmarks.Select(bookmark => (BookmarkNode)new DocumentBookmarkNode(
                bookmark.Title, bookmark.Level,
                new ExplicitDestination(bookmark.PageNumber, ExplicitDestinationType.FitPage, new ExplicitDestinationCoordinates(null)),
                [])),
        ]);
        return builder.Build();
    }

    private const string Page =
        "<</Type/Page/Parent 2 0 R/MediaBox[0 0 600 800]/Contents 4 0 R/Resources<</Font<</F 5 0 R>>/XObject<</X 6 0 R>>>>>>";

    private const string OnePage = "<</Type/Pages/Kids[3 0 R]/Count 1>>";

    private const string Helvetica = "<</Type/Font/Subtype/Type1/BaseFont/Helvetica>>";

    /// <summary>A file with a page for every text; an empty text gives a page without text.</summary>
    public static byte[] Pages(params string[] texts)
    {
        var objects = new List<byte[]>
        {
            Ascii("<</Type/Catalog/Pages 2 0 R>>"),
            Ascii($"<</Type/Pages/Kids[{string.Join(' ', texts.Select((_, i) => $"{5 + (2 * i)} 0 R"))}]/Count {texts.Length}>>"),
            Ascii(Helvetica),
            Ascii("<</Title(The  title)>>"),
        };
        for (var i = 0; i < texts.Length; i++)
        {
            objects.Add(Ascii($"<</Type/Page/Parent 2 0 R/MediaBox[0 0 600 800]/Contents {6 + (2 * i)} 0 R/Resources<</Font<</F 3 0 R>>>>>>"));
            objects.Add(Stream("", Ascii(texts[i].Length == 0 ? "" : $"BT /F 12 Tf 50 700 Td ({texts[i]}) Tj ET")));
        }
        return Write("/Info 4 0 R", [.. objects]);
    }

    /// <summary>
    /// A file with a page for every item: an image <paramref name="Width"/> by <paramref name="Height"/> units on the page of 600 by 800
    /// (none when 0), and a line of text (none when empty). A full-page image without text is a scan.
    /// </summary>
    public static byte[] Scans(params (int Width, int Height, string Text)[] pages)
    {
        var objects = new List<byte[]>
        {
            Ascii("<</Type/Catalog/Pages 2 0 R>>"),
            Ascii($"<</Type/Pages/Kids[{string.Join(' ', pages.Select((_, i) => $"{5 + (2 * i)} 0 R"))}]/Count {pages.Length}>>"),
            Ascii(Helvetica),
            Stream("/Type/XObject/Subtype/Image/Width 2/Height 2/ColorSpace/DeviceGray/BitsPerComponent 8", [0, 255, 255, 0]),
        };
        for (var i = 0; i < pages.Length; i++)
        {
            var (width, height, text) = pages[i];
            var image = width == 0 ? "" : $"q {width} 0 0 {height} 0 0 cm /I Do Q ";
            var line = text.Length == 0 ? "" : $"BT /F 12 Tf 50 700 Td ({text}) Tj ET";
            objects.Add(Ascii($"<</Type/Page/Parent 2 0 R/MediaBox[0 0 600 800]/Contents {6 + (2 * i)} 0 R"
                + "/Resources<</Font<</F 3 0 R>>/XObject<</I 4 0 R>>>>>>"));
            objects.Add(Stream("", Ascii(image + line)));
        }
        return Write("", [.. objects]);
    }

    /// <summary>A file that needs a password to open (RC4, 40 bits); the key belongs to no password.</summary>
    public static byte[] Encrypted() => Write(
        "/Encrypt 7 0 R/ID[<00112233445566778899AABBCCDDEEFF><00112233445566778899AABBCCDDEEFF>]",
        Ascii("<</Type/Catalog/Pages 2 0 R>>"), Ascii(OnePage), Ascii(Page), Stream("", Ascii("BT ET")), Ascii(Helvetica), Ascii("null"),
        Ascii($"<</Filter/Standard/V 1/R 2/P -4/O<{new string('A', 64)}>/U<{new string('B', 64)}>>>"));

    public static byte[] PageTree(int levels)
    {
        var objects = new List<byte[]> { Ascii("<</Type/Catalog/Pages 2 0 R>>") };
        for (var i = 0; i < levels; i++)
        {
            objects.Add(Ascii($"<</Type/Pages/Kids[{i + 3} 0 R]/Count 1{(i > 0 ? $"/Parent {i + 1} 0 R" : "")}>>"));
        }
        objects.Add(Ascii($"<</Type/Page/Parent {levels + 1} 0 R/MediaBox[0 0 600 800]>>"));
        return Write("", [.. objects]);
    }

    /// <summary>Form objects that draw each other: <paramref name="levels"/> deep, each the next one <paramref name="calls"/> times.</summary>
    public static byte[] Forms(int levels, int calls)
    {
        var forms = new List<byte[]>();
        for (var i = 1; i < levels; i++)
        {
            forms.Add(Stream(
                $"/Type/XObject/Subtype/Form/BBox[0 0 600 800]/Resources<</XObject<</X {6 + i} 0 R>>>>",
                Ascii(string.Concat(Enumerable.Repeat("/X Do ", calls)))));
        }
        forms.Add(Stream("/Type/XObject/Subtype/Form/BBox[0 0 9 9]", Ascii("q Q")));
        return OnePageFile(Stream("", Ascii("/X Do")), [.. forms]);
    }

    /// <summary>Two forms that draw each other, each by a name in its own resources.</summary>
    public static byte[] FormLoop() => OnePageFile(
        Stream("", Ascii("/X Do")),
        Stream("/Type/XObject/Subtype/Form/BBox[0 0 600 800]/Resources<</XObject<</Y 7 0 R>>>>", Ascii("/Y Do")),
        Stream("/Type/XObject/Subtype/Form/BBox[0 0 600 800]/Resources<</XObject<</X 6 0 R>>>>", Ascii("/X Do")));

    /// <summary>A form with <paramref name="text"/> that draws itself by the name its own resources give it.</summary>
    public static byte[] FormThatDrawsItself(string text) => OnePageFile(
        Stream("", Ascii("/X Do")),
        Stream(
            "/Type/XObject/Subtype/Form/BBox[0 0 600 800]/Resources<</Font<</F 5 0 R>>/XObject<</X 6 0 R>>>>",
            Ascii($"BT /F 12 Tf 50 700 Td ({text}) Tj ET /X Do")));

    /// <summary>A page whose content is <paramref name="unit"/> again and again, compressed once or twice.</summary>
    public static byte[] Bomb(string unit, long size, bool twice = false)
    {
        var block = Ascii(string.Concat(Enumerable.Repeat(unit, (1 << 20) / unit.Length)));
        var data = Deflate(stream =>
        {
            for (long written = 0; written < size; written += block.Length)
            {
                stream.Write(block);
            }
        });
        return OnePageFile(twice
            ? Stream("/Filter[/FlateDecode/FlateDecode]", Deflate(stream => stream.Write(data)))
            : Stream("/Filter/FlateDecode", data));
    }

    public static byte[] Letters(int count)
    {
        var line = $"({string.Concat(Enumerable.Repeat("Hello ", 100))}) Tj ";
        return OnePageFile(Stream("/Filter/FlateDecode", Deflate(stream =>
        {
            stream.Write(Ascii("BT /F 12 Tf 50 700 Td "));
            for (var i = 0; i < count / 600; i++)
            {
                stream.Write(Ascii(line));
            }
            stream.Write(Ascii(" ET"));
        })));
    }

    /// <summary>
    /// A page that places every glyph by itself, as PDF producers do. A glyph is the text its code stands for (a ligature: several
    /// letters). <paramref name="lines"/> are the glyphs in the order of the file, drawn from left to right, or from right to left.
    /// <paramref name="actual"/> is the text the file states for a glyph (ActualText).
    /// </summary>
    public static byte[] Glyphs(
        IReadOnlyList<IReadOnlyList<string>> lines, bool rightToLeft = false, IReadOnlyDictionary<string, string>? actual = null)
    {
        var glyphs = lines.SelectMany(line => line).Distinct().ToList();
        string Code(string glyph) => (0x21 + glyphs.IndexOf(glyph)).ToString("X2", CultureInfo.InvariantCulture);
        var content = new StringBuilder();
        for (var i = 0; i < lines.Count; i++)
        {
            for (var n = 0; n < lines[i].Count; n++)
            {
                var x = rightToLeft ? 500 - (6 * (n + 1)) : 40 + (6 * n);
                var stated = actual?.GetValueOrDefault(lines[i][n]);
                if (stated is not null) content.Append(CultureInfo.InvariantCulture, $"/Span<</ActualText<FEFF{Utf16(stated)}>>>BDC\n");
                content.Append(CultureInfo.InvariantCulture, $"BT /F 10 Tf 1 0 0 1 {x} {780 - (20 * i)} Tm <{Code(lines[i][n])}> Tj ET\n");
                if (stated is not null) content.Append("EMC\n");
            }
        }
        var map = new StringBuilder("/CIDInit /ProcSet findresource begin 12 dict begin begincmap /CMapName /Adobe-Identity-UCS def /CMapType 2 def\n")
            .Append(CultureInfo.InvariantCulture, $"1 begincodespacerange <00> <FF> endcodespacerange {glyphs.Count} beginbfchar\n");
        foreach (var glyph in glyphs)
        {
            map.Append(CultureInfo.InvariantCulture, $"<{Code(glyph)}> <{Utf16(glyph)}>\n");
        }
        map.Append("endbfchar endcmap CMapName currentdict /CMap defineresource pop end end");
        var font = $"<</Type/Font/Subtype/Type3/FontBBox[0 0 600 800]/FontMatrix[0.001 0 0 0.001 0 0]/CharProcs<</g 8 0 R>>"
            + $"/Encoding<</Type/Encoding/Differences[33{string.Concat(glyphs.Select(_ => "/g"))}]>>/FirstChar 33/LastChar {32 + glyphs.Count}"
            + $"/Widths[{string.Join(' ', glyphs.Select(_ => 600))}]/ToUnicode 7 0 R>>";
        return Write(
            "", Ascii("<</Type/Catalog/Pages 2 0 R>>"), Ascii(OnePage), Ascii(Page), Stream("", Ascii(content.ToString())), Ascii(font), Ascii("null"),
            Stream("", Ascii(map.ToString())), Stream("", Ascii("600 0 d0")));
    }

    private static string Utf16(string text) => string.Concat(text.Select(c => ((int)c).ToString("X4", CultureInfo.InvariantCulture)));

    /// <summary>A page with marked contents inside each other; each states an Arabic letter for all that is in it.</summary>
    public static byte[] MarkedContents(int levels)
    {
        var open = Ascii(string.Concat(Enumerable.Repeat("/Span<</ActualText<FEFF0628>>>BDC ", 1000)));
        var close = Ascii(string.Concat(Enumerable.Repeat("EMC ", 1000)));
        return OnePageFile(Stream("/Filter/FlateDecode", Deflate(stream =>
        {
            for (var i = 0; i < levels / 1000; i++) stream.Write(open);
            stream.Write(Ascii("BT /F 12 Tf 50 700 Td (Hello) Tj ET "));
            for (var i = 0; i < levels / 1000; i++) stream.Write(close);
        })));
    }

    private static byte[] OnePageFile(byte[] content, params byte[][] forms) => Write(
        "",
        [
            Ascii("<</Type/Catalog/Pages 2 0 R>>"), Ascii(OnePage), Ascii(Page), content, Ascii(Helvetica),
            .. forms.Length == 0 ? [Ascii("null")] : forms,
        ]);

    public static byte[] Write(string trailer, params byte[][] objects)
    {
        var file = new MemoryStream();
        file.Write("%PDF-1.7\n"u8);
        var offsets = new List<long>();
        for (var i = 0; i < objects.Length; i++)
        {
            offsets.Add(file.Position);
            file.Write(Ascii($"{i + 1} 0 obj\n"));
            file.Write(objects[i]);
            file.Write("\nendobj\n"u8);
        }
        var table = file.Position;
        file.Write(Ascii($"xref\n0 {objects.Length + 1}\n0000000000 65535 f \n"));
        foreach (var offset in offsets)
        {
            file.Write(Ascii($"{offset:D10} 00000 n \n"));
        }
        file.Write(Ascii($"trailer\n<</Size {objects.Length + 1}/Root 1 0 R{trailer}>>\nstartxref\n{table}\n%%EOF"));
        return file.ToArray();
    }

    public static byte[] Stream(string dictionary, byte[] data) =>
        [.. Ascii($"<<{dictionary}/Length {data.Length}>>stream\n"), .. data, .. "\nendstream"u8];

    public static byte[] Deflate(Action<Stream> write)
    {
        var data = new MemoryStream();
        using (var stream = new ZLibStream(data, CompressionLevel.Fastest, leaveOpen: true))
        {
            write(stream);
        }
        return data.ToArray();
    }

    public static byte[] Ascii(string text) => Encoding.Latin1.GetBytes(text);
}
