// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Analyzers.Code.CSharp;

/// <summary>
/// Measures how deeply brackets and strings are nested inside interpolated strings. Roslyn reads such a string as one token and recursively.
/// Every place where one could begin is checked, also in comments and in text left out by <c>#if</c>, because where those end is not known
/// here.
/// </summary>
internal static class InterpolatedStrings
{
    private enum Part
    {
        /// <summary>The expression in braces, or a bracket in it.</summary>
        Bracket,
        Regular,
        Verbatim,
        Raw,
    }

    /// <param name="Part">What is open.</param>
    /// <param name="Close">The closing bracket.</param>
    /// <param name="Quotes">Of a raw string: the number of its quotation marks.</param>
    /// <param name="Dollars">The number of braces that begin an expression; 0 for a string without expressions.</param>
    private readonly record struct Frame(Part Part, char Close, int Quotes, int Dollars);

    /// <summary>
    /// How often the text may be read again on average, because a string is also checked by itself inside another one. Code never gets
    /// near it; without it, strings that are never closed would cost time that grows with the square of the text.
    /// </summary>
    private const int MaxRepeats = 32;

    /// <summary>
    /// True when an interpolated string has more than <paramref name="maximum"/> open brackets and strings at one place, or when finding
    /// out would take too long.
    /// </summary>
    public static bool AreDeeperThan(string text, int maximum, CancellationToken cancellationToken)
    {
        var left = ((long)MaxRepeats * text.Length) + 1_000_000;
        var open = new Stack<Frame>();
        for (var at = text.IndexOf('$'); at >= 0 && at < text.Length; at = text.IndexOf('$', at))
        {
            var position = at;
            if (OpenString(text, ref position) is not { } first)
            {
                at++;
                continue;
            }
            // The next search begins behind the quotation mark: a string inside this one is checked by itself as well.
            at = position;
            cancellationToken.ThrowIfCancellationRequested();
            open.Clear();
            open.Push(first);
            for (var count = 1; open.Count > 0 && position < text.Length; count++)
            {
                if ((count & 4095) == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }
                if (open.Peek().Part == Part.Bracket)
                {
                    ReadCode(text, ref position, open);
                }
                else
                {
                    ReadString(text, ref position, open);
                }
                if (open.Count > maximum)
                {
                    return true;
                }
            }
            left -= position - at;
            if (left < 0)
            {
                return true;
            }
        }
        return false;
    }

    private static void ReadString(string text, ref int position, Stack<Frame> open)
    {
        var frame = open.Peek();
        var c = text[position];
        if (c == '"')
        {
            var quotes = Run(text, position, '"');
            if (frame.Part == Part.Raw)
            {
                position += quotes;
                if (quotes >= frame.Quotes)
                {
                    open.Pop();
                }
            }
            else if (frame.Part == Part.Verbatim && quotes > 1)
            {
                position += 2;
            }
            else
            {
                position++;
                open.Pop();
            }
        }
        else if (c == '{' && frame.Dollars > 0)
        {
            var braces = Run(text, position, '{');
            position += braces;
            // Doubled braces are text, except in raw strings, where the number of dollar signs decides.
            if (frame.Part == Part.Raw ? braces >= frame.Dollars : braces % 2 == 1)
            {
                open.Push(new Frame(Part.Bracket, '}', 0, 0));
            }
        }
        else if (c == '\\' && frame.Part == Part.Regular)
        {
            position += 2;
        }
        else if (c == '\n' && frame.Part == Part.Regular)
        {
            // Not closed on its line.
            open.Pop();
        }
        else
        {
            position++;
        }
    }

    private static void ReadCode(string text, ref int position, Stack<Frame> open)
    {
        var c = text[position];
        if (c is '$' or '@' or '"' && OpenString(text, ref position) is { } opened)
        {
            open.Push(opened);
            return;
        }
        if (c == '\'' && position + 2 < text.Length)
        {
            // A character: '"', '\'' or '('. A lone mark is passed over.
            var length = text[position + 1] == '\\' ? 4 : 3;
            position += position + length <= text.Length && text[position + length - 1] == '\'' ? length : 1;
            return;
        }
        if (c == '/' && position + 1 < text.Length && text[position + 1] is '/' or '*')
        {
            var isLine = text[position + 1] == '/';
            var end = text.IndexOf(isLine ? "\n" : "*/", position + 2, StringComparison.Ordinal);
            position = end < 0 ? text.Length : end + (isLine ? 1 : 2);
            return;
        }
        position++;
        switch (c)
        {
            case '(' or '[' or '{':
                open.Push(new Frame(Part.Bracket, c == '(' ? ')' : c == '[' ? ']' : '}', 0, 0));
                break;
            case ')' or ']' when open.Peek().Close == c:
                open.Pop();
                break;
            case '}':
                // Also ends brackets that were left open.
                while (open.Pop().Close != '}')
                {
                }
                break;
        }
    }

    /// <summary>The string that begins here, with the position behind its first quotation marks; null when none does.</summary>
    private static Frame? OpenString(string text, ref int position)
    {
        var at = position;
        var dollars = 0;
        var isVerbatim = false;
        for (; at < text.Length && text[at] is '$' or '@'; at++)
        {
            dollars += text[at] == '$' ? 1 : 0;
            isVerbatim |= text[at] == '@';
        }
        if (at >= text.Length || text[at] != '"')
        {
            return null;
        }
        var quotes = Run(text, at, '"');
        if (!isVerbatim && quotes >= 3)
        {
            position = at + quotes;
            return new Frame(Part.Raw, '\0', quotes, dollars);
        }
        position = at + 1;
        return new Frame(isVerbatim ? Part.Verbatim : Part.Regular, '\0', 1, dollars);
    }

    private static int Run(string text, int position, char c)
    {
        var length = text.AsSpan(position).IndexOfAnyExcept(c);
        return length < 0 ? text.Length - position : length;
    }
}
