// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Globalization;
using System.Text;

namespace ContextIndex.Engine.Text;

/// <summary>
/// The normalisation of keyword-search text. It is applied alike to the text a chunk is indexed with and to the words of a query, so
/// Arabic words match with and without their optional marks in every store.
/// <para><b>Removed:</b> the combining marks of the Arabic blocks (harakat, tanween, shadda, sukun, superscript alef, Quranic signs) and
/// the tatweel. A hamza or madda written as a combining mark is joined to the letter before it where Unicode has that letter.</para>
/// <para><b>Kept:</b> every letter, also the forms that distinguish words (alef with and without hamza, alef maqsura and yeh, teh marbuta
/// and heh), and the marks of every other script.</para>
/// </summary>
public static class KeywordText
{
    /// <summary>Returns the text without Arabic marks and tatweel; the same instance when it has none.</summary>
    public static string Normalize(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var i = 0;
        while (i < text.Length && !IsArabicMark(text[i]))
        {
            i++;
        }
        if (i == text.Length)
        {
            return text;
        }
        var result = new StringBuilder(text.Length).Append(text, 0, i);
        for (; i < text.Length; i++)
        {
            var c = text[i];
            if (!IsArabicMark(c))
            {
                result.Append(c);
                continue;
            }
            // Madda above, hamza above, hamza below: part of the letter when Unicode has the composed one. Normalize throws on lone
            // surrogates and on U+FFFE.
            if (c is >= '\u0653' and <= '\u0655' && result.Length > 0 && !char.IsSurrogate(result[^1]) && result[^1] != '\uFFFE'
                && new string([result[^1], c]).Normalize(NormalizationForm.FormC) is { Length: 1 } letter)
            {
                result[^1] = letter[0];
            }
        }
        return result.ToString();
    }

    /// <summary>The tatweel, or a nonspacing mark of the Arabic blocks (Arabic, Supplement, Extended-A and -B).</summary>
    private static bool IsArabicMark(char c) =>
        c == '\u0640'
        || (c is (>= '\u0610' and <= '\u06FF') or (>= '\u0750' and <= '\u077F') or (>= '\u0870' and <= '\u08FF')
            && CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark);
}
