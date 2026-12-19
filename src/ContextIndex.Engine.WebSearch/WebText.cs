// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Globalization;
using System.Text;

namespace ContextIndex.Engine.WebSearch;

/// <summary>Cleans text of strangers.</summary>
internal static class WebText
{
    /// <summary>One line without hidden characters, cut to a length; null when nothing is left.</summary>
    public static UntrustedText? Line(string? text, int maxLength)
    {
        // Cut first, so that a huge text costs no work; four times leaves room for what is removed.
        var words = RemoveHidden(Cut(text ?? "", maxLength * 4)).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return words.Length == 0 ? null : new UntrustedText(Cut(string.Join(' ', words), maxLength));
    }

    /// <summary>Removes characters a reader does not see, so that nobody hides text in them. Line breaks and tabs stay.</summary>
    public static string RemoveHidden(string text)
    {
        var visible = new StringBuilder(text.Length);
        Span<char> units = stackalloc char[2];
        foreach (var rune in text.EnumerateRunes())
        {
            if (!IsHidden(rune))
            {
                visible.Append(units[..rune.EncodeToUtf16(units)]);
            }
        }
        return visible.ToString();
    }

    /// <summary>At most <paramref name="length"/> UTF-16 code units, without half a surrogate pair.</summary>
    public static string Cut(string text, int length) =>
        text.Length <= length ? text : text[..(length > 0 && char.IsHighSurrogate(text[length - 1]) ? length - 1 : length)];

    private static bool IsHidden(Rune rune) => rune.Value switch
    {
        '\n' or '\t' => false,
        // Direction overrides and isolates; the marks U+200E and U+200F and the joiners U+200C and U+200D belong to scripts and stay.
        >= 0x202A and <= 0x202E or >= 0x2066 and <= 0x2069 => true,
        0x200B or 0x2060 or 0xFEFF or 0x00AD => true,
        // Tag characters: an invisible copy of ASCII.
        >= 0xE0000 and <= 0xE007F => true,
        _ => Rune.GetUnicodeCategory(rune) == UnicodeCategory.Control,
    };
}
