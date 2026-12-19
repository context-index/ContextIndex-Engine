// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Text;
using ContextIndex.Engine.Analysis;
using ContextIndex.Engine.Text;

namespace ContextIndex.Engine.Analyzers.Documents;

/// <summary>
/// Collects the text of a document with its headings and pages. Paragraphs are separated by a blank line. Control characters become
/// spaces; all other characters stay, also Arabic marks, bidi marks and joiners.
/// </summary>
internal sealed class StructuredTextBuilder(string kind, int maxCharacters)
{
    public const int MaxHeadingLength = 300;

    private readonly StringBuilder _text = new();
    private readonly List<TextHeading> _headings = [];
    private readonly List<TextPage> _pages = [];
    private int _line;
    private int? _pendingPage;

    /// <summary>The next text starts this page; a page without text leaves no trace.</summary>
    public void StartPage(int number) => _pendingPage = number;

    public void Heading(int level, string text)
    {
        var title = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (title.Length > 0)
        {
            Paragraph(title);
            _headings.Add(new TextHeading(_line, level, Clip(title)));
        }
    }

    /// <summary>Adds a paragraph after a blank line.</summary>
    public void Paragraph(string text) => Add(text, blankLine: true);

    /// <summary>Adds a line directly after the last one, for the rows of a table and the items of a list.</summary>
    public void Line(string text) => Add(text, blankLine: false);

    /// <summary>Appends to a buffer that becomes a paragraph later; the buffer may not outgrow the document's limit either.</summary>
    public void Collect(StringBuilder buffer, ReadOnlySpan<char> text)
    {
        ThrowIfTooLong((long)buffer.Length + text.Length);
        buffer.Append(text);
    }

    /// <param name="title">The title the format has for the document; null: the first heading.</param>
    public AnalyzedDocument Build(string? title) => new(_text.ToString())
    {
        Title = title ?? (_headings.Count > 0 ? _headings[0].Title : null),
        Headings = _headings,
        Pages = _pages,
    };

    public static string Clip(string title) => title.Length <= MaxHeadingLength
        ? title
        : title[..(char.IsHighSurrogate(title[MaxHeadingLength - 1]) ? MaxHeadingLength - 1 : MaxHeadingLength)];

    private void Add(string text, bool blankLine)
    {
        var lines = text.ReplaceLineEndings("\n").Trim('\n').TrimEnd();
        if (string.IsNullOrWhiteSpace(lines))
        {
            return;
        }
        ThrowIfTooLong((long)_text.Length + lines.Length + 2);
        if (_text.Length > 0)
        {
            _text.Append(blankLine ? "\n\n" : "\n");
            _line += blankLine ? 1 : 0;
        }
        _line++;
        if (_pendingPage is { } page)
        {
            _pages.Add(new TextPage(_line, page));
            _pendingPage = null;
        }
        foreach (var c in lines)
        {
            _line += c == '\n' ? 1 : 0;
            _text.Append(char.IsControl(c) && c is not ('\n' or '\t') ? ' ' : c);
        }
    }

    /// <summary>Refuses the document when it has more text than the limit.</summary>
    public void ThrowIfTooLong(long characters)
    {
        if (characters > maxCharacters)
        {
            throw Refusals.TooComplex(kind, nameof(DocumentAnalyzerOptions.MaxTextCharacters), maxCharacters);
        }
    }
}
