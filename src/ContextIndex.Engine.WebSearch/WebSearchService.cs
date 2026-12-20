// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Globalization;
using System.Text;

namespace ContextIndex.Engine.WebSearch;

/// <summary>How a <see cref="WebSearchService"/> answers.</summary>
public sealed record WebSearchServiceOptions
{
    /// <summary>The most sources, 1 to 20.</summary>
    public int MaxResults { get; init; } = 5;

    /// <summary>Of how many of them the page is read, 0 to 20; the others have only their snippet.</summary>
    public int MaxPages { get; init; } = 3;

    /// <summary>The longest text of one source in UTF-16 code units; a longer one is cut.</summary>
    public int MaxTextLength { get; init; } = 8000;

    /// <summary>Whether explicit results are left out.</summary>
    public SafeSearch SafeSearch { get; init; } = SafeSearch.Moderate;

    /// <summary>
    /// Changes the question before it leaves the computer, for example to remove secrets; an empty answer means no search. Without it the
    /// question is sent as it is.
    /// </summary>
    public Func<string, string>? QueryFilter { get; init; }

    /// <summary>The clock of <see cref="WebSource.RetrievedAt"/>.</summary>
    public TimeProvider TimeProvider { get; init; } = TimeProvider.System;
}

/// <summary>A web page that was found for a question.</summary>
/// <param name="Url">The address of the page, after redirects when it was read.</param>
/// <param name="Text">The text of the page, or the snippet of the search provider.</param>
public sealed record WebSource(Uri Url, UntrustedText Text)
{
    /// <summary>The title, or null.</summary>
    public UntrustedText? Title { get; init; }

    /// <summary><see cref="Text"/> comes from the page itself.</summary>
    public bool IsPageText { get; init; }

    /// <summary>The end of the text is missing.</summary>
    public bool IsTruncated { get; init; }

    /// <summary>Why the page was not read, or null.</summary>
    public EngineMessage? PageError { get; init; }

    /// <summary>When the source was read.</summary>
    public DateTimeOffset RetrievedAt { get; init; }
}

/// <summary>The sources for a question, best first.</summary>
/// <param name="Query">The text the search provider got; empty when nothing was searched.</param>
/// <param name="Sources">The sources.</param>
public sealed record WebSearchResult(string Query, IReadOnlyList<WebSource> Sources)
{
    /// <summary>
    /// All sources as one text with numbers, titles and addresses, for a chat tool that returns them to a model. A line of a page cannot
    /// start like a source: its <c>[2]</c> gets another bracket.
    /// </summary>
    public UntrustedText ToUntrustedText()
    {
        var text = new StringBuilder();
        foreach (var (index, source) in Sources.Index())
        {
            text.Append(CultureInfo.InvariantCulture, $"[{index + 1}] {WebText.Line(source.Title?.Value, int.MaxValue / 4)?.Value}\n");
            text.Append(CultureInfo.InvariantCulture, $"{source.Url.AbsoluteUri}\n{WebText.WithoutSourceNumbers(source.Text.Value)}\n\n");
        }
        return new UntrustedText(text.ToString().TrimEnd());
    }
}

/// <summary>Searches the web for a question and reads the best pages. A page that cannot be read contributes its snippet.</summary>
public sealed class WebSearchService
{
    private readonly IWebSearchProvider _provider;
    private readonly IWebPageFetcher _fetcher;
    private readonly WebSearchServiceOptions _options;

    /// <summary>Creates a service. The provider and the fetcher stay the caller's: they are not disposed.</summary>
    public WebSearchService(IWebSearchProvider provider, IWebPageFetcher fetcher, WebSearchServiceOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(fetcher);
        _options = options ?? new WebSearchServiceOptions();
        GuardedHttp.InRange(_options.MaxResults, 1, 20, nameof(_options.MaxResults));
        GuardedHttp.InRange(_options.MaxPages, 0, 20, nameof(_options.MaxPages));
        GuardedHttp.InRange(_options.MaxTextLength, 1, int.MaxValue, nameof(_options.MaxTextLength));
        _provider = provider;
        _fetcher = fetcher;
    }

    /// <summary>
    /// Searches. The provider gets at most the first <see cref="WebSearchQuery.MaxTextLength"/> code units of the question. Throws
    /// <see cref="WebSearchException"/> when the search itself fails.
    /// </summary>
    /// <param name="question">The question.</param>
    /// <param name="language">The language of the results (<see cref="WebSearchQuery.Language"/>).</param>
    /// <param name="cancellationToken">Stops the search and all pages.</param>
    public async ValueTask<WebSearchResult> SearchAsync(string question, string? language = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(question);
        var filtered = _options.QueryFilter is { } filter ? filter(question) : question;
        if (WebText.Line(filtered, WebSearchQuery.MaxTextLength) is not { } query)
        {
            return new WebSearchResult("", []);
        }
        var hits = await _provider.SearchAsync(
            new WebSearchQuery(query.Value) { MaxResults = _options.MaxResults * 2, Language = language, SafeSearch = _options.SafeSearch },
            cancellationToken);
        var chosen = hits.DistinctBy(hit => hit.Url.GetLeftPart(UriPartial.Query).TrimEnd('/'), StringComparer.Ordinal).Take(_options.MaxResults);
        var sources = await Task.WhenAll(chosen.Select((hit, index) => ReadAsync(hit, index < _options.MaxPages, cancellationToken)));
        return new WebSearchResult(query.Value, [.. sources.OfType<WebSource>()]);
    }

    /// <summary>The source of a result; null when there is neither a text nor a snippet.</summary>
    private async Task<WebSource?> ReadAsync(WebSearchHit hit, bool readPage, CancellationToken cancellationToken)
    {
        EngineMessage? error = null;
        if (readPage)
        {
            try
            {
                var page = await _fetcher.FetchAsync(hit.Url, cancellationToken);
                if (page.Text.Value.Length > 0)
                {
                    return Source(page.Url, page.Text, page.Title ?? hit.Title) with
                    {
                        IsPageText = true,
                        IsTruncated = page.IsTruncated || page.Text.Value.Length > _options.MaxTextLength,
                    };
                }
            }
            catch (WebSearchException exception)
            {
                error = exception.EngineMessage;
            }
        }
        return hit.Snippet is { } snippet
            ? Source(hit.Url, snippet, hit.Title) with { IsTruncated = snippet.Value.Length > _options.MaxTextLength, PageError = error }
            : null;
    }

    private WebSource Source(Uri url, UntrustedText text, UntrustedText? title) =>
        new(url, new UntrustedText(WebText.Cut(text.Value, _options.MaxTextLength))) { Title = title, RetrievedAt = _options.TimeProvider.GetUtcNow() };
}
