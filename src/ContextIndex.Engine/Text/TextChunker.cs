// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Text;

/// <summary>A heading found by an analyzer.</summary>
/// <param name="Line">1-based line of the heading.</param>
/// <param name="Level">1 is the top level.</param>
/// <param name="Title">Text shown in heading paths, with its numbering if it has one.</param>
public sealed record TextHeading(int Line, int Level, string Title);

/// <summary>
/// Chunks a whole text held in memory: by sections when headings are known, otherwise by paragraphs. Finding the headings of a format is
/// the job of its analyzer. Line breaks in chunks are always <c>\n</c>; all other characters are kept as they are, including Arabic
/// marks, bidi marks and joiners.
/// </summary>
public static class TextChunker
{
    /// <summary>
    /// Chunks <paramref name="text"/>. A heading of level 1 or 2 always starts a new chunk; deeper sections may share one. An empty or
    /// blank text has no chunks.
    /// </summary>
    public static IReadOnlyList<DocumentChunk> Chunk(
        string text, IReadOnlyList<TextHeading>? headings = null, ChunkerOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (string.IsNullOrWhiteSpace(text))
        {
            return [];
        }
        // A byte order mark is no text.
        var lines = LineIndex.SplitLines(text[0] == '\uFEFF' ? text[1..] : text);
        return ChunkBuilder.Build(lines, Segments(lines, headings ?? []), options);
    }

    private static List<ChunkSegment> Segments(string[] lines, IReadOnlyList<TextHeading> headings)
    {
        // The empty "line" after a final line break is not a line of the document.
        var lastLine = lines.Length > 1 && lines[^1].Length == 0 ? lines.Length - 1 : lines.Length;
        var ordered = headings
            .Where(h => h.Line >= 1 && h.Line <= lastLine)
            .DistinctBy(h => h.Line)
            .OrderBy(h => h.Line)
            .ToArray();
        var segments = new List<ChunkSegment>();
        AddParagraphs(segments, lines, 1, ordered.Length == 0 ? lastLine : ordered[0].Line - 1, null, startsNewChunk: false);
        var open = new List<TextHeading>();
        for (var i = 0; i < ordered.Length; i++)
        {
            var heading = ordered[i];
            while (open.Count > 0 && open[^1].Level >= heading.Level)
            {
                open.RemoveAt(open.Count - 1);
            }
            open.Add(heading);
            var end = i + 1 < ordered.Length ? ordered[i + 1].Line - 1 : lastLine;
            AddParagraphs(segments, lines, heading.Line, end, [.. open.Select(h => h.Title)], startsNewChunk: heading.Level <= 2);
        }
        return segments;
    }

    /// <summary>One segment per paragraph. Blank lines stay with the paragraph before them, so the builder can merge neighbours.</summary>
    private static void AddParagraphs(
        List<ChunkSegment> segments, string[] lines, int start, int end, IReadOnlyList<string>? headingPath, bool startsNewChunk)
    {
        var segmentStart = start;
        for (var line = start + 1; line <= end; line++)
        {
            if (string.IsNullOrWhiteSpace(lines[line - 2]) && !string.IsNullOrWhiteSpace(lines[line - 1]))
            {
                segments.Add(new ChunkSegment(segmentStart, line - 1, headingPath, StartsNewChunk: startsNewChunk));
                startsNewChunk = false;
                segmentStart = line;
            }
        }
        if (segmentStart <= end)
        {
            segments.Add(new ChunkSegment(segmentStart, end, headingPath, StartsNewChunk: startsNewChunk));
        }
    }
}
