// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Globalization;
using System.Text;

namespace ContextIndex.Engine.Text;

/// <summary>
/// The place of an element in a JSON text: its parent and its member name or index. The pointer is only made when it is asked for, and once.
/// </summary>
internal sealed class JsonElementPath
{
    private readonly JsonElementPath? _parent;
    private readonly int _depth;
    private readonly int _keyStart;
    private readonly int _keyEnd;
    private readonly int _index;
    private string? _pointer;
    private bool _isExact;

    private JsonElementPath(JsonElementPath? parent, int keyStart, int keyEnd, int index)
    {
        _parent = parent;
        _depth = parent is null ? 0 : parent._depth + 1;
        _keyStart = keyStart;
        _keyEnd = keyEnd;
        _index = index;
    }

    /// <summary>The whole document.</summary>
    public static JsonElementPath Root() => new(null, -1, -1, -1);

    /// <summary>The member whose name is <c>text[keyStart..keyEnd)</c>, with its quotes.</summary>
    public JsonElementPath Member(int keyStart, int keyEnd) => new(this, keyStart, keyEnd, -1);

    /// <summary>The array element or JSON Lines record at <paramref name="index"/>.</summary>
    public JsonElementPath Item(int index) => new(this, -1, -1, index);

    /// <summary>The smallest element that contains both.</summary>
    public static JsonElementPath Common(JsonElementPath a, JsonElementPath b)
    {
        while (!ReferenceEquals(a, b))
        {
            if (a._depth >= b._depth)
            {
                a = a._parent!;
            }
            else
            {
                b = b._parent!;
            }
        }
        return a;
    }

    /// <summary>The JSON Pointer, or the one of the closest element around it that is not above <see cref="JsonPassage.MaxPointerLength"/>.</summary>
    public string Pointer(string text)
    {
        if (_pointer is not null)
        {
            return _pointer;
        }
        if (_parent is null)
        {
            _isExact = true;
            return _pointer = "";
        }
        // At most JsonOutline.MaxDepth calls deep.
        var parent = _parent.Pointer(text);
        if (_parent._isExact)
        {
            var pointer = new StringBuilder(parent).Append('/');
            if (_keyStart < 0)
            {
                pointer.Append(CultureInfo.InvariantCulture, $"{_index}");
            }
            else
            {
                AppendName(pointer, text.AsSpan(_keyStart + 1, _keyEnd - _keyStart - 2));
            }
            if (pointer.Length <= JsonPassage.MaxPointerLength)
            {
                _isExact = true;
                return _pointer = pointer.ToString();
            }
        }
        return _pointer = parent;
    }

    /// <summary>Resolves the escapes of a JSON string and writes the name with those of a pointer. Stops once the pointer is too long.</summary>
    private static void AppendName(StringBuilder pointer, ReadOnlySpan<char> name)
    {
        for (var i = 0; i < name.Length && pointer.Length <= JsonPassage.MaxPointerLength; i++)
        {
            var c = name[i];
            if (c == '\\' && i + 1 < name.Length)
            {
                (c, var length) = Unescape(name[i..]);
                i += length - 1;
            }
            switch (c)
            {
                case '~':
                    pointer.Append("~0");
                    break;
                case '/':
                    pointer.Append("~1");
                    break;
                default:
                    pointer.Append(c);
                    break;
            }
        }
    }

    /// <summary>
    /// The character of the escape at the start of <paramref name="escape"/> and its length. One that JSON does not know stays as it is written.
    /// </summary>
    private static (char Character, int Length) Unescape(ReadOnlySpan<char> escape) => escape[1] switch
    {
        '"' => ('"', 2),
        '\\' => ('\\', 2),
        '/' => ('/', 2),
        'b' => ('\b', 2),
        'f' => ('\f', 2),
        'n' => ('\n', 2),
        'r' => ('\r', 2),
        't' => ('\t', 2),
        'u' when escape.Length >= 6
            && ushort.TryParse(escape.Slice(2, 4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var code) => ((char)code, 6),
        _ => ('\\', 1),
    };
}
