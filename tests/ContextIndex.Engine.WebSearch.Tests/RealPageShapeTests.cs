// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.WebSearch.Tests;

/// <summary>Small synthetic reproductions of what the real-web check (<see cref="LiveWebTests"/>) found. No real page is copied.</summary>
public sealed class RealPageShapeTests
{
    private const string Prose = "A search engine is a software system that provides hyperlinks to web pages and other relevant information. ";

    private static string Extract(string html) => PageText.Extract(html, 1_000_000, TestContext.Current.CancellationToken).Text.Replace("\r", "");

    [Fact]
    public void A_list_of_language_links_between_the_title_and_the_text_is_not_content()
    {
        // The shape of an encyclopedia article: the language menu stands inside the main element, after the heading.
        var languages = string.Concat(Enumerable.Range(0, 70).Select(i => $"<li><a href=/{i}>Language {i}</a></li>"));
        var text = Extract($"""
            <body><main><h1>Search engine</h1><div><ul>{languages}</ul><a href=/edit>Edit links</a></div>
            <div><p>From the encyclopedia</p><p>{Prose}{Prose}</p><p>{Prose}</p></div></main></body>
            """);

        Assert.StartsWith("# Search engine\n\nFrom the encyclopedia\n\nA search engine is", text);
        Assert.DoesNotContain("Language 5", text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_page_that_is_only_a_list_of_links_keeps_its_links()
    {
        var links = string.Concat(Enumerable.Range(0, 5).Select(i => $"<li><a href=/{i}>Chapter {i}</a></li>"));
        var text = Extract($"<body><main><h1>Contents</h1><ul>{links}</ul></main></body>");

        Assert.Contains("- Chapter 0", text, StringComparison.Ordinal);
        Assert.Contains("- Chapter 4", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Links_inside_the_text_and_after_it_are_kept()
    {
        var text = Extract($"""
            <body><main><h1>Title</h1><p>{Prose}{Prose}</p><ul><li><a href=/a>See also one</a></li><li><a href=/b>See also two</a></li></ul></main></body>
            """);

        Assert.Contains("- See also two", text, StringComparison.Ordinal);
    }
}
