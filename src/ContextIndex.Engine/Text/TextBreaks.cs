// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Globalization;

namespace ContextIndex.Engine.Text;

/// <summary>Finds places where text can be cut without damaging it, in any script.</summary>
internal static class TextBreaks
{
    /// <summary>Contiguous slices of at most <paramref name="max"/> characters; their concatenation is the text.</summary>
    public static IEnumerable<string> Split(string text, int max)
    {
        var start = 0;
        while (text.Length - start > max)
        {
            var length = Find(text.AsSpan(start), max);
            yield return text.Substring(start, length);
            start += length;
        }
        if (start < text.Length)
        {
            yield return text[start..];
        }
    }

    /// <summary>
    /// The length of the first slice of a text that is longer than <paramref name="max"/>. Searched in the second half of the allowed size:
    /// after the last line break, else after the last sentence, else after the last white space, else between two characters.
    /// </summary>
    public static int Find(ReadOnlySpan<char> text, int max)
    {
        var half = Math.Max(1, max / 2);
        var newline = text[..max].LastIndexOf('\n') + 1;
        if (newline >= half)
        {
            return newline;
        }
        var word = 0;
        for (var i = max; i >= half; i--)
        {
            // A mark after a space belongs to the space (Arabic marks are written on a space to show them alone).
            if (!char.IsWhiteSpace(text[i - 1]) || IsMark(text[i]))
            {
                continue;
            }
            if (word == 0)
            {
                word = i;
            }
            if (i >= 2 && IsSentenceEnd(text[i - 2]))
            {
                return i;
            }
        }
        if (word > 0)
        {
            return word;
        }
        // Chinese and Japanese end a sentence without a space.
        for (var i = max; i >= half; i--)
        {
            if (text[i - 1] is '\u3002' or '\uFF01' or '\uFF1F')
            {
                return i;
            }
        }
        return CharacterBoundary(text, max);
    }

    /// <summary>The last boundary between user-perceived characters at or before <paramref name="max"/>.</summary>
    private static int CharacterBoundary(ReadOnlySpan<char> text, int max)
    {
        var position = 0;
        while (position < max)
        {
            var length = StringInfo.GetNextTextElementLength(text[position..]);
            if (position + length > max)
            {
                break;
            }
            position += length;
        }
        if (position > 0)
        {
            return position;
        }
        // One "character" longer than the maximum (a letter with thousands of marks): only surrogate pairs stay whole.
        return char.IsHighSurrogate(text[max - 1]) ? max - 1 : max;
    }

    private static bool IsMark(char c) => CharUnicodeInfo.GetUnicodeCategory(c)
        is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark;

    // Also the Arabic question mark (U+061F), the Arabic full stop (U+06D4), the danda (U+0964) and the ellipsis.
    private static bool IsSentenceEnd(char c) => c is '.' or '!' or '?' or '\u061F' or '\u06D4' or '\u0964' or '\u2026';
}
