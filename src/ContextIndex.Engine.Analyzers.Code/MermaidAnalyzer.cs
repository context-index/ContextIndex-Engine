// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Analyzers.Code;

/// <summary>Mermaid files: the diagram with its title, and its subgraphs, classes, entities and sections.</summary>
internal sealed class MermaidAnalyzer(CodeAnalyzerOptions options) : CodeAnalyzer("mermaid", "1", options, "mermaid")
{
    protected override void Read(string kind, string text, Outline outline, CancellationToken cancellationToken)
    {
        var (title, line) = FrontMatter(outline);
        outline.Title = title;
        var diagram = "";
        var isFlowchart = false;
        var level = 1;
        var inDirective = false;
        for (; line <= outline.LineCount; line++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var trimmed = outline.Line(line).Trim();
            if (inDirective || trimmed.StartsWith("%%{"))
            {
                inDirective = !trimmed.Contains("}%%", StringComparison.Ordinal);
                continue;
            }
            if (trimmed.IsEmpty || trimmed.StartsWith("%%"))
            {
                continue;
            }
            var word = Word(trimmed);
            var rest = trimmed[word.Length..].Trim();
            if (diagram.Length == 0)
            {
                diagram = word.IsEmpty ? "diagram" : word is "graph" ? "flowchart" : word.ToString();
                isFlowchart = diagram.StartsWith("flowchart", StringComparison.Ordinal);
                // A pie chart may have its title on the line of its type.
                var sameLine = rest.IndexOf("title ");
                outline.Title ??= sameLine >= 0 && !isFlowchart ? Outline.Clean(rest[(sameLine + 6)..].ToString()) : null;
                outline.Add(line, 1, outline.Title is null ? diagram : $"{diagram}: {outline.Title}");
            }
            else if (word is "title" && !rest.IsEmpty)
            {
                outline.Title ??= Outline.Clean(rest.TrimStart(':').ToString());
            }
            else if (word is "section" && !rest.IsEmpty)
            {
                outline.Add(line, 2, rest.ToString());
            }
            else if (isFlowchart)
            {
                if (word is "subgraph")
                {
                    outline.Add(line, ++level, "subgraph " + Label(rest));
                }
                else if (word is "end" && rest.Trim(';').IsEmpty)
                {
                    level = Math.Max(1, level - 1);
                }
            }
            else if (trimmed[^1] == '{')
            {
                // A block without a name counts too, so that its end closes the right one.
                outline.Add(line, ++level, BlockName(trimmed[..^1]));
            }
            else if (trimmed[0] == '}')
            {
                level = Math.Max(1, level - 1);
            }
        }
    }

    /// <summary>The title of the block between <c>---</c> lines, and the first line behind it.</summary>
    private static (string? Title, int Line) FrontMatter(Outline outline)
    {
        var first = 1;
        while (first < outline.LineCount && outline.Line(first).Trim().IsEmpty)
        {
            first++;
        }
        if (outline.Line(first).Trim() is not "---")
        {
            return (null, first);
        }
        string? title = null;
        for (var line = first + 1; line <= outline.LineCount; line++)
        {
            var text = outline.Line(line);
            if (text.Trim() is "---")
            {
                return (string.IsNullOrEmpty(title) ? null : title, line + 1);
            }
            if (text.StartsWith("title:"))
            {
                title = Outline.Clean(text[6..].Trim().Trim("\"'").ToString());
            }
        }
        return (null, first + 1);
    }

    private static ReadOnlySpan<char> Word(ReadOnlySpan<char> line)
    {
        var end = 0;
        while (end < line.Length && (char.IsLetterOrDigit(line[end]) || line[end] is '-' or '_'))
        {
            end++;
        }
        return line[..end];
    }

    /// <summary><c>one [The first]</c> is shown as "The first".</summary>
    private static string Label(ReadOnlySpan<char> text)
    {
        var open = text.IndexOf('[');
        var close = text.LastIndexOf(']');
        return (open >= 0 && close > open + 1 ? text[(open + 1)..close] : text).Trim().Trim('"').ToString();
    }

    /// <summary><c>class Order</c>, <c>CUSTOMER</c>; empty for a relation or a label that only ends with a brace.</summary>
    private static string BlockName(ReadOnlySpan<char> text)
    {
        var name = text.Trim();
        return name.IndexOfAny("{}:;") >= 0 || name.Length > 200 ? "" : name.ToString();
    }
}
