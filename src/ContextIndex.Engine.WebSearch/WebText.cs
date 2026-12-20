// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace ContextIndex.Engine.WebSearch;

/// <summary>Cleans text of strangers.</summary>
internal static partial class WebText
{
    /// <summary>Scripts and emoji need at most two invisible characters in a row; longer runs carry hidden text.</summary>
    private const int MaxJoiners = 2;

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
        var joiners = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            joiners = IsJoiner(rune) ? joiners + 1 : 0;
            if (!IsHidden(rune) && joiners <= MaxJoiners)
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
        // Direction overrides and isolates.
        >= 0x202A and <= 0x202E or >= 0x2066 and <= 0x2069 => true,
        // Zero-width space, word joiner, invisible operators, old format characters, byte order mark, soft hyphen.
        0x200B or (>= 0x2060 and <= 0x2064) or (>= 0x206A and <= 0x206F) or 0xFEFF or 0x00AD or 0x180E => true,
        // Letters without a shape, marks of annotations and of musical notes.
        0x115F or 0x1160 or 0x3164 or 0xFFA0 or (>= 0xFFF9 and <= 0xFFFB) or (>= 0x1D173 and <= 0x1D17A) => true,
        // Variation selectors, except the two of emoji, and tag characters: both can hold an invisible copy of any text.
        (>= 0xFE00 and <= 0xFE0D) or (>= 0xE0000 and <= 0xE01EF) => true,
        _ => Rune.GetUnicodeCategory(rune) == UnicodeCategory.Control,
    };

    /// <summary>Invisible but needed: the joiners and direction marks of scripts, the variation selectors of emoji.</summary>
    private static bool IsJoiner(Rune rune) => rune.Value is (>= 0x200C and <= 0x200F) or 0xFE0E or 0xFE0F;

    /// <summary>The text with a harmless bracket where a line starts like a numbered source (<c>[2]</c>).</summary>
    public static string WithoutSourceNumbers(string text) => SourceNumber().Replace(text, "$1［");

    [GeneratedRegex(@"(?<![^\n\r\u0085\u2028\u2029])([^\S\n\r\u0085\u2028\u2029]*)\[(?=\s*\d)", RegexOptions.CultureInvariant)]
    private static partial Regex SourceNumber();
}
