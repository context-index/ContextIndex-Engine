// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Text;
using System.Text.RegularExpressions;

namespace ContextIndex.Engine.Text;

/// <summary>
/// Composes <see cref="DocumentChunk.SearchText"/>, the input of the keyword index: title, headings, the words of the path, the text and
/// the parts of its identifiers (so <c>CustomerId</c> is found by "customer"), normalised with <see cref="KeywordText"/>.
/// </summary>
public static partial class ChunkSearchText
{
    private const int MaxIdentifiers = 2000;
    private const int OverlapLength = 200;

    /// <summary>
    /// Sets the search text of every chunk of a document, in order. Only the first chunk carries the words of <paramref name="path"/>.
    /// </summary>
    /// <param name="chunks">The chunks of one document; enumerated lazily.</param>
    /// <param name="title">The document title.</param>
    /// <param name="path">A '/'-separated path, or null for documents that have none.</param>
    /// <param name="overlap">
    /// Also index the last words of the previous chunk, for chunks that are exact slices (<see cref="StreamingTextChunker"/>): a phrase
    /// across the boundary is then found. A search for one of those words then also returns this chunk, whose text does not contain it,
    /// so the engine's own pipeline does not use it.
    /// </param>
    public static IEnumerable<DocumentChunk> Apply(
        IEnumerable<DocumentChunk> chunks, string? title, string? path = null, bool overlap = false)
    {
        ArgumentNullException.ThrowIfNull(chunks);
        return ApplyCore();

        IEnumerable<DocumentChunk> ApplyCore()
        {
            string? previous = null;
            foreach (var chunk in chunks)
            {
                var text = overlap && previous is not null ? Tail(previous) + "\n" + chunk.Text : chunk.Text;
                previous = chunk.Text;
                yield return chunk with { SearchText = Build(text, title, chunk.HeadingPath, chunk.Ordinal == 0 ? path : null) };
            }
        }
    }

    /// <summary>The search text of one chunk.</summary>
    public static string Build(string text, string? title = null, IReadOnlyList<string>? headingPath = null, string? path = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        var result = new StringBuilder(text.Length + 128);
        if (!string.IsNullOrWhiteSpace(title))
        {
            result.Append(title).Append('\n');
        }
        if (headingPath is { Count: > 0 })
        {
            result.AppendJoin(" > ", headingPath).Append('\n');
        }
        if (path is not null)
        {
            result.Append(path.Replace('/', ' ').Replace('_', ' ').Replace('-', ' ')).Append('\n');
        }
        result.Append(text);
        var identifiers = new HashSet<string>(StringComparer.Ordinal);
        foreach (var match in Identifier().EnumerateMatches(text))
        {
            var words = SplitIdentifier(text.AsSpan(match.Index, match.Length));
            if (words.Contains(' ') && identifiers.Count < MaxIdentifiers)
            {
                identifiers.Add(words);
            }
        }
        if (identifiers.Count > 0)
        {
            result.Append('\n').AppendJoin(' ', identifiers);
        }
        return KeywordText.Normalize(result.ToString());
    }

    /// <summary>The lower-case words of a PascalCase, camelCase or snake_case identifier; empty when it has no inner boundary.</summary>
    private static string SplitIdentifier(ReadOnlySpan<char> identifier)
    {
        var hasBoundary = false;
        for (var i = 1; i < identifier.Length && !hasBoundary; i++)
        {
            hasBoundary = identifier[i] == '_' || (char.IsUpper(identifier[i]) && char.IsLower(identifier[i - 1]));
        }
        if (!hasBoundary)
        {
            return "";
        }
        var words = new StringBuilder(identifier.Length + 8);
        for (var i = 0; i < identifier.Length; i++)
        {
            var c = identifier[i];
            if (c == '_')
            {
                words.Append(' ');
                continue;
            }
            var startsWord = i > 0 && char.IsUpper(c)
                && (char.IsLower(identifier[i - 1])
                    || (i + 1 < identifier.Length && char.IsLower(identifier[i + 1]) && char.IsUpper(identifier[i - 1])));
            if (startsWord)
            {
                words.Append(' ');
            }
            words.Append(char.ToLowerInvariant(c));
        }
        return words.ToString().Trim();
    }

    /// <summary>The last words of a text, about 200 characters.</summary>
    private static string Tail(string text)
    {
        if (text.Length <= OverlapLength)
        {
            return text;
        }
        var start = text.Length - OverlapLength;
        var space = text.IndexOfAny([' ', '\n', '\t'], start);
        if (space >= 0 && space < text.Length - 1)
        {
            return text[(space + 1)..];
        }
        return text[(char.IsLowSurrogate(text[start]) ? start + 1 : start)..];
    }

    [GeneratedRegex("[A-Za-z_][A-Za-z0-9_]{2,}")]
    private static partial Regex Identifier();
}
