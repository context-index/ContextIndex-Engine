// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.IO.Compression;
using System.Text;

namespace ContextIndex.Engine.Analyzers.Documents.Tests;

/// <summary>Makes small Office files in memory, also wrong ones.</summary>
internal sealed class OfficeFile
{
    private const string Types = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/";
    private const string W = "xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"";
    private const string R = "xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"";
    private const string A = "xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\"";
    private const string P = "xmlns:p=\"http://schemas.openxmlformats.org/presentationml/2006/main\"";
    private const string S = "xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"";

    private readonly List<(string Name, Action<Stream> Write)> _parts = [];

    public OfficeFile Part(string name, string xml) => Part(name, stream => stream.Write(Encoding.UTF8.GetBytes(xml)));

    public OfficeFile Part(string name, Action<Stream> write)
    {
        _parts.RemoveAll(part => part.Name == name);
        _parts.Add((name, write));
        return this;
    }

    public OfficeFile Relationships(string name, params (string Id, string Type, string Target)[] relationships) => Part(
        name,
        "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">"
        + string.Concat(relationships.Select(r => $"<Relationship Id=\"{r.Id}\" Type=\"{Types}{r.Type}\" Target=\"{r.Target}\"/>"))
        + "</Relationships>");

    public OfficeFile Title(string title) => Part(
        "docProps/core.xml",
        $"<cp:coreProperties xmlns:cp=\"c\" xmlns:dc=\"http://purl.org/dc/elements/1.1/\"><dc:title>{title}</dc:title></cp:coreProperties>");

    public byte[] ToBytes()
    {
        var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, write) in _parts)
            {
                using var part = archive.CreateEntry(name, CompressionLevel.Fastest).Open();
                write(part);
            }
        }
        return stream.ToArray();
    }

    /// <summary>A Word file with the German style names Word writes: the ids are translated, the names are not.</summary>
    public static OfficeFile Word(string body) => new OfficeFile()
        .Relationships("_rels/.rels", ("r1", "officeDocument", "word/document.xml"), ("r2", "metadata/core-properties", "docProps/core.xml"))
        .Relationships("word/_rels/document.xml.rels", ("r1", "styles", "styles.xml"))
        .Part("word/styles.xml", $"""
            <w:styles {W}>
              <w:style w:styleId="Titel"><w:name w:val="Title"/></w:style>
              <w:style w:styleId="berschrift1"><w:name w:val="heading 1"/></w:style>
              <w:style w:styleId="berschrift2"><w:name w:val="heading 2"/></w:style>
              <w:style w:styleId="Firma"><w:name w:val="Firma"/><w:basedOn w:val="berschrift2"/></w:style>
              <w:style w:styleId="Kreis"><w:name w:val="Kreis"/><w:basedOn w:val="Kreis"/></w:style>
            </w:styles>
            """)
        .Part("word/document.xml", $"<w:document {W} xmlns:mc=\"mc\"><w:body>{body}</w:body></w:document>");

    /// <summary>A Word file with no styles part: the paragraphs below must use Word's own built-in style ids directly, for example
    /// <c>Heading1</c> or <c>Title</c>, since there is nothing to translate them through.</summary>
    public static OfficeFile WordWithoutStyles(string body) => new OfficeFile()
        .Relationships("_rels/.rels", ("r1", "officeDocument", "word/document.xml"), ("r2", "metadata/core-properties", "docProps/core.xml"))
        .Part("word/document.xml", $"<w:document {W} xmlns:mc=\"mc\"><w:body>{body}</w:body></w:document>");

    public static string Paragraph(string text, string? style = null) =>
        $"<w:p>{(style is null ? "" : $"<w:pPr><w:pStyle w:val=\"{style}\"/></w:pPr>")}<w:r><w:t xml:space=\"preserve\">{text}</w:t></w:r></w:p>";

    public static OfficeFile PowerPoint(params string[] slides)
    {
        var file = new OfficeFile()
            .Relationships("_rels/.rels", ("r1", "officeDocument", "/ppt/presentation.xml"))
            .Relationships("ppt/_rels/presentation.xml.rels", [.. slides.Select((_, i) => ($"rId{i + 1}", "slide", $"slides/slide{i + 1}.xml"))])
            .Part("ppt/presentation.xml", $"<p:presentation {P} {R}><p:sldIdLst>"
                + string.Concat(slides.Select((_, i) => $"<p:sldId id=\"{256 + i}\" r:id=\"rId{i + 1}\"/>")) + "</p:sldIdLst></p:presentation>");
        for (var i = 0; i < slides.Length; i++)
        {
            file.Part($"ppt/slides/slide{i + 1}.xml", Slide(slides[i]));
        }
        return file;
    }

    public static string Slide(string shapes) => $"<p:sld {P} {A}><p:cSld><p:spTree>{shapes}</p:spTree></p:cSld></p:sld>";

    public static string Shape(string? placeholder, params string[] paragraphs) =>
        $"<p:sp><p:nvSpPr><p:nvPr>{(placeholder is null ? "" : $"<p:ph type=\"{placeholder}\"/>")}</p:nvPr></p:nvSpPr><p:txBody>"
        + string.Concat(paragraphs.Select(text => $"<a:p><a:r><a:t>{text}</a:t></a:r></a:p>")) + "</p:txBody></p:sp>";

    public static OfficeFile Excel(string[] sharedStrings, params (string Name, string Rows)[] sheets)
    {
        var file = new OfficeFile()
            .Relationships("_rels/.rels", ("r1", "officeDocument", "xl/workbook.xml"), ("r2", "metadata/core-properties", "docProps/core.xml"))
            .Relationships(
                "xl/_rels/workbook.xml.rels",
                [("strings", "sharedStrings", "sharedStrings.xml"), .. sheets.Select((_, i) => ($"s{i}", "worksheet", $"worksheets/sheet{i}.xml"))])
            .Part("xl/workbook.xml", $"<workbook {S} {R}><sheets>"
                + string.Concat(sheets.Select((sheet, i) => $"<sheet name=\"{sheet.Name}\" sheetId=\"{i + 1}\" r:id=\"s{i}\"/>")) + "</sheets></workbook>")
            .Part("xl/sharedStrings.xml", $"<sst {S}>{string.Concat(sharedStrings.Select(text => $"<si>{text}</si>"))}</sst>");
        for (var i = 0; i < sheets.Length; i++)
        {
            file.Part($"xl/worksheets/sheet{i}.xml", $"<worksheet {S}><sheetData>{sheets[i].Rows}</sheetData></worksheet>");
        }
        return file;
    }
}
