// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Globalization;
using System.Text.RegularExpressions;

namespace ContextIndex.Engine.Text;

/// <summary>The built-in line classifiers of <see cref="StreamingTextChunker"/>. Every call returns a new one for one document.</summary>
public static class LineClassifiers
{
    /// <summary>ATX headings outside code fences; strong for levels 1 to 3. The title is the first level-1 heading.</summary>
    public static ILineClassifier Markdown() => new MarkdownLineClassifier();

    /// <summary>Paragraphs (a line after a blank line) and log records (a line that starts with a time stamp).</summary>
    public static ILineClassifier PlainText() => new PlainTextLineClassifier();

    /// <summary>Top-level declarations, whose first line is the heading path. Symbols are not extracted.</summary>
    public static ILineClassifier Code() => new CodeLineClassifier();

    /// <summary>Documents and top-level keys (strong) and second-level keys; the heading path is the key path.</summary>
    public static ILineClassifier Yaml() => new YamlLineClassifier();

    /// <summary>CSV and TSV: chunks hold whole rows; the header row is the heading path of every chunk.</summary>
    public static ILineClassifier Csv() => new CsvLineClassifier();

    /// <summary>The children of the root element of pretty-printed XML (strong) and deeper elements.</summary>
    public static ILineClassifier Xml() => new XmlLineClassifier();

    /// <summary>The classifier for a file name or '/'-separated path. Formats without their own one (also JSON) are plain text.</summary>
    public static ILineClassifier ForFileName(string fileName)
    {
        ArgumentNullException.ThrowIfNull(fileName);
        switch (Path.GetExtension(fileName).ToLowerInvariant())
        {
            case ".md" or ".markdown" or ".mdx":
                return Markdown();
            case ".yml" or ".yaml":
                return Yaml();
            case ".xml" or ".xsd" or ".xsl" or ".xslt" or ".svg" or ".html" or ".htm" or ".xhtml" or ".config" or ".resx"
                or ".csproj" or ".props" or ".targets" or ".nuspec" or ".plist":
                return Xml();
            case ".csv" or ".tsv" or ".psv":
                return Csv();
            case ".txt" or ".text" or ".log" or ".out" or ".rst" or ".adoc" or ".org" or ".tex":
                return PlainText();
        }
        return SourceLanguages.ForPath(fileName) is { Group: LanguageGroup.Dedicated or LanguageGroup.Code } ? Code() : PlainText();
    }

    private static string Clip(ReadOnlySpan<char> text, int length)
    {
        var trimmed = text.Trim();
        if (trimmed.Length <= length)
        {
            return trimmed.ToString();
        }
        return trimmed[..(char.IsHighSurrogate(trimmed[length - 1]) ? length - 1 : length)].ToString();
    }

    private static int Indentation(ReadOnlySpan<char> line)
    {
        var count = 0;
        foreach (var c in line)
        {
            if (c is not (' ' or '\t'))
            {
                break;
            }
            count += c == ' ' ? 1 : 4;
        }
        return count;
    }

    private sealed class MarkdownLineClassifier : ILineClassifier
    {
        private readonly List<(int Level, string Title)> _open = [];
        private char _fence;
        private int _fenceLength;

        public string? Title { get; private set; }

        public LineBoundary Classify(ReadOnlySpan<char> start, int line)
        {
            var trimmed = start.TrimStart(' ');
            var indented = start.Length - trimmed.Length > 3;
            if (!indented && trimmed.Length >= 3 && trimmed[0] is '`' or '~')
            {
                var marker = trimmed[0];
                var length = trimmed.IndexOfAnyExcept(marker);
                length = length < 0 ? trimmed.Length : length;
                if (length >= 3)
                {
                    if (_fence == '\0')
                    {
                        _fence = marker;
                        _fenceLength = length;
                    }
                    else if (marker == _fence && length >= _fenceLength && trimmed[length..].Trim().IsEmpty)
                    {
                        _fence = '\0';
                    }
                    return LineBoundary.None;
                }
            }
            if (_fence != '\0' || indented || trimmed.Length == 0 || trimmed[0] != '#')
            {
                return LineBoundary.None;
            }
            var level = trimmed.IndexOfAnyExcept('#');
            level = level < 0 ? trimmed.Length : level;
            if (level > 6 || (level < trimmed.Length && trimmed[level] is not (' ' or '\t')))
            {
                return LineBoundary.None;
            }
            var title = Clip(trimmed[level..].Trim().TrimEnd('#'), 300);
            if (title.Length == 0)
            {
                return LineBoundary.None;
            }
            if (level == 1)
            {
                Title ??= title;
            }
            while (_open.Count > 0 && _open[^1].Level >= level)
            {
                _open.RemoveAt(_open.Count - 1);
            }
            _open.Add((level, title));
            return new LineBoundary(true, level <= 3, [.. _open.Select(o => o.Title)]) { HeadingLevel = level };
        }
    }

    private sealed class PlainTextLineClassifier : ILineClassifier
    {
        private bool _previousBlank = true;

        public string? Title => null;

        public LineBoundary Classify(ReadOnlySpan<char> start, int line)
        {
            var blank = start.Trim().IsEmpty;
            var starts = !blank && (_previousBlank || LinePatterns.TimeStamp().IsMatch(start));
            _previousBlank = blank;
            return new LineBoundary(starts, false, null);
        }
    }

    private sealed class CodeLineClassifier : ILineClassifier
    {
        private bool _previousBlank = true;

        public string? Title => null;

        public LineBoundary Classify(ReadOnlySpan<char> start, int line)
        {
            var blank = start.Trim().IsEmpty;
            var topLevel = !blank && start[0] is not (' ' or '\t' or '}' or ')' or ']' or '#' or '/' or '*');
            var declaration = topLevel && LinePatterns.Declaration().IsMatch(start);
            var starts = declaration || (topLevel && _previousBlank);
            _previousBlank = blank;
            return new LineBoundary(starts, declaration, declaration ? [Clip(start, 120)] : null);
        }
    }

    private sealed class YamlLineClassifier : ILineClassifier
    {
        private string? _topKey;
        private int _document = 1;

        public string? Title => null;

        public LineBoundary Classify(ReadOnlySpan<char> start, int line)
        {
            if (start.StartsWith("---"))
            {
                _document++;
                _topKey = null;
                return new LineBoundary(true, true, ["document " + _document.ToString(CultureInfo.InvariantCulture)]);
            }
            var indent = Indentation(start);
            if (indent > 2)
            {
                return LineBoundary.None;
            }
            var match = LinePatterns.YamlKey().Match(start.TrimStart(' ').ToString());
            if (!match.Success)
            {
                return LineBoundary.None;
            }
            var key = Clip(match.Groups[1].Value.Trim('"', '\''), 80);
            if (indent == 0)
            {
                _topKey = key;
                return new LineBoundary(true, true, HeadingPath("", key));
            }
            return new LineBoundary(true, false, HeadingPath(_topKey ?? "", key));
        }

        /// <summary>The keys without empty ones (<c>"": value</c>).</summary>
        private static string[] HeadingPath(string topKey, string key) => [.. new[] { topKey, key }.Where(k => k.Length > 0)];
    }

    private sealed class CsvLineClassifier : ILineClassifier
    {
        public string? Title => null;

        public LineBoundary Classify(ReadOnlySpan<char> start, int line) =>
            line == 1 ? new LineBoundary(false, false, ["columns: " + Clip(start, 300)]) : new LineBoundary(true, false, null);
    }

    private sealed class XmlLineClassifier : ILineClassifier
    {
        private int? _rootIndent;
        private int? _childIndent;

        public string? Title => null;

        public LineBoundary Classify(ReadOnlySpan<char> start, int line)
        {
            var match = LinePatterns.XmlStartTag().Match(start.TrimStart().ToString());
            if (!match.Success)
            {
                return LineBoundary.None;
            }
            var indent = Indentation(start);
            if (_rootIndent is null)
            {
                _rootIndent = indent;
                return LineBoundary.None;
            }
            if (indent <= _rootIndent)
            {
                return LineBoundary.None;
            }
            _childIndent ??= indent;
            if (indent != _childIndent)
            {
                return new LineBoundary(true, false, null);
            }
            var name = match.Groups[1].Value + (match.Groups[2].Success ? $"[{match.Groups[2].Value}]" : "");
            return new LineBoundary(true, true, [name]);
        }
    }
}

internal static partial class LinePatterns
{
    [GeneratedRegex(@"^\[?\d{4}-\d{2}-\d{2}[ T]\d{2}:\d{2}")]
    public static partial Regex TimeStamp();

    [GeneratedRegex(@"^(?:export\s+|public\s+|private\s+|protected\s+|internal\s+|static\s+|abstract\s+|sealed\s+|partial\s+|async\s+|pub\s+)*(?:class|struct|interface|enum|record|namespace|module|function|def|func|fn|impl|trait|type|object|package|procedure|create)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    public static partial Regex Declaration();

    [GeneratedRegex(@"^([^\s#\-][^:#]*?|""[^""]*""|'[^']*'):(\s|$)")]
    public static partial Regex YamlKey();

    [GeneratedRegex(@"^<([A-Za-z_][\w:.\-]*)(?:[^>]*?\s(?:id|name|key|Include)\s*=\s*[""']([^""']{1,80})[""'])?")]
    public static partial Regex XmlStartTag();
}
