// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Text;

/// <summary>What a JSON value is.</summary>
internal enum JsonValueKind : byte
{
    Scalar,
    Object,
    Array,
}

/// <summary>
/// One value of a JSON text, in pre-order: its children follow it, and <see cref="Descendants"/> says how many nodes they take.
/// </summary>
/// <param name="Start">Index of the first character of the value.</param>
/// <param name="End">Index after the last character of the value.</param>
/// <param name="KeyStart">Index of the opening quote of the member name, or -1 for an array element or the root.</param>
/// <param name="KeyEnd">Index after the closing quote of the member name, or -1.</param>
/// <param name="Descendants">Nodes of the children and their children.</param>
/// <param name="Kind">Object, array or anything else.</param>
internal readonly record struct JsonNode(int Start, int End, int KeyStart, int KeyEnd, int Descendants, JsonValueKind Kind);

/// <summary>
/// Finds the values of a JSON text and where they are, without building them. Comments (<c>//</c>, <c>/* */</c>) and trailing commas are
/// accepted, as in JSONC files; anything else that is not JSON makes <see cref="TryRead"/> fail. Nesting deeper than
/// <see cref="MaxDepth"/> fails too, so a hostile text cannot exhaust the stack.
/// </summary>
internal static class JsonOutline
{
    public const int MaxDepth = 128;

    /// <summary>Reads the one value of <c>text[start..end]</c> (white space and comments around it allowed) into <paramref name="nodes"/>.</summary>
    public static bool TryRead(string text, int start, int end, List<JsonNode> nodes)
    {
        nodes.Clear();
        var reader = new Reader(text, end, nodes);
        var position = start;
        return reader.SkipSpace(ref position) && reader.Value(ref position, -1, -1, 0)
            && reader.SkipSpace(ref position) && position == end;
    }

    /// <summary>The node indices of the children of <paramref name="index"/>, in order.</summary>
    public static List<int> Children(List<JsonNode> nodes, int index)
    {
        var children = new List<int>();
        var last = index + nodes[index].Descendants;
        for (var child = index + 1; child <= last; child += nodes[child].Descendants + 1)
        {
            children.Add(child);
        }
        return children;
    }

    private readonly struct Reader(string text, int end, List<JsonNode> nodes)
    {
        public bool Value(ref int position, int keyStart, int keyEnd, int depth)
        {
            if (depth > MaxDepth || position >= end)
            {
                return false;
            }
            var index = nodes.Count;
            nodes.Add(default);
            var start = position;
            var kind = JsonValueKind.Scalar;
            bool read;
            switch (text[position])
            {
                case '{':
                    kind = JsonValueKind.Object;
                    read = Container(ref position, '}', members: true, depth);
                    break;
                case '[':
                    kind = JsonValueKind.Array;
                    read = Container(ref position, ']', members: false, depth);
                    break;
                case '"':
                    read = String(ref position);
                    break;
                case 't':
                    read = Literal(ref position, "true");
                    break;
                case 'f':
                    read = Literal(ref position, "false");
                    break;
                case 'n':
                    read = Literal(ref position, "null");
                    break;
                default:
                    read = Number(ref position);
                    break;
            }
            if (!read)
            {
                return false;
            }
            nodes[index] = new JsonNode(start, position, keyStart, keyEnd, nodes.Count - index - 1, kind);
            return true;
        }

        private bool Container(ref int position, char close, bool members, int depth)
        {
            position++;
            if (!SkipSpace(ref position))
            {
                return false;
            }
            if (position < end && text[position] == close)
            {
                position++;
                return true;
            }
            while (true)
            {
                var keyStart = -1;
                var keyEnd = -1;
                if (members)
                {
                    keyStart = position;
                    if (position >= end || text[position] != '"' || !String(ref position))
                    {
                        return false;
                    }
                    keyEnd = position;
                    if (!SkipSpace(ref position) || position >= end || text[position] != ':')
                    {
                        return false;
                    }
                    position++;
                    if (!SkipSpace(ref position))
                    {
                        return false;
                    }
                }
                if (!Value(ref position, keyStart, keyEnd, depth + 1) || !SkipSpace(ref position) || position >= end)
                {
                    return false;
                }
                if (text[position] == close)
                {
                    position++;
                    return true;
                }
                if (text[position] != ',')
                {
                    return false;
                }
                position++;
                if (!SkipSpace(ref position))
                {
                    return false;
                }
                // A trailing comma.
                if (position < end && text[position] == close)
                {
                    position++;
                    return true;
                }
            }
        }

        private bool String(ref int position)
        {
            for (var i = position + 1; i < end; i++)
            {
                var c = text[i];
                if (c == '"')
                {
                    position = i + 1;
                    return true;
                }
                if (c == '\\')
                {
                    i++;
                }
                else if (c < ' ')
                {
                    // A line break or a control character inside a string is no JSON.
                    return false;
                }
            }
            return false;
        }

        private bool Literal(ref int position, string literal)
        {
            if (end - position < literal.Length || !text.AsSpan(position, literal.Length).SequenceEqual(literal))
            {
                return false;
            }
            position += literal.Length;
            return true;
        }

        private bool Number(ref int position)
        {
            var i = position;
            var digits = false;
            while (i < end && text[i] is (>= '0' and <= '9') or '-' or '+' or '.' or 'e' or 'E')
            {
                digits |= char.IsAsciiDigit(text[i]);
                i++;
            }
            position = i;
            return digits;
        }

        /// <summary>Skips white space, a byte order mark and comments; false for a comment that does not end.</summary>
        public bool SkipSpace(ref int position)
        {
            while (position < end)
            {
                var c = text[position];
                if (c is ' ' or '\t' or '\n' or '\r' or '\uFEFF')
                {
                    position++;
                }
                else if (c == '/' && position + 1 < end && text[position + 1] == '/')
                {
                    var newline = text.AsSpan(position, end - position).IndexOf('\n');
                    position = newline < 0 ? end : position + newline + 1;
                }
                else if (c == '/' && position + 1 < end && text[position + 1] == '*')
                {
                    var close = text.AsSpan(position + 2, end - position - 2).IndexOf("*/");
                    if (close < 0)
                    {
                        return false;
                    }
                    position += close + 4;
                }
                else
                {
                    break;
                }
            }
            return true;
        }
    }
}
