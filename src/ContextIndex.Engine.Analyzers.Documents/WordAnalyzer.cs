// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Globalization;
using System.Text;
using ContextIndex.Engine.Analysis;
using ContextIndex.Engine.Analyzers.Documents.Office;
using ContextIndex.Engine.Sources;

namespace ContextIndex.Engine.Analyzers.Documents;

/// <summary>
/// Word files: paragraphs, text boxes and tables (one line per row) in document order. Headings are the paragraphs with a heading style,
/// in every language of Word, or an outline level. A footnote follows the paragraph or table that refers to it. Deleted text, comments,
/// endnotes, headers and footers are left out.
/// </summary>
internal sealed class WordAnalyzer(DocumentAnalyzerOptions options) : IDocumentAnalyzer
{
    private const int MaxStyles = 20_000;

    public string Id => "word";

    public string Version => "2";

    public IReadOnlyList<AnalyzerFormat> Formats { get; } =
        [new("docx", options.MaxOfficeBytes), new("docm", options.MaxOfficeBytes), new(DocumentKind.Word, options.MaxOfficeBytes)];

    public ValueTask<AnalyzedDocument> AnalyzeAsync(string kind, SourceContent content, CancellationToken cancellationToken = default)
    {
        using var package = OfficePackage.Open(kind, content, options, cancellationToken);
        var parts = package.Relationships(package.MainPart).Values;
        var body = new Body(
            new StructuredTextBuilder(kind, options.MaxTextCharacters),
            HeadingStyles(package, parts.FirstOrDefault(r => r.Type == "styles")?.Target),
            Footnotes(package, parts.FirstOrDefault(r => r.Type == "footnotes")?.Target, kind));
        using var reader = package.Part(package.MainPart);
        if (reader is null || !body.Read(reader))
        {
            throw Refusals.Damaged(kind);
        }
        return ValueTask.FromResult(body.Text.Build(package.Title()));
    }

    /// <summary>The text of the footnotes by id, all together not longer than a document.</summary>
    private Dictionary<string, string> Footnotes(OfficePackage package, string? part, string kind)
    {
        var notes = new Dictionary<string, string>(StringComparer.Ordinal);
        using var reader = part is null ? null : package.Part(part);
        long characters = 0;
        while (reader is not null && reader.Read())
        {
            // Those with another type are the lines Word draws above the notes.
            if (reader is { IsStart: true, IsEmpty: false, Name: "footnote" } && reader.Attribute("type") is null or "normal"
                && reader.Attribute("id") is { } id)
            {
                var note = new Body(new StructuredTextBuilder(kind, options.MaxTextCharacters), [], []);
                note.Read(reader, "footnote");
                notes[id] = note.Text.Build(null).Text;
                note.Text.ThrowIfTooLong(characters += notes[id].Length);
            }
        }
        return notes;
    }

    /// <summary>The heading level of the paragraph styles. Word keeps the names "heading 1" and "Title" in every language.</summary>
    private static Dictionary<string, int> HeadingStyles(OfficePackage package, string? part)
    {
        var levels = new Dictionary<string, int>(StringComparer.Ordinal);
        var basedOn = new Dictionary<string, string>(StringComparer.Ordinal);
        using var reader = part is null ? null : package.Description(part);
        string? style = null;
        while (reader is not null && reader.Read())
        {
            if (!reader.IsStart)
            {
                continue;
            }
            switch (reader.Name)
            {
                case "style":
                    style = basedOn.Count < MaxStyles && levels.Count < MaxStyles ? reader.Attribute("styleId") : null;
                    break;
                case "name" when style is not null && LevelOfName(reader.Attribute("val")) is { } level:
                    levels[style] = level;
                    break;
                case "basedOn" when style is not null && reader.Attribute("val") is { } parent:
                    basedOn[style] = parent;
                    break;
                case "outlineLvl" when style is not null && LevelOfOutline(reader.Attribute("val")) is { } level:
                    levels.TryAdd(style, level);
                    break;
            }
        }
        foreach (var derived in basedOn.Keys.Where(id => !levels.ContainsKey(id)).ToArray())
        {
            var ancestor = derived;
            for (var i = 0; i < 10 && basedOn.TryGetValue(ancestor, out var parent); i++)
            {
                if (levels.TryGetValue(parent, out var level))
                {
                    levels[derived] = level;
                    break;
                }
                ancestor = parent;
            }
        }
        return levels;
    }

    private static int? LevelOfName(string? name)
    {
        if (string.Equals(name, "Title", StringComparison.OrdinalIgnoreCase))
        {
            return 1;
        }
        return name is not null && name.StartsWith("heading", StringComparison.OrdinalIgnoreCase)
            && int.TryParse(name.AsSpan(7), NumberStyles.AllowLeadingWhite, CultureInfo.InvariantCulture, out var level) && level is >= 1 and <= 9
            ? level
            : null;
    }

    /// <summary>Outline levels count from 0; 9 is body text.</summary>
    private static int? LevelOfOutline(string? value) =>
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var level) && level < 9 ? level + 1 : null;

    private sealed class Paragraph
    {
        public StringBuilder Text { get; } = new();

        public string? Style { get; set; }

        public bool HasOutline { get; set; }

        public int? Outline { get; set; }
    }

    /// <param name="text">Receives the text.</param>
    /// <param name="headingStyles">The heading level of the paragraph styles.</param>
    /// <param name="footnotes">The footnotes by id. Each one is used once.</param>
    private sealed class Body(StructuredTextBuilder text, Dictionary<string, int> headingStyles, Dictionary<string, string> footnotes)
    {
        private readonly List<string> _footnotes = [];
        private readonly Stack<Paragraph> _paragraphs = new();
        private readonly StringBuilder _cell = new();
        private readonly StringBuilder _row = new();
        private int _tables;
        private int _cells;
        private bool _rowHasText;
        private bool _firstRow;

        public StructuredTextBuilder Text => text;

        /// <summary>Reads to the end of the part, or of the element <paramref name="until"/>. False when the part is no Word document.</summary>
        public bool Read(PartReader reader, string? until = null)
        {
            var isDocument = false;
            var inText = false;
            while (reader.Read())
            {
                if (inText && reader.Text is { } value)
                {
                    Append(value);
                }
                if (reader.IsStart)
                {
                    switch (reader.Name)
                    {
                        // The same content for older programs, the old place of moved text, deleted text, and formats.
                        case "Fallback" or "moveFrom" or "del" or "rPr" or "pPrChange" or "sectPr" or "tabs" or "tblPr" or "tcPr" or "trPr":
                            reader.Skip();
                            continue;
                        case "document":
                            isDocument = true;
                            break;
                        case "t":
                            inText = true;
                            break;
                        case "tab":
                            Append("\t");
                            break;
                        case "br" or "cr":
                            Append("\n");
                            break;
                        case "noBreakHyphen":
                            Append("-");
                            break;
                        default:
                            Start(reader);
                            break;
                    }
                }
                if (reader.IsEnd)
                {
                    if (reader.Name == until)
                    {
                        break;
                    }
                    inText = inText && reader.Name != "t";
                    End(reader.Name);
                }
            }
            return isDocument;
        }

        private void Append(string characters)
        {
            if (_paragraphs.TryPeek(out var paragraph))
            {
                text.Collect(paragraph.Text, characters);
            }
        }

        private void Start(PartReader reader)
        {
            switch (reader.Name)
            {
                case "p":
                    _paragraphs.Push(new Paragraph());
                    break;
                case "pStyle" when _paragraphs.TryPeek(out var paragraph):
                    paragraph.Style = reader.Attribute("val");
                    break;
                case "outlineLvl" when _paragraphs.TryPeek(out var paragraph):
                    paragraph.HasOutline = true;
                    paragraph.Outline = LevelOfOutline(reader.Attribute("val"));
                    break;
                case "footnoteReference" when reader.Attribute("id") is { } id && footnotes.Remove(id, out var note):
                    _footnotes.Add(note);
                    break;
                case "tbl":
                    // The text of a table inside a cell belongs to the cell.
                    _firstRow = _tables++ == 0 || _firstRow;
                    break;
                case "tr" when _tables == 1:
                    _row.Clear();
                    _cells = 0;
                    _rowHasText = false;
                    break;
                case "tc" when _tables == 1:
                    _cell.Clear();
                    break;
            }
        }

        private void End(string name)
        {
            switch (name)
            {
                case "p" when _paragraphs.TryPop(out var paragraph):
                    EndParagraph(paragraph);
                    break;
                case "tc" when _tables == 1:
                    // An empty cell stays, so that the values keep their columns.
                    text.Collect(_row, _cells++ > 0 ? " | " : "");
                    text.Collect(_row, _cell.ToString());
                    _rowHasText |= _cell.Length > 0;
                    break;
                case "tr" when _tables == 1 && _rowHasText:
                    if (_firstRow)
                    {
                        text.Paragraph(_row.ToString());
                    }
                    else
                    {
                        text.Line(_row.ToString());
                    }
                    _firstRow = false;
                    break;
                case "tbl" when _tables > 0:
                    _tables--;
                    AddFootnotes();
                    break;
            }
        }

        private void EndParagraph(Paragraph paragraph)
        {
            var value = paragraph.Text.ToString();
            if (_tables > 0)
            {
                value = value.ReplaceLineEndings(" ").Trim();
                text.Collect(_cell, _cell.Length > 0 && value.Length > 0 ? " " : "");
                text.Collect(_cell, value);
                return;
            }
            // Without a readable styles part (or a style this document never declared there), Word's own built-in style ids ("Heading1",
            // "Title") still name the level themselves, the same way their display name would.
            var level = paragraph.HasOutline ? paragraph.Outline
                : paragraph.Style is { } style
                    ? headingStyles.TryGetValue(style, out var styled) ? styled : LevelOfName(style)
                    : null;
            if (level is { } heading && value.Length <= StructuredTextBuilder.MaxHeadingLength)
            {
                text.Heading(heading, value);
            }
            else
            {
                text.Paragraph(value);
            }
            AddFootnotes();
        }

        /// <summary>The notes of the paragraph or table that has just ended.</summary>
        private void AddFootnotes()
        {
            if (_tables > 0)
            {
                return;
            }
            _footnotes.ForEach(text.Paragraph);
            _footnotes.Clear();
        }
    }
}
