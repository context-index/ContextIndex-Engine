// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Text;
using System.Text.RegularExpressions;
using AngleSharp.Html;
using AngleSharp.Html.Parser;
using AngleSharp.Html.Parser.Tokens;
using AngleSharp.Text;
using ContextIndex.Engine.Analysis;
using ContextIndex.Engine.Sources;
using ContextIndex.Engine.Text;

namespace ContextIndex.Engine.Analyzers.Documents;

/// <summary>
/// HTML pages: the visible text with its headings; a row of a table and an item of a list is a line. Only the tokens of the page are
/// read. No tree is built, so the nesting of the elements costs neither memory nor stack, and nothing is loaded or executed.
/// </summary>
internal sealed partial class HtmlAnalyzer(DocumentAnalyzerOptions options) : IDocumentAnalyzer
{
    private const int EncodingProbeBytes = 4096;

    public string Id => "html";

    public string Version => "1";

    public IReadOnlyList<AnalyzerFormat> Formats { get; } = [new(DocumentKind.Html, options.MaxHtmlBytes) { IsText = true }];

    public ValueTask<AnalyzedDocument> AnalyzeAsync(string kind, SourceContent content, CancellationToken cancellationToken = default)
    {
        var page = new Page(new StructuredTextBuilder(kind, options.MaxTextCharacters));
        using var source = new TextSource(content.Text ?? Decode(TextBytes.Read(content)));
        using var tokenizer = new HtmlTokenizer(source, HtmlEntityProvider.Resolver);
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var token = tokenizer.Get();
            switch (token.Type)
            {
                case HtmlTokenType.EndOfFile:
                    return ValueTask.FromResult(page.End());
                case HtmlTokenType.Character:
                    page.Text(token.Data);
                    break;
                case HtmlTokenType.StartTag:
                    tokenizer.State = page.Start(token.Name);
                    break;
                case HtmlTokenType.EndTag:
                    page.Close(token.Name);
                    break;
            }
        }
    }

    /// <summary>As <see cref="TextDecoder"/>, but a page that is not UTF-8 may name its encoding.</summary>
    private static string Decode(byte[] bytes)
    {
        var decoded = TextDecoder.Decode(bytes, detectGenerated: false);
        if (decoded.EncodingName != TextDecoder.Fallback.WebName)
        {
            return decoded.Content;
        }
        var start = Encoding.Latin1.GetString(bytes, 0, Math.Min(bytes.Length, EncodingProbeBytes));
        return DeclaredEncoding().Match(start) is { Success: true } declared
            && CodePagesEncodingProvider.Instance.GetEncoding(declared.Groups[1].Value) is { } encoding
            ? encoding.GetString(bytes)
            : decoded.Content;
    }

    [GeneratedRegex("""<meta\s[^>]*?charset\s*=\s*["']?([A-Za-z0-9_\-]{2,40})""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DeclaredEncoding();

    private sealed class Page(StructuredTextBuilder text)
    {
        private readonly StringBuilder _current = new();
        private readonly StringBuilder _title = new();
        private string? _hidden;
        private bool _inTitle;
        private bool _hasTitle;
        private int _heading;
        private int _pre;
        private bool _inCell;
        private bool _rowHasCell;
        private bool _tight;
        private bool _firstItem = true;

        /// <summary>Returns how the tokenizer reads on: the content of some elements has no markup.</summary>
        public HtmlParseMode Start(string name)
        {
            switch (name)
            {
                case "script":
                    _hidden = name;
                    return HtmlParseMode.Script;
                case "style" or "noscript" or "iframe" or "noframes" or "noembed":
                    _hidden = name;
                    return HtmlParseMode.Rawtext;
                case "textarea":
                    return HtmlParseMode.RCData;
                case "title":
                    _inTitle = true;
                    return HtmlParseMode.RCData;
                case "br":
                    text.Collect(_current, _inCell || _heading > 0 ? " " : "\n");
                    break;
                case "pre":
                    Flush();
                    _pre++;
                    break;
                case "h1" or "h2" or "h3" or "h4" or "h5" or "h6":
                    Flush();
                    _heading = name[1] - '0';
                    break;
                case "ul" or "ol" or "dl" or "table":
                    Flush();
                    _firstItem = true;
                    break;
                case "li" or "dt" or "dd" or "tr":
                    Flush();
                    _inCell = false;
                    _rowHasCell = false;
                    // The items after the first one follow it without a blank line.
                    _tight = !_firstItem;
                    break;
                case "td" or "th":
                    text.Collect(_current, !_rowHasCell ? "" : _current.Length > 0 && _current[^1] == ' ' ? "| " : " | ");
                    _rowHasCell = true;
                    _inCell = true;
                    break;
                default:
                    Break(name);
                    break;
            }
            return HtmlParseMode.PCData;
        }

        public void Close(string name)
        {
            if (name == _hidden)
            {
                _hidden = null;
                return;
            }
            switch (name)
            {
                case "title":
                    _inTitle = false;
                    _hasTitle |= _title.Length > 0;
                    break;
                case "pre":
                    Flush();
                    _pre = Math.Max(0, _pre - 1);
                    break;
                case "h1" or "h2" or "h3" or "h4" or "h5" or "h6" or "li" or "dt" or "dd" or "tr":
                    Flush();
                    _inCell = _inCell && name[0] == 'h';
                    break;
                case "ul" or "ol" or "dl" or "table":
                    Flush();
                    _inCell = false;
                    // An empty last item does not pull the next paragraph to the list.
                    _tight = false;
                    break;
                case "td" or "th":
                    _inCell = false;
                    break;
                default:
                    Break(name);
                    break;
            }
        }

        public void Text(string data)
        {
            if (_hidden is not null)
            {
                return;
            }
            if (_inTitle)
            {
                // Pictures inside the page have titles too; the first one is the page's.
                text.Collect(_title, _hasTitle ? "" : data);
                return;
            }
            if (_pre > 0 && !_inCell)
            {
                text.Collect(_current, data);
                return;
            }
            var collapsed = new StringBuilder(data.Length);
            var space = _current.Length > 0 && char.IsWhiteSpace(_current[^1]);
            foreach (var c in data)
            {
                if (!char.IsWhiteSpace(c))
                {
                    collapsed.Append(c);
                    space = false;
                }
                else if (!space)
                {
                    collapsed.Append(' ');
                    space = true;
                }
            }
            text.Collect(_current, collapsed.ToString());
        }

        public AnalyzedDocument End()
        {
            Flush();
            var title = string.Join(' ', _title.ToString().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            return text.Build(title.Length == 0 ? null : StructuredTextBuilder.Clip(title));
        }

        /// <summary>The paragraph ends at the start and the end of a block.</summary>
        private void Break(string name)
        {
            if (name is not ("p" or "div" or "section" or "article" or "main" or "header" or "footer" or "nav" or "aside" or "blockquote"
                or "figure" or "figcaption" or "form" or "fieldset" or "legend" or "address" or "hr" or "head" or "body" or "details"
                or "summary" or "caption" or "option"))
            {
                return;
            }
            if (_inCell || _heading > 0)
            {
                Text(" ");
                return;
            }
            Flush();
        }

        private void Flush()
        {
            var value = _pre > 0 ? _current.ToString() : _current.ToString().Trim();
            _current.Clear();
            var heading = _heading;
            _heading = 0;
            // A row of empty cells has only separators.
            if (value.AsSpan().Trim(" |\n").IsEmpty)
            {
                return;
            }
            if (heading > 0)
            {
                text.Heading(heading, value);
            }
            else if (_tight)
            {
                text.Line(value);
            }
            else
            {
                text.Paragraph(value);
            }
            _tight = false;
            _firstItem = false;
        }
    }
}
