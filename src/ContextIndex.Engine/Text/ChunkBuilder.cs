// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Text;

/// <summary>A contiguous line range that should preferably stay together.</summary>
/// <param name="StartLine">1-based first line (inclusive).</param>
/// <param name="EndLine">1-based last line (inclusive).</param>
/// <param name="HeadingPath">Headings above the segment, outermost first.</param>
/// <param name="Atomic">When true the segment is not cut at its blank lines, only where it exceeds the maximum (code fences, tables).</param>
/// <param name="StartsNewChunk">When true the segment is never merged with the preceding one (a main heading).</param>
public sealed record ChunkSegment(
    int StartLine, int EndLine, IReadOnlyList<string>? HeadingPath = null, bool Atomic = false, bool StartsNewChunk = false);

/// <summary>
/// Builds chunks with exact line provenance. Small consecutive segments are merged up to the target size; oversized segments are split at
/// blank lines, then at line boundaries. The result depends only on the input: the same text and settings give the same ordinals, texts
/// and text hashes, so a passage can be found again after a rebuild.
/// </summary>
public static class ChunkBuilder
{
    /// <summary>Cuts a text into passages at the given sections.</summary>
    public static IReadOnlyList<DocumentChunk> Build(
        IReadOnlyList<string> lines, IReadOnlyList<ChunkSegment> segments, ChunkerOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(lines);
        ArgumentNullException.ThrowIfNull(segments);
        options ??= ChunkerOptions.Default;
        var chunks = new List<DocumentChunk>();
        if (lines.Count == 0)
        {
            return chunks;
        }
        var target = options.EffectiveTarget;
        var max = options.EffectiveMax;
        var pieces = new List<ChunkSegment>();
        foreach (var segment in segments.OrderBy(s => s.StartLine))
        {
            var start = Math.Clamp(segment.StartLine, 1, lines.Count);
            var end = Math.Clamp(segment.EndLine, start, lines.Count);
            var normalized = segment with { StartLine = start, EndLine = end };
            if (Length(lines, start, end) <= max)
            {
                pieces.Add(normalized);
            }
            else
            {
                pieces.AddRange(Split(lines, normalized, target, max));
            }
        }

        ChunkSegment? current = null;
        var currentLength = 0;
        foreach (var piece in pieces)
        {
            if (current is not null)
            {
                if (!piece.StartsNewChunk && OnlyBlankBetween(lines, current.EndLine, piece.StartLine))
                {
                    var merged = currentLength + Length(lines, current.EndLine + 1, piece.EndLine);
                    if (merged <= target)
                    {
                        current = current with { EndLine = piece.EndLine };
                        currentLength = merged;
                        continue;
                    }
                }
                Emit(lines, current, options, chunks);
            }
            current = piece;
            currentLength = Length(lines, piece.StartLine, piece.EndLine);
        }
        if (current is not null)
        {
            Emit(lines, current, options, chunks);
        }
        return chunks;
    }

    private static IEnumerable<ChunkSegment> Split(IReadOnlyList<string> lines, ChunkSegment segment, int target, int max)
    {
        var start = segment.StartLine;
        var size = 0;
        var lastBlank = -1;
        for (var line = segment.StartLine; line <= segment.EndLine; line++)
        {
            var length = lines[line - 1].Length + 1;
            if (size + length > max && line > start)
            {
                var cut = lastBlank > start && !segment.Atomic ? lastBlank : line - 1;
                yield return Part(segment, start, cut);
                start = cut + 1;
                size = Length(lines, start, line);
                lastBlank = -1;
                continue;
            }
            size += length;
            if (string.IsNullOrWhiteSpace(lines[line - 1]) && size >= target / 2)
            {
                lastBlank = line;
            }
        }
        if (start <= segment.EndLine)
        {
            yield return Part(segment, start, segment.EndLine);
        }
    }

    private static ChunkSegment Part(ChunkSegment segment, int start, int end) =>
        segment with { StartLine = start, EndLine = end, StartsNewChunk = start == segment.StartLine && segment.StartsNewChunk };

    private static void Emit(IReadOnlyList<string> lines, ChunkSegment segment, ChunkerOptions options, List<DocumentChunk> chunks)
    {
        // Blank lines around the text are dropped; the line range stays exact.
        var start = segment.StartLine;
        var end = segment.EndLine;
        while (start < end && string.IsNullOrWhiteSpace(lines[start - 1]))
        {
            start++;
        }
        while (end > start && string.IsNullOrWhiteSpace(lines[end - 1]))
        {
            end--;
        }
        var text = string.Join('\n', Enumerable.Range(start - 1, end - start + 1).Select(i => lines[i]));
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }
        if (!options.SplitLongLines || text.Length <= options.EffectiveMax)
        {
            Add(text, start, end);
            return;
        }
        var line = start;
        foreach (var part in TextBreaks.Split(text, options.EffectiveMax))
        {
            var breaks = part.AsSpan().Count('\n');
            if (!string.IsNullOrWhiteSpace(part))
            {
                Add(part, line, Math.Max(line, line + breaks - (part.EndsWith('\n') ? 1 : 0)));
            }
            line += breaks;
        }

        void Add(string chunk, int first, int last) => chunks.Add(new DocumentChunk(chunks.Count, chunk)
        {
            Lines = options.LineNumbers ? new LineRange(first, last) : null,
            HeadingPath = segment.HeadingPath,
        });
    }

    /// <summary>True when segments are adjacent or separated only by blank lines (paragraph gaps).</summary>
    private static bool OnlyBlankBetween(IReadOnlyList<string> lines, int previousEnd, int nextStart)
    {
        for (var line = previousEnd + 1; line < nextStart; line++)
        {
            if (!string.IsNullOrWhiteSpace(lines[line - 1]))
            {
                return false;
            }
        }
        return nextStart > previousEnd;
    }

    /// <summary>Characters of the lines, one line break each.</summary>
    private static int Length(IReadOnlyList<string> lines, int start, int end)
    {
        var total = 0;
        for (var line = start; line <= end; line++)
        {
            total += lines[line - 1].Length + 1;
        }
        return total;
    }
}
