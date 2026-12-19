// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace ContextIndex.Engine.Chat;

/// <summary>Puts untrusted text into a prompt so that it stays data.</summary>
internal static partial class PromptText
{
    private const string CutMark = "\n[cut]";

    /// <summary>The unpredictable end of a source element: a text in it cannot close it.</summary>
    public static string NewBoundary() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8));

    /// <summary>
    /// Takes the effect from everything that looks like a delimiter of the prompt or a control token of a chat template, and removes
    /// characters a reader does not see. Removing comes first: a control character inside a token must not hide it.
    /// </summary>
    public static string Neutralize(string text)
    {
        var visible = new StringBuilder(text.Length);
        foreach (var rune in text.EnumerateRunes())
        {
            if (!IsHidden(rune))
            {
                visible.Append(rune.ToString());
            }
        }
        return ControlLike().Replace(visible.ToString(), match => match.Value[0] == '<' ? "‹" + match.Value[1..] : "［" + match.Value[1..]);
    }

    /// <summary>The text as the value of an attribute of a source element.</summary>
    public static string Attribute(string text) =>
        Cut(Neutralize(text).ReplaceLineEndings(" ").Replace('"', '\'').Replace('<', '‹').Replace('>', '›'), 300);

    /// <summary>At most <paramref name="length"/> UTF-16 code units, without half a surrogate pair.</summary>
    public static string Cut(string text, int length)
    {
        if (text.Length <= length)
        {
            return text;
        }
        return text[..(length > 0 && char.IsHighSurrogate(text[length - 1]) ? length - 1 : length)];
    }

    /// <summary>The longest beginning with at most <paramref name="tokens"/> tokens, marked when something is missing.</summary>
    public static string CutToTokens(string text, int tokens, Func<string, int> count)
    {
        // No tokenizer needs fewer tokens than one for 32 code units of ordinary text; this bounds the work for a huge text.
        var start = Cut(text, (int)Math.Min(int.MaxValue, Math.Max(0L, tokens) * 32));
        if (start.Length == text.Length && count(text) <= tokens)
        {
            return text;
        }
        var (fits, tooLong) = (0, start.Length + 1);
        while (tooLong - fits > 1)
        {
            var middle = fits + ((tooLong - fits) / 2);
            if (count(Cut(start, middle) + CutMark) <= tokens)
            {
                fits = middle;
            }
            else
            {
                tooLong = middle;
            }
        }
        return Cut(start, fits) + CutMark;
    }

    private static bool IsHidden(Rune rune) => rune.Value switch
    {
        '\n' or '\t' => false,
        // Direction overrides and isolates show a text in another order than the model reads it. The marks U+200E, U+200F stay.
        >= 0x202A and <= 0x202E or >= 0x2066 and <= 0x2069 => true,
        // Zero-width space, word joiner, byte order mark, soft hyphen; the joiners U+200C, U+200D belong to scripts and emoji.
        0x200B or 0x2060 or 0xFEFF or 0x00AD => true,
        // Tag characters: an invisible copy of ASCII.
        >= 0xE0000 and <= 0xE007F => true,
        _ => Rune.GetUnicodeCategory(rune) == UnicodeCategory.Control,
    };

    [GeneratedRegex(
        @"<(?=\s*/?\s*(?:source|system|instructions?|user|assistant|human|im_start|im_end|start_of_turn|end_of_turn|start_of_image|think|tools?\b|tool_|function|bos>|eos>|pad>|unk>|s>|\||｜|<\s*/?\s*sys))"
        + @"|\[(?=\s*/?\s*(?:INST|SYSTEM_PROMPT|AVAILABLE_TOOLS|TOOL_CALLS|TOOL_RESULTS|TOOL_CONTENT|ARGS|CALL_ID|THINK)\s*\])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ControlLike();
}
