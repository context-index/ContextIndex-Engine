// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Net;
using System.Text;
using System.Text.Json;
using ContextIndex.Engine.Events;

namespace ContextIndex.Engine.WebSearch;

/// <summary>How a <see cref="SearxngSearchProvider"/> searches.</summary>
/// <param name="BaseUrl">
/// The SearXNG instance, for example <c>http://localhost:8080/</c>. There is no default. Naming it allows requests to this host and port, also
/// in the own network: take it only from somebody who may decide that.
/// </param>
/// <param name="UserAgent">The name and version of the application, as the instance sees it, for example <c>MyApp/1.0</c>.</param>
public sealed record SearxngOptions(Uri BaseUrl, string UserAgent)
{
    /// <summary>The time for one search; at most 10 minutes.</summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>The largest answer in bytes, decompressed, at most 64 MiB; a larger one is an error.</summary>
    public int MaxBytes { get; init; } = 2 * 1024 * 1024;

    /// <summary>The least time between the starts of two searches, at most one hour.</summary>
    public TimeSpan MinInterval { get; init; } = TimeSpan.FromMilliseconds(500);

    /// <summary>An instance on the public internet may be used without encryption (http). In the own network http is always allowed.</summary>
    public bool AllowHttp { get; init; }

    /// <summary>Finds the addresses of host names; null: the operating system.</summary>
    public IWebHostResolver? Resolver { get; init; }

    /// <summary>
    /// Asked before every new connection for each address the rules allow; false refuses it. It can only refuse: the only
    /// address outside the public internet it is asked about is the one of <see cref="BaseUrl"/>. Null: the rules decide alone.
    /// </summary>
    /// <remarks>
    /// A connection can serve several requests to its host for up to five minutes; they are not asked about again. The function must be fast and
    /// thread-safe. When it throws, nothing is connected and the request fails.
    /// </remarks>
    public Func<WebConnectionTarget, bool>? ConnectionFilter { get; init; }

    /// <summary>Receives one <see cref="WebOperationMeasured"/> per search.</summary>
    public IEngineEventSink? Events { get; init; }

    /// <summary>The clock of the limits and measurements.</summary>
    public TimeProvider TimeProvider { get; init; } = TimeProvider.System;
}

/// <summary>
/// Searches with a <a href="https://docs.searxng.org/dev/search_api.html">SearXNG</a> instance through its JSON interface. The instance must
/// list <c>json</c> under <c>search.formats</c> in its settings. Only the query is sent. Redirects are not followed and no proxy is used. Create
/// one and keep it; it is thread-safe.
/// </summary>
public sealed class SearxngSearchProvider : IWebSearchProvider, IDisposable
{
    private const int MaxTitleLength = 300;
    private const int MaxSnippetLength = 1000;
    private const int MaxUrlLength = 2048;

    private readonly string _searchUrl;
    private readonly SearxngOptions _options;
    private readonly GuardedHttp _http;

    /// <summary>Creates a provider. Options out of range are refused.</summary>
    public SearxngSearchProvider(SearxngOptions options)
        : this(options, null)
    {
    }

    internal SearxngSearchProvider(SearxngOptions options, WebConnector? connector)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(options.BaseUrl);
        var url = options.BaseUrl;
        if (!url.IsAbsoluteUri || (url.Scheme != Uri.UriSchemeHttp && url.Scheme != Uri.UriSchemeHttps)
            || url.UserInfo.Length > 0 || url.Query.Length > 0 || url.Fragment.Length > 0)
        {
            throw new ArgumentException("The base URL must be an http or https address without sign-in data, query and fragment.", nameof(options));
        }
        _options = options;
        _searchUrl = url.AbsoluteUri.TrimEnd('/') + "/search?format=json&categories=general";
        _http = new GuardedHttp(new GuardedHttpSettings(options.UserAgent)
        {
            Timeout = options.Timeout,
            MinHostInterval = options.MinInterval,
            MaxBytes = options.MaxBytes,
            AllowHttp = options.AllowHttp,
            InternalTargets = [new InternalWebTarget(url.IdnHost, url.Port)],
            Resolver = options.Resolver,
            ConnectionFilter = options.ConnectionFilter,
            Events = options.Events,
            TimeProvider = options.TimeProvider,
            Connector = connector,
        });
    }

    /// <inheritdoc/>
    public ValueTask<IReadOnlyList<WebSearchHit>> SearchAsync(WebSearchQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentException.ThrowIfNullOrWhiteSpace(query.Text);
        GuardedHttp.InRange(query.Text.Length, 1, WebSearchQuery.MaxTextLength, nameof(query.Text));
        GuardedHttp.InRange(query.MaxResults, 1, 50, nameof(query.MaxResults));
        var url = new StringBuilder(_searchUrl)
            .Append("&safesearch=").Append((int)query.SafeSearch)
            .Append("&q=").Append(Uri.EscapeDataString(query.Text));
        if (query.Language is { } language)
        {
            url.Append("&language=").Append(Uri.EscapeDataString(language));
        }
        return _http.RunAsync(
            WebOperation.Search, (meter, token) => SearchAsync(new Uri(url.ToString()), query.MaxResults, meter, token), cancellationToken);
    }

    /// <summary>Closes the connections.</summary>
    public void Dispose() => _http.Dispose();

    private async Task<IReadOnlyList<WebSearchHit>> SearchAsync(Uri url, int maxResults, WebMeter meter, CancellationToken cancellationToken)
    {
        // The URL is not checked like the one of a page: the host chose it. Its address is checked when the connection is opened.
        using var response = await _http.GetAsync(url, "application/json", meter, cancellationToken);
        // SearXNG answers 403 when the format is not enabled, and some instances send their page instead.
        if (response.StatusCode == HttpStatusCode.Forbidden
            || (response.IsSuccessStatusCode && response.Content.Headers.ContentType?.MediaType is "text/html"))
        {
            throw WebSearchException.Create(EngineMessageCodes.WebSearchFormatDisabled);
        }
        if (!response.IsSuccessStatusCode)
        {
            throw WebSearchException.Create(EngineMessageCodes.WebHttpError, ("Status", (int)response.StatusCode));
        }
        var (bytes, isComplete) = await _http.ReadAsync(response.Content, meter, cancellationToken);
        if (!isComplete)
        {
            throw WebSearchException.Create(EngineMessageCodes.WebResponseTooLarge, ("MaxBytes", _options.MaxBytes));
        }
        try
        {
            using var answer = JsonDocument.Parse(bytes);
            if (answer.RootElement.ValueKind == JsonValueKind.Object && answer.RootElement.TryGetProperty("results", out var results)
                && results.ValueKind == JsonValueKind.Array)
            {
                return [.. results.EnumerateArray().Select(ReadHit).OfType<WebSearchHit>().Take(maxResults)];
            }
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            throw new WebSearchException(new EngineMessage(EngineMessageCodes.WebSearchResponseInvalid), exception);
        }
        throw WebSearchException.Create(EngineMessageCodes.WebSearchResponseInvalid);
    }

    /// <summary>A result without a usable address is left out.</summary>
    private static WebSearchHit? ReadHit(JsonElement result) =>
        ReadText(result, "url") is { Length: <= MaxUrlLength } address && Uri.TryCreate(address, UriKind.Absolute, out var url)
            && (url.Scheme == Uri.UriSchemeHttps || url.Scheme == Uri.UriSchemeHttp) && url.UserInfo.Length == 0
            ? new WebSearchHit(url)
            {
                Title = WebText.Line(ReadText(result, "title"), MaxTitleLength),
                Snippet = WebText.Line(ReadText(result, "content"), MaxSnippetLength),
            }
            : null;

    private static string? ReadText(JsonElement result, string name) =>
        result.ValueKind == JsonValueKind.Object && result.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
}
