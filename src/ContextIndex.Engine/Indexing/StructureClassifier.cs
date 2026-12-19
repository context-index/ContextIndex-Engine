// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Analysis;
using ContextIndex.Engine.Text;

namespace ContextIndex.Engine.Indexing;

/// <summary>Gives the headings and pages an analyzer found to the chunker; paragraphs start after a blank line.</summary>
internal sealed class StructureClassifier : ILineClassifier
{
    private readonly Dictionary<int, TextHeading> _headings = [];
    private readonly HashSet<int> _pages;
    private readonly List<TextHeading> _open = [];
    private bool _previousBlank = true;

    public StructureClassifier(AnalyzedDocument document)
    {
        foreach (var heading in document.Headings)
        {
            _headings[heading.Line] = heading;
        }
        _pages = [.. document.Pages.Select(page => page.Line)];
        Title = document.Title;
    }

    public string? Title { get; }

    public LineBoundary Classify(ReadOnlySpan<char> start, int line)
    {
        var blank = start.Trim().IsEmpty;
        var paragraph = !blank && _previousBlank;
        _previousBlank = blank;
        var page = _pages.Contains(line);
        if (!_headings.TryGetValue(line, out var heading))
        {
            return new LineBoundary(paragraph || page, page, null) { Always = page };
        }
        while (_open.Count > 0 && _open[^1].Level >= heading.Level)
        {
            _open.RemoveAt(_open.Count - 1);
        }
        _open.Add(heading);
        return new LineBoundary(true, page || heading.Level <= 3, [.. _open.Select(open => open.Title)]) { Always = page };
    }
}
