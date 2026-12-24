// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Net;
using ContextIndex.Engine.Events;

namespace ContextIndex.Engine.WebSearch;

/// <summary>How a <see cref="WebPageFetcher"/> reads pages. The defaults are strict.</summary>
/// <param name="UserAgent">The name and version of the application, as servers see it, for example <c>MyApp/1.0</c>.</param>
public sealed record WebPageFetcherOptions(string UserAgent)
{
    /// <summary>The time for one page, with all redirects, waiting for <see cref="MinHostInterval"/> and reading; at most 10 minutes.</summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>The most bytes of a page, decompressed, at most 64 MiB. Of a larger page the beginning is used.</summary>
    public int MaxBytes { get; init; } = 2 * 1024 * 1024;

    /// <summary>The longest text of a page in UTF-16 code units; a longer one is cut.</summary>
    public int MaxTextLength { get; init; } = 100_000;

    /// <summary>The most redirects to follow, 0 to 20. Every target is checked like the first address.</summary>
    public int MaxRedirects { get; init; } = 5;

    /// <summary>The least time between the starts of two requests to one host, at most one hour.</summary>
    public TimeSpan MinHostInterval { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>Public pages without encryption (http) are read too.</summary>
    public bool AllowHttp { get; init; }

    /// <summary>
    /// The content types to read. <c>text/html</c> and <c>application/xhtml+xml</c> are read as HTML, every other one as plain text.
    /// </summary>
    public IReadOnlyList<string> ContentTypes { get; init; } = ["text/html", "application/xhtml+xml", "text/plain", "text/markdown"];

    /// <summary>
    /// Servers that may be requested although they are not on the public internet; none by default. Every search result that names such a
    /// server can then reach it. A redirect from a public page to one is refused.
    /// </summary>
    public IReadOnlyList<InternalWebTarget> InternalTargets { get; init; } = [];

    /// <summary>Finds the addresses of host names; null: the operating system.</summary>
    public IWebHostResolver? Resolver { get; init; }

    /// <summary>
    /// Asked before every new connection, also after a redirect, for each address the rules allow; false refuses it. It can only refuse: an
    /// address that is not public needs <see cref="InternalTargets"/>. Null: the rules decide alone.
    /// </summary>
    /// <remarks>
    /// A connection can serve several requests to its host for up to five minutes; they are not asked about again. The function must be fast and
    /// thread-safe. When it throws, nothing is connected and the request fails.
    /// </remarks>
    public Func<WebConnectionTarget, bool>? ConnectionFilter { get; init; }

    /// <summary>Receives one <see cref="WebOperationMeasured"/> per page.</summary>
    public IEngineEventSink? Events { get; init; }

    /// <summary>The clock of the limits and measurements.</summary>
    public TimeProvider TimeProvider { get; init; } = TimeProvider.System;
}

/// <summary>
/// Reads the text of public web pages. It refuses addresses of this computer, private networks and cloud metadata services, also behind
/// host names and redirects, and limits time, size, redirects, content types and the requests per host. It runs no script, loads nothing a page
/// refers to and sends no cookies. It uses no proxy and does not read <c>robots.txt</c>. Create one and keep it; it is thread-safe.
/// </summary>
public sealed class WebPageFetcher : IWebPageFetcher, IDisposable
{
    private readonly WebPageFetcherOptions _options;
    private readonly GuardedHttp _http;
    private readonly string _accept;

    /// <summary>Creates a fetcher. Options out of range are refused.</summary>
    public WebPageFetcher(WebPageFetcherOptions options)
        : this(options, null)
    {
    }

    internal WebPageFetcher(WebPageFetcherOptions options, WebConnector? connector)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(options.ContentTypes);
        GuardedHttp.InRange(options.MaxRedirects, 0, 20, nameof(options.MaxRedirects));
        GuardedHttp.InRange(options.MaxTextLength, 1, int.MaxValue, nameof(options.MaxTextLength));
        if (options.ContentTypes.Count == 0 || !options.ContentTypes.All(IsContentType))
        {
            throw new ArgumentException("A content type has the form type/subtype.", nameof(options));
        }
        _options = options;
        _accept = string.Join(", ", options.ContentTypes);
        _http = new GuardedHttp(new GuardedHttpSettings(options.UserAgent)
        {
            Timeout = options.Timeout,
            MinHostInterval = options.MinHostInterval,
            MaxBytes = options.MaxBytes,
            AllowHttp = options.AllowHttp,
            InternalTargets = options.InternalTargets,
            Resolver = options.Resolver,
            ConnectionFilter = options.ConnectionFilter,
            Events = options.Events,
            TimeProvider = options.TimeProvider,
            Connector = connector,
        });
    }

    /// <inheritdoc/>
    public ValueTask<WebPage> FetchAsync(Uri url, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(url);
        return _http.RunAsync(WebOperation.FetchPage, (meter, token) => FetchAsync(url, meter, token), cancellationToken);
    }

    /// <summary>Closes the connections.</summary>
    public void Dispose() => _http.Dispose();

    private static bool IsContentType(string value) =>
        value.Split('/') is [{ Length: > 0 }, { Length: > 0 }] && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '/' or '+' or '-' or '.');

    private static bool IsHtml(string contentType) =>
        contentType.Equals("text/html", StringComparison.OrdinalIgnoreCase)
        || contentType.Equals("application/xhtml+xml", StringComparison.OrdinalIgnoreCase);

    private async Task<WebPage> FetchAsync(Uri url, WebMeter meter, CancellationToken cancellationToken)
    {
        var isInternal = _http.Check(url);
        while (true)
        {
            using var response = await _http.GetAsync(url, _accept, meter, cancellationToken);
            if (response.StatusCode is HttpStatusCode.Moved or HttpStatusCode.Found or HttpStatusCode.SeeOther
                    or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect
                && response.Headers.Location is { } location && Uri.TryCreate(url, location, out var next))
            {
                if (meter.Redirects >= _options.MaxRedirects)
                {
                    throw WebSearchException.Create(EngineMessageCodes.WebTooManyRedirects, ("MaxRedirects", _options.MaxRedirects));
                }
                var isNextInternal = _http.Check(next);
                if (isNextInternal && !isInternal)
                {
                    // Nobody outside may choose what is requested from the own network.
                    throw WebSearchException.Create(EngineMessageCodes.WebAddressBlocked);
                }
                meter.Redirects++;
                (url, isInternal) = (next, isNextInternal);
                continue;
            }
            if (!response.IsSuccessStatusCode)
            {
                throw WebSearchException.Create(EngineMessageCodes.WebHttpError, ("Status", (int)response.StatusCode));
            }
            var header = response.Content.Headers.ContentType;
            var contentType = _options.ContentTypes.FirstOrDefault(type => string.Equals(type, header?.MediaType, StringComparison.OrdinalIgnoreCase));
            // A content encoding that is still there is one the client does not know.
            if (contentType is null || response.Content.Headers.ContentEncoding.Any(encoding => encoding != "identity"))
            {
                throw WebSearchException.Create(EngineMessageCodes.WebContentTypeNotAllowed);
            }
            var (bytes, hasAllBytes) = await _http.ReadAsync(response.Content, meter, cancellationToken);
            var content = PageDecoder.Decode(bytes.Span, header?.CharSet, IsHtml(contentType));
            return Read(url, contentType, content, hasAllBytes, cancellationToken);
        }
    }

    private WebPage Read(Uri url, string contentType, string content, bool hasAllBytes, CancellationToken cancellationToken)
    {
        if (IsHtml(contentType))
        {
            var (title, text, hasAllText) = PageText.Extract(content, _options.MaxTextLength, cancellationToken);
            return new WebPage(url, new UntrustedText(text)) { Title = title, ContentType = contentType, IsTruncated = !hasAllBytes || !hasAllText };
        }
        var plain = WebText.RemoveHidden(content.ReplaceLineEndings("\n")).Trim();
        return new WebPage(url, new UntrustedText(WebText.Cut(plain, _options.MaxTextLength)))
        {
            ContentType = contentType,
            IsTruncated = !hasAllBytes || plain.Length > _options.MaxTextLength,
        };
    }
}
