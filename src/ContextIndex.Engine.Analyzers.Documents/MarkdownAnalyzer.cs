// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Analysis;
using ContextIndex.Engine.Sources;
using ContextIndex.Engine.Text;

namespace ContextIndex.Engine.Analyzers.Documents;

/// <summary>
/// Markdown: the text stays as it is. Beyond the headings the engine finds itself (<c>#</c>), this recognises underlined headings and
/// front matter, whose <c>title</c> is the title of the document.
/// </summary>
internal sealed class MarkdownAnalyzer(DocumentAnalyzerOptions options) : IDocumentAnalyzer
{
    private const int MaxFrontMatterLines = 500;

    public string Id => "markdown";

    public string Version => "1";

    public IReadOnlyList<AnalyzerFormat> Formats { get; } =
        [new(DocumentKind.Markdown, options.MaxMarkdownBytes) { IsText = true, ReadLargerAsText = true }];

    public ValueTask<AnalyzedDocument> AnalyzeAsync(string kind, SourceContent content, CancellationToken cancellationToken = default)
    {
        var text = content.Text ?? TextDecoder.Decode(TextBytes.Read(content), detectGenerated: false).Content;
        var lines = text.Split('\n');
        var (title, first) = FrontMatter(lines);
        var headings = new List<TextHeading>();
        var fence = "";
        var paragraph = 0;
        for (var i = first; i < lines.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var line = lines[i].AsSpan().TrimEnd();
            var trimmed = line.TrimStart(' ');
            var indented = line.Length - trimmed.Length > 3 || trimmed.StartsWith("\t");
            if (!indented && FenceOf(trimmed) is { Length: > 0 } marker)
            {
                if (fence.Length == 0)
                {
                    fence = marker;
                }
                else if (marker[0] == fence[0] && marker.Length >= fence.Length && trimmed.Length == marker.Length)
                {
                    fence = "";
                }
                paragraph = 0;
            }
            else if (fence.Length > 0 || trimmed.IsEmpty)
            {
                paragraph = 0;
            }
            else if (!indented && HeadingOf(trimmed) is { } heading)
            {
                headings.Add(new TextHeading(i + 1, heading.Level, heading.Title));
                paragraph = 0;
            }
            else if (!indented && paragraph == 1 && trimmed[0] is '=' or '-' && trimmed.IndexOfAnyExcept(trimmed[0]) < 0)
            {
                headings.Add(new TextHeading(i, trimmed[0] == '=' ? 1 : 2, StructuredTextBuilder.Clip(lines[i - 1].Trim())));
                paragraph = 0;
            }
            else
            {
                // Only an underlined paragraph of one line is a heading, not the last item of a list or row of a table.
                paragraph = paragraph > 0 || (!indented && !StartsOtherBlock(trimmed)) ? paragraph + 1 : 0;
            }
        }
        return ValueTask.FromResult(new AnalyzedDocument(text)
        {
            Title = title ?? headings.Find(heading => heading.Level == 1)?.Title,
            Headings = headings,
            HasSourceLines = true,
        });
    }

    /// <summary>The title in the block between <c>---</c> lines at the beginning, and the index of the first line behind it.</summary>
    private static (string? Title, int FirstLine) FrontMatter(string[] lines)
    {
        if (lines[0].TrimStart('\uFEFF').TrimEnd() != "---")
        {
            return (null, 0);
        }
        string? title = null;
        for (var i = 1; i < Math.Min(lines.Length, MaxFrontMatterLines); i++)
        {
            var line = lines[i].TrimEnd();
            if (line is "---" or "...")
            {
                return (title, i + 1);
            }
            if (line.StartsWith("title:", StringComparison.Ordinal))
            {
                var value = line[6..].Trim();
                if (value.Length >= 2 && value[0] is '"' or '\'' && value[^1] == value[0])
                {
                    value = value[1..^1].Trim();
                }
                // A block scalar continues on the next lines.
                title = value.Length == 0 || value[0] is '|' or '>' ? null : StructuredTextBuilder.Clip(value);
            }
        }
        return (null, 0);
    }

    /// <summary>The marker of a line that opens or closes a code block; empty for other lines.</summary>
    private static string FenceOf(ReadOnlySpan<char> line)
    {
        if (line.IsEmpty || line[0] is not ('`' or '~'))
        {
            return "";
        }
        var end = line.IndexOfAnyExcept(line[0]);
        var length = end < 0 ? line.Length : end;
        return length >= 3 && !(line[0] == '`' && line[length..].Contains('`')) ? line[..length].ToString() : "";
    }

    private static (int Level, string Title)? HeadingOf(ReadOnlySpan<char> line)
    {
        var level = line.IndexOfAnyExcept('#');
        if (level is < 1 or > 6 || line[level] is not (' ' or '\t'))
        {
            return null;
        }
        var title = line[level..].Trim();
        // Number signs at the end close the heading only after a space: "C#" keeps its sign.
        var closed = title.TrimEnd('#');
        title = closed.IsEmpty || closed[^1] is ' ' or '\t' ? closed.TrimEnd() : title;
        return title.IsEmpty ? null : (level, StructuredTextBuilder.Clip(title.ToString()));
    }

    /// <summary>A quote, table, HTML element or list item.</summary>
    private static bool StartsOtherBlock(ReadOnlySpan<char> line)
    {
        if (line[0] is '>' or '|' or '<')
        {
            return true;
        }
        var rest = line.TrimStart("0123456789");
        var marked = rest.Length < line.Length ? !rest.IsEmpty && rest[0] is '.' or ')' : line[0] is '-' or '*' or '+';
        return marked && (rest.Length == 1 || rest[1] is ' ' or '\t');
    }
}
