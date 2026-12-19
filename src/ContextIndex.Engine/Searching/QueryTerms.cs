// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Globalization;

namespace ContextIndex.Engine.Searching;

/// <summary>Splits a query into words where the stores' keyword indexes do: runs of letters, numbers and marks.</summary>
internal static class QueryTerms
{
    /// <summary>The words of a text.</summary>
    public static IReadOnlyList<string> Split(string text)
    {
        var terms = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var start = -1;
        for (var i = 0; i <= text.Length;)
        {
            var inWord = i < text.Length && IsWordCharacter(CharUnicodeInfo.GetUnicodeCategory(text, i));
            if (inWord && start < 0)
            {
                start = i;
            }
            else if (!inWord && start >= 0)
            {
                var term = text[start..i];
                if (seen.Add(term))
                {
                    terms.Add(term);
                }
                start = -1;
            }
            i += i + 1 < text.Length && char.IsSurrogatePair(text, i) ? 2 : 1;
        }
        return terms;
    }

    private static bool IsWordCharacter(UnicodeCategory category) => category
        is UnicodeCategory.UppercaseLetter or UnicodeCategory.LowercaseLetter or UnicodeCategory.TitlecaseLetter
        or UnicodeCategory.ModifierLetter or UnicodeCategory.OtherLetter
        or UnicodeCategory.DecimalDigitNumber or UnicodeCategory.LetterNumber or UnicodeCategory.OtherNumber
        or UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark
        or UnicodeCategory.PrivateUse;
}
