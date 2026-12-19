// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.WebSearch;

/// <summary>Whether a search provider leaves out explicit results.</summary>
public enum SafeSearch
{
    /// <summary>Nothing is left out.</summary>
    Off = 0,

    /// <summary>The provider filters moderately.</summary>
    Moderate = 1,

    /// <summary>The provider filters strictly.</summary>
    Strict = 2,
}

/// <summary>A web search. The provider gets the text: it leaves the computer.</summary>
/// <param name="Text">1 to <see cref="MaxTextLength"/> UTF-16 code units.</param>
public sealed record WebSearchQuery(string Text)
{
    /// <summary>The longest text in UTF-16 code units.</summary>
    public const int MaxTextLength = 400;

    /// <summary>The most results, 1 to 50.</summary>
    public int MaxResults { get; init; } = 10;

    /// <summary>The language of the results, for example <c>ar</c> or <c>de-DE</c>; null: the provider decides.</summary>
    public string? Language { get; init; }

    /// <summary>Whether explicit results are left out.</summary>
    public SafeSearch SafeSearch { get; init; } = SafeSearch.Moderate;
}

/// <summary>A result of a search provider.</summary>
/// <param name="Url">The page: an absolute http or https address without sign-in data. A stranger chose it; it can lead anywhere.</param>
public sealed record WebSearchHit(Uri Url)
{
    /// <summary>The title, or null.</summary>
    public UntrustedText? Title { get; init; }

    /// <summary>A piece of the page, or null.</summary>
    public UntrustedText? Snippet { get; init; }
}

/// <summary>Finds web pages.</summary>
public interface IWebSearchProvider
{
    /// <summary>Searches; best result first. Throws <see cref="WebSearchException"/> when the search fails.</summary>
    ValueTask<IReadOnlyList<WebSearchHit>> SearchAsync(WebSearchQuery query, CancellationToken cancellationToken = default);
}

/// <summary>The text of a web page.</summary>
/// <param name="Url">The address that answered, after all redirects.</param>
/// <param name="Text">The main text. Headings start with <c>#</c>, list items with <c>-</c>.</param>
public sealed record WebPage(Uri Url, UntrustedText Text)
{
    /// <summary>The title, or null.</summary>
    public UntrustedText? Title { get; init; }

    /// <summary>The content type, one of <see cref="WebPageFetcherOptions.ContentTypes"/>.</summary>
    public required string ContentType { get; init; }

    /// <summary>The page was larger than a limit; its end is missing.</summary>
    public bool IsTruncated { get; init; }
}

/// <summary>Reads web pages.</summary>
public interface IWebPageFetcher
{
    /// <summary>Reads the text of a page. Throws <see cref="WebSearchException"/> when the page may not or cannot be read.</summary>
    ValueTask<WebPage> FetchAsync(Uri url, CancellationToken cancellationToken = default);
}
