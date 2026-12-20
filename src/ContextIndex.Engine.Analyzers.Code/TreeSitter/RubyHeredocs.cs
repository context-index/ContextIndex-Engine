// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Analyzers.Code.TreeSitter;

/// <summary>
/// Refuses a Ruby file before it is parsed when it has a heredoc name of more than <see cref="MaxNameLength"/> characters. The scanner of the
/// Ruby grammar in TreeSitter keeps the length of every open heredoc name in one byte of its saved state. A longer name does not fit, and on
/// Linux and macOS, where the grammar keeps its C assertions, reading the state back ends the process (SIGABRT). That cannot be caught.
/// </summary>
/// <remarks>
/// The check takes names as the scanner does: after <c>&lt;&lt;</c>, <c>&lt;&lt;-</c> or <c>&lt;&lt;~</c> either letters, digits and
/// <c>_</c>, or everything up to the same quote (<c>'</c>, <c>"</c> or <c>`</c>), also across lines, or up to the end of the file. It looks at
/// every <c>&lt;&lt;</c>, also in strings and comments, because the parser tries every token while it recovers from an error. Every character
/// outside ASCII counts as a letter. So it may refuse a file that the grammar would read, never the other way round. Each character is looked
/// at a few times at most: a name without quotes ends at the next <c>&lt;</c>, and a quoted name ends at the next quote of its kind.
/// </remarks>
internal static class RubyHeredocs
{
    /// <summary>Characters of one heredoc name. A pair of surrogates is one character, as for the scanner.</summary>
    public const int MaxNameLength = 255;

    public static void Check(string kind, string text, CancellationToken cancellationToken)
    {
        var count = 0;
        for (var at = text.IndexOf("<<", StringComparison.Ordinal); at >= 0; at = text.IndexOf("<<", at + 1, StringComparison.Ordinal))
        {
            if ((++count & 4095) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }
            var start = at + 2;
            if (start < text.Length && text[start] is '-' or '~')
            {
                start++;
            }
            if (IsLongerThanLimit(text, start))
            {
                throw Refusals.TooComplex(kind, "HeredocName", MaxNameLength);
            }
        }
    }

    /// <summary>Counts at most one character more than the limit.</summary>
    private static bool IsLongerThanLimit(string text, int start)
    {
        if (start >= text.Length)
        {
            return false;
        }
        var quote = text[start];
        var isQuoted = quote is '\'' or '"' or '`';
        var length = 0;
        for (var i = isQuoted ? start + 1 : start; i < text.Length; i++)
        {
            var character = text[i];
            if (isQuoted ? character == quote : !IsNameCharacter(character))
            {
                return false;
            }
            if (!char.IsLowSurrogate(character) || !char.IsHighSurrogate(text[i - 1]))
            {
                if (++length > MaxNameLength)
                {
                    return true;
                }
            }
        }
        return false;
    }

    private static bool IsNameCharacter(char character) => character == '_' || char.IsAsciiLetterOrDigit(character) || character > '\u007F';
}
