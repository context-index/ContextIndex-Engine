// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Text;

namespace ContextIndex.Engine.Analyzers.Code;

/// <summary>Collects the headings of one file.</summary>
internal sealed class Outline(string text, CancellationToken cancellationToken)
{
    /// <summary>
    /// Deeper declarations get no heading. A passage carries the titles of all open headings, so without this limit their size would grow
    /// with the square of the nesting.
    /// </summary>
    public const int MaxLevel = 8;

    private const int MaxTitleLength = 300;

    private readonly LineIndex _lines = new(text);
    private readonly List<TextHeading> _headings = [];

    /// <summary>The lines with a declaration, and the first line that belongs to it.</summary>
    private readonly Dictionary<int, int> _declared = [];
    private readonly HashSet<int> _used = [];

    public string? Title { get; set; }

    public IReadOnlyList<TextHeading> Headings => _headings;

    public int LineCount => _lines.LineCount;

    public int LineOf(int offset) => _lines.LineOf(offset);

    /// <summary>A line without its break.</summary>
    public ReadOnlySpan<char> Line(int line)
    {
        var rest = text.AsSpan(_lines.StartOf(line));
        var end = rest.IndexOf('\n');
        return end < 0 ? rest : rest[..end];
    }

    /// <summary>Adds a heading. Only the first one of a line counts: it is the outermost.</summary>
    public void Add(int line, int level, string title)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var clean = Clean(title);
        if (level <= MaxLevel && clean.Length > 0 && _used.Add(line))
        {
            _headings.Add(new TextHeading(line, level, clean));
        }
    }

    /// <summary>
    /// The first line of the comments and annotations directly above a declaration: they belong to it. Every line is passed over only once,
    /// for the first declaration below it, so the time stays linear.
    /// </summary>
    /// <param name="line">The line of the declaration.</param>
    /// <param name="markers">How such a line begins.</param>
    public int WithLeading(int line, ReadOnlySpan<string> markers)
    {
        // Only the first declaration of a line counts (see Add): the others get the same line.
        if (_declared.TryGetValue(line, out var known))
        {
            return known;
        }
        var first = line;
        while (first > 1 && !_used.Contains(first - 1) && !_declared.ContainsKey(first - 1)
            && StartsWithAny(Line(first - 1).TrimStart(), markers))
        {
            first--;
        }
        _declared.Add(line, first);
        return first;
    }

    /// <summary>One line without repeated white space and of limited length.</summary>
    public static string Clean(string title)
    {
        // Only the part that can be kept: a title may be a very long signature.
        var source = title.Length > 4 * MaxTitleLength ? title[..(4 * MaxTitleLength)] : title;
        var clean = string.Join(' ', source.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return clean.Length <= MaxTitleLength
            ? clean
            : clean[..(char.IsHighSurrogate(clean[MaxTitleLength - 1]) ? MaxTitleLength - 1 : MaxTitleLength)];
    }

    private static bool StartsWithAny(ReadOnlySpan<char> line, ReadOnlySpan<string> markers)
    {
        foreach (var marker in markers)
        {
            if (line.StartsWith(marker, StringComparison.Ordinal))
            {
                return true;
            }
        }
        return false;
    }
}
