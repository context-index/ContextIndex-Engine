// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Globalization;
using System.Text;

namespace ContextIndex.Engine.Embeddings.Onnx.Tokenizers;

/// <summary>
/// The words of GPT-2: what the ByteLevel pre-tokenizer with <c>use_regex</c> finds with the pattern
/// <c>'s|'t|'re|'ve|'m|'ll|'d| ?\p{L}+| ?\p{N}+| ?[^\s\p{L}\p{N}]+|\s+(?!\S)|\s+</c>.
/// </summary>
/// <remarks>
/// The pattern is fixed, so it is written out as one pass over the text. That is linear for every text and needs no time limit, and it looks at
/// whole characters: a .NET regular expression sees two surrogates instead of a letter outside the Basic Multilingual Plane.
/// </remarks>
internal static class ByteLevelWords
{
    private enum Kind
    {
        Letter,
        Number,
        Space,
        Other,
    }

    /// <summary>The words in order. Together they are the text.</summary>
    public static List<string> Split(string text)
    {
        var words = new List<string>();
        for (var start = 0; start < text.Length;)
        {
            var end = End(text, start);
            words.Add(text[start..end]);
            start = end;
        }
        return words;
    }

    private static int End(string text, int start)
    {
        var contraction = Contraction(text.AsSpan(start));
        if (contraction > 0) return start + contraction;

        var kind = KindAt(text, start, out var length);
        if (kind != Kind.Space) return RunEnd(text, start + length, kind);
        if (text[start] == ' ' && start + 1 < text.Length && KindAt(text, start + 1, out length) is var next and not Kind.Space)
            return RunEnd(text, start + 1 + length, next);

        // White space before a word leaves its last character to that word, unless it is the only one. White space is never a surrogate pair.
        var end = RunEnd(text, start + 1, Kind.Space);
        return end < text.Length && end - start > 1 ? end - 1 : end;
    }

    private static int Contraction(ReadOnlySpan<char> text)
    {
        if (text.Length < 2 || text[0] != '\'') return 0;
        if (text[1] is 's' or 't' or 'm' or 'd') return 2;
        return text.Length > 2 && (text[1], text[2]) is ('r', 'e') or ('v', 'e') or ('l', 'l') ? 3 : 0;
    }

    private static int RunEnd(string text, int position, Kind kind)
    {
        while (position < text.Length && KindAt(text, position, out var length) == kind) position += length;
        return position;
    }

    /// <summary>The kind of the character at a position. An unpaired surrogate counts as U+FFFD, which it becomes in UTF-8.</summary>
    private static Kind KindAt(string text, int position, out int length)
    {
        Rune.DecodeFromUtf16(text.AsSpan(position), out var rune, out length);
        if (Rune.IsWhiteSpace(rune)) return Kind.Space;
        return Rune.GetUnicodeCategory(rune) switch
        {
            UnicodeCategory.UppercaseLetter or UnicodeCategory.LowercaseLetter or UnicodeCategory.TitlecaseLetter
                or UnicodeCategory.ModifierLetter or UnicodeCategory.OtherLetter => Kind.Letter,
            UnicodeCategory.DecimalDigitNumber or UnicodeCategory.LetterNumber or UnicodeCategory.OtherNumber => Kind.Number,
            _ => Kind.Other,
        };
    }
}
