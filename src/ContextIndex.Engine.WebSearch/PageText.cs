// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using AngleSharp.Html;
using AngleSharp.Html.Parser;
using AngleSharp.Html.Parser.Tokens;
using AngleSharp.Text;

namespace ContextIndex.Engine.WebSearch;

/// <summary>
/// The main text of an HTML page. Only the tokens of the page are read and no tree is built: nesting and unclosed elements cost neither stack
/// nor much memory, and nothing is loaded or executed.
/// </summary>
internal static class PageText
{
    private const int MaxTitleLength = 300;

    public static (UntrustedText? Title, string Text, bool IsComplete) Extract(string html, int maxCharacters, CancellationToken cancellationToken)
    {
        var page = new PageOutline();
        using var source = new TextSource(html);
        using var tokenizer = new HtmlTokenizer(source, HtmlEntityProvider.Resolver)
        {
            SkipComments = true,
            // Without it a tag with very many attributes is compared with itself again and again.
            ShouldEmitAttribute = static (ref _, name) => name.Span is "hidden" or "aria-hidden" or "style" or "role",
        };
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var token = tokenizer.Get();
            switch (token.Type)
            {
                case HtmlTokenType.EndOfFile:
                    var (text, isComplete) = page.MainText(maxCharacters);
                    return (WebText.Line(page.Title, MaxTitleLength), text, isComplete);
                case HtmlTokenType.Character:
                    page.Text(token.Data);
                    break;
                case HtmlTokenType.StartTag:
                    page.Start(token.AsTag());
                    // The content of some elements has no markup.
                    tokenizer.State = token.Name switch
                    {
                        "script" => HtmlParseMode.Script,
                        "style" or "noscript" or "iframe" or "noframes" or "noembed" or "xmp" => HtmlParseMode.Rawtext,
                        "textarea" or "title" => HtmlParseMode.RCData,
                        _ => HtmlParseMode.PCData,
                    };
                    break;
                case HtmlTokenType.EndTag:
                    page.End(token.Name);
                    break;
            }
        }
    }
}
