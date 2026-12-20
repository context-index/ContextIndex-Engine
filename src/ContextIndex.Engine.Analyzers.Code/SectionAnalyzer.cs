// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Analyzers.Code;

/// <summary>
/// Configuration and manifests in lines: the tables of TOML (<c>Cargo.toml</c>, <c>pyproject.toml</c>), the sections of INI files and the
/// blocks of <c>go.mod</c>.
/// </summary>
internal sealed class SectionAnalyzer(CodeAnalyzerOptions options) : CodeAnalyzer("sections", "1", options, "toml", "ini", "gomod")
{
    private static readonly string[] Comments = ["#", ";"];

    protected override void Read(string kind, string text, Outline outline, CancellationToken cancellationToken)
    {
        var section = "";
        string? openString = null;
        for (var line = 1; line <= outline.LineCount; line++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var trimmed = outline.Line(line).Trim();
            if (kind == "gomod")
            {
                ReadGoLine(outline, line, trimmed);
                continue;
            }
            if (openString is not null)
            {
                openString = trimmed.Contains(openString, StringComparison.Ordinal) ? null : openString;
                continue;
            }
            if (trimmed.IsEmpty || trimmed[0] is '#' or ';')
            {
                continue;
            }
            if (trimmed[0] == '[')
            {
                if (TableName(kind, trimmed) is { Length: > 0 } name)
                {
                    section = name;
                    var level = kind == "toml" ? Math.Min(Outline.MaxLevel, 1 + name.AsSpan().Count('.')) : 1;
                    outline.Add(outline.WithLeading(line, Comments), level, name);
                }
                continue;
            }
            if (kind == "toml")
            {
                openString = OpenString(trimmed);
                if (outline.Title is null && section is "package" or "project" or "tool.poetry" && Value(trimmed, "name") is { Length: > 0 } name)
                {
                    outline.Title ??= Outline.Clean(name);
                }
            }
        }
    }

    private static void ReadGoLine(Outline outline, int line, ReadOnlySpan<char> text)
    {
        if (text.StartsWith("module "))
        {
            outline.Title ??= Outline.Clean(text[7..].Trim().Trim('"').ToString());
            outline.Add(line, 1, text.ToString());
        }
        else if (text.EndsWith("(") && text.IndexOfAny(" (") is > 0 and var end)
        {
            outline.Add(line, 1, text[..end].ToString());
        }
    }

    /// <summary>The name of a table or section; null for the values of a list that stand on lines of their own.</summary>
    private static string? TableName(string kind, ReadOnlySpan<char> line)
    {
        var end = kind == "toml" ? line.IndexOf(']') : line.LastIndexOf(']');
        if (end < 1)
        {
            return null;
        }
        var behind = line[end..].TrimStart(']').TrimStart();
        return kind == "toml" && !behind.IsEmpty && behind[0] != '#' ? null : line[..end].Trim("[] ").ToString();
    }

    /// <summary>The mark of a string that begins on this line and does not end on it.</summary>
    private static string? OpenString(ReadOnlySpan<char> line) =>
        line.Count("\"\"\"") % 2 == 1 ? "\"\"\"" : line.Count("'''") % 2 == 1 ? "'''" : null;

    private static string? Value(ReadOnlySpan<char> line, string key)
    {
        var equals = line.IndexOf('=');
        if (equals < 0 || !line[..equals].Trim().SequenceEqual(key))
        {
            return null;
        }
        var value = line[(equals + 1)..].Trim();
        var end = value.Length > 1 && value[0] is '"' or '\'' ? value[1..].IndexOf(value[0]) : -1;
        return end > 0 ? value[1..(end + 1)].ToString() : null;
    }
}
