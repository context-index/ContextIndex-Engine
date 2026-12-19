// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Text;

/// <summary>Maps character offsets to 1-based line numbers.</summary>
public sealed class LineIndex
{
    private readonly int[] _lineStarts;

    /// <summary>Finds the line starts of a text.</summary>
    public LineIndex(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var starts = new List<int> { 0 };
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\n')
            {
                starts.Add(i + 1);
            }
        }
        _lineStarts = [.. starts];
        Length = text.Length;
    }

    /// <summary>Length of the text in characters.</summary>
    public int Length { get; }

    /// <summary>Number of lines.</summary>
    public int LineCount => _lineStarts.Length;

    /// <summary>1-based line number of a 0-based character offset.</summary>
    public int LineOf(int offset)
    {
        if (offset <= 0)
        {
            return 1;
        }
        var index = Array.BinarySearch(_lineStarts, offset);
        return index >= 0 ? index + 1 : ~index;
    }

    /// <summary>0-based offset of the start of a 1-based line.</summary>
    public int StartOf(int line) => _lineStarts[Math.Clamp(line - 1, 0, _lineStarts.Length - 1)];

    /// <summary>Splits text into lines without their terminators (<c>\r\n</c> and <c>\n</c>).</summary>
    public static string[] SplitLines(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
    }
}
