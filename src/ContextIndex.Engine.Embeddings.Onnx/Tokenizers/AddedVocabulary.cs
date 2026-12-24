// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Globalization;
using System.Text;

namespace ContextIndex.Engine.Embeddings.Onnx.Tokenizers;

/// <summary>One entry of <c>added_tokens</c>.</summary>
/// <param name="Content">The text of the token.</param>
/// <param name="Id">Its id.</param>
/// <param name="TakesSpaceBefore"><c>lstrip</c>: white space before the token belongs to it, as for <c>&lt;mask&gt;</c> of RoBERTa.</param>
/// <param name="TakesSpaceAfter"><c>rstrip</c>: white space after the token belongs to it.</param>
/// <param name="WholeWord"><c>single_word</c>: only when no letter or digit touches the token.</param>
internal readonly record struct AddedToken(string Content, int Id, bool TakesSpaceBefore = false, bool TakesSpaceAfter = false, bool WholeWord = false);

/// <summary>Splits a text at added tokens: the leftmost, then the longest match, with the flags of the token, as in the reference.</summary>
internal sealed class AddedVocabulary
{
    private readonly Dictionary<char, AddedToken[]> byFirstChar;

    public AddedVocabulary(IEnumerable<AddedToken> tokens)
    {
        byFirstChar = tokens.Where(token => token.Content.Length > 0).GroupBy(token => token.Content[0])
            .ToDictionary(group => group.Key, group => group.OrderByDescending(token => token.Content.Length).ToArray());
    }

    /// <summary>Segments of plain text (id -1) and added tokens (their id), in order.</summary>
    public IEnumerable<(string Text, int Id)> Split(string text)
    {
        var start = 0;
        var (spaceStart, spaceEnd) = (0, 0);
        for (var i = 0; byFirstChar.Count > 0 && i < text.Length;)
        {
            if (!byFirstChar.TryGetValue(text[i], out var candidates) || Longest(candidates, text.AsSpan(i)) is not { } token)
            {
                i++;
                continue;
            }
            var from = i;
            var to = i + token.Content.Length;
            i = to;
            if (token.WholeWord && (EndsWithWord(text.AsSpan(0, from)) || StartsWithWord(text.AsSpan(to)))) continue;
            if (token.TakesSpaceBefore)
            {
                while (from > start && char.IsWhiteSpace(text[from - 1])) from--;
            }
            if (token.TakesSpaceAfter)
            {
                // A run of white space is measured once, also when it consists of tokens itself.
                if (to < spaceStart || to > spaceEnd)
                {
                    (spaceStart, spaceEnd) = (to, to);
                    while (spaceEnd < text.Length && char.IsWhiteSpace(text[spaceEnd])) spaceEnd++;
                }
                to = spaceEnd;
            }
            if (start < from) yield return (text[start..from], -1);
            yield return (token.Content, token.Id);
            start = to;
        }
        if (start < text.Length) yield return (text[start..], -1);
    }

    private static AddedToken? Longest(AddedToken[] candidates, ReadOnlySpan<char> text)
    {
        foreach (var token in candidates)
        {
            if (text.StartsWith(token.Content, StringComparison.Ordinal)) return token;
        }
        return null;
    }

    private static bool StartsWithWord(ReadOnlySpan<char> text)
    {
        Rune.DecodeFromUtf16(text, out var rune, out _);
        return text.Length > 0 && IsWord(rune);
    }

    private static bool EndsWithWord(ReadOnlySpan<char> text)
    {
        Rune.DecodeLastFromUtf16(text, out var rune, out _);
        return text.Length > 0 && IsWord(rune);
    }

    /// <summary><c>\w</c>: letters, marks, digits, connecting punctuation and the two joiners.</summary>
    private static bool IsWord(Rune rune) => Rune.IsLetter(rune) || rune.Value is 0x200C or 0x200D
        || Rune.GetUnicodeCategory(rune) is UnicodeCategory.DecimalDigitNumber or UnicodeCategory.LetterNumber or UnicodeCategory.ConnectorPunctuation
            or UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark;
}
