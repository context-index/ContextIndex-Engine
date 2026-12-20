// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace ContextIndex.Engine.WebSearch.Tests;

/// <summary>
/// Tests against the real web. Opt in with <c>CONTEXTINDEX_WEB_LIVE=1</c>; the normal suite stays offline.
/// <c>CONTEXTINDEX_WEB_LIVE_SEARXNG</c> (base URL of a SearXNG instance with the json format enabled) enables the search test,
/// <c>CONTEXTINDEX_WEB_LIVE_OUT</c> (a file path) receives the table of the page test. Only harmless public pages are requested.
/// </summary>
[Trait("Category", "Live")]
public sealed class LiveWebTests
{
    private const string Agent = "ContextIndexEngine-LiveCheck/1.0";

    /// <summary>The pages of the real-web table: docs, encyclopedias, news, a README, a PDF, redirects, a gigantic page, scripts, a login wall, errors.</summary>
    public static readonly string[] Pages =
    [
        "https://learn.microsoft.com/en-us/dotnet/core/introduction",
        "https://docs.python.org/3/tutorial/introduction.html",
        "https://developer.mozilla.org/en-US/docs/Web/HTTP/Overview",
        "https://en.wikipedia.org/wiki/Search_engine",
        "https://ar.wikipedia.org/wiki/%D9%85%D8%AD%D8%B1%D9%83_%D8%A8%D8%AD%D8%AB",
        "https://de.wikipedia.org/wiki/Suchmaschine",
        "https://en.wikipedia.org/wiki/List_of_countries_by_population_(United_Nations)",
        "https://en.wikinews.org/wiki/Massive_power_outage_hits_Spain%2C_Portugal",
        "https://www.economist.com/the-world-in-brief/2026/12/20/3c9cdc98-40af-42d1-b742-ea73c8f3e656",
        "https://www.aljazeera.net/",
        "https://www.tagesschau.de/",
        "https://news.ycombinator.com/",
        "https://github.com/dotnet/runtime/blob/main/README.md",
        "https://github.com/dotnet/runtime",
        "https://raw.githubusercontent.com/dotnet/runtime/main/README.md",
        "https://www.gnu.org/licenses/gpl-3.0.txt",
        "https://www.rfc-editor.org/rfc/rfc9110.html",
        "https://www.w3.org/WAI/ER/tests/xhtml/testfiles/resources/pdf/dummy.pdf",
        "https://httpbingo.org/redirect-to?url=https%3A%2F%2Fhttpbingo.org%2Fredirect-to%3Furl%3D%2Fhtml",
        "https://httpbingo.org/redirect-to?url=https%3A%2F%2Fexample.com%2F",
        "https://httpbingo.org/redirect/8",
        "https://httpbingo.org/html",
        "https://www.w3.org/2006/11/mwbp-tests/",
        "https://html.spec.whatwg.org/",
        "https://x.com/",
        "https://www.youtube.com/",
        "https://github.com/settings/profile",
        "https://en.wikipedia.org/wiki/This_page_does_not_exist_zz9",
        "https://httpbingo.org/delay/3",
        "https://httpbingo.org/delay/10",
        "https://example.com/",
    ];

    private static bool IsLive => Environment.GetEnvironmentVariable("CONTEXTINDEX_WEB_LIVE") == "1";

    private static WebPageFetcherOptions Options(Func<WebPageFetcherOptions, WebPageFetcherOptions>? change = null)
    {
        var options = new WebPageFetcherOptions(Agent) { MinHostInterval = TimeSpan.FromSeconds(1) };
        return change is null ? options : change(options);
    }

    [Fact]
    public async Task Real_pages_are_read_and_listed()
    {
        Assert.SkipUnless(IsLive, "Set CONTEXTINDEX_WEB_LIVE=1 to run the tests against the real web.");
        var events = new ContextIndex.Engine.Testing.RecordingEventSink();
        using var fetcher = new WebPageFetcher(Options(o => o with { Events = events }));
        var table = new StringBuilder("| # | URL | status | bytes | ms | chars | first 300 characters |\n|---|---|---|---|---|---|---|\n");
        foreach (var (index, address) in Pages.Index())
        {
            var watch = Stopwatch.StartNew();
            string status, chars, first;
            try
            {
                var page = await fetcher.FetchAsync(new Uri(address));
                (status, chars) = ($"ok{(page.IsTruncated ? " (truncated)" : "")} {page.ContentType}", page.Text.Value.Length.ToString());
                first = page.Text.Value[..Math.Min(300, page.Text.Value.Length)];
                if (Environment.GetEnvironmentVariable("CONTEXTINDEX_WEB_LIVE_DUMP") is { Length: > 0 } dump)
                {
                    Directory.CreateDirectory(dump);
                    await File.WriteAllTextAsync(Path.Combine(dump, $"{index + 1:00}.txt"), page.Text.Value, TestContext.Current.CancellationToken);
                }
            }
            catch (WebSearchException exception)
            {
                (status, chars, first) = ($"error {exception.ErrorCode}", "0", exception.Message);
            }
            var line = first.ReplaceLineEndings(" ").Replace("|", "/", StringComparison.Ordinal);
            table.Append(System.Globalization.CultureInfo.InvariantCulture, $"| {index + 1} | {address} | {status} | {events.OfType<WebOperationMeasured>().Last().Bytes} | {watch.ElapsedMilliseconds} | {chars} | {line} |\n");
        }
        if (Environment.GetEnvironmentVariable("CONTEXTINDEX_WEB_LIVE_OUT") is { Length: > 0 } path)
        {
            await File.WriteAllTextAsync(path, table.ToString(), TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public async Task A_real_SearXNG_answers_and_pages_are_read()
    {
        Assert.SkipUnless(IsLive, "Set CONTEXTINDEX_WEB_LIVE=1 to run the tests against the real web.");
        var address = Environment.GetEnvironmentVariable("CONTEXTINDEX_WEB_LIVE_SEARXNG");
        Assert.SkipWhen(string.IsNullOrEmpty(address), "Set CONTEXTINDEX_WEB_LIVE_SEARXNG to the base URL of a SearXNG instance.");
        var url = new Uri(address!);
        using var provider = new SearxngSearchProvider(new SearxngOptions(url, Agent) { AllowHttp = url.Scheme == Uri.UriSchemeHttp, MinInterval = TimeSpan.FromSeconds(5) });
        using var fetcher = new WebPageFetcher(Options());
        var result = await new WebSearchService(provider, fetcher, new WebSearchServiceOptions { MaxResults = 3, MaxPages = 2 })
            .SearchAsync("dotnet nuget package", cancellationToken: TestContext.Current.CancellationToken);
        Assert.NotEmpty(result.Sources);
        Assert.All(result.Sources, source => Assert.NotEmpty(source.Text.Value));
    }

    [Theory]
    [InlineData("https://httpbingo.org/redirect-to?url=http%3A%2F%2Fexample.com%2F")]
    [InlineData("https://httpbingo.org/redirect-to?url=https%3A%2F%2F127.0.0.1%2F")]
    [InlineData("https://httpbingo.org/redirect-to?url=https%3A%2F%2F169.254.169.254%2Flatest%2Fmeta-data%2F")]
    [InlineData("https://httpbingo.org/redirect-to?url=https%3A%2F%2Flocalhost%2F")]
    [InlineData("http://example.com/")]
    [InlineData("https://127.0.0.1/")]
    [InlineData("https://169.254.169.254/latest/meta-data/")]
    [InlineData("https://localhost/")]
    [InlineData("https://[::1]/")]
    public async Task Unsafe_targets_are_refused_on_the_real_web(string address)
    {
        Assert.SkipUnless(IsLive, "Set CONTEXTINDEX_WEB_LIVE=1 to run the tests against the real web.");
        using var fetcher = new WebPageFetcher(Options());
        var exception = await Assert.ThrowsAsync<WebSearchException>(async () => await fetcher.FetchAsync(new Uri(address)));
        // The redirector itself answers 403 when it is asked to redirect to a private address; that also ends the request.
        Assert.Contains(exception.ErrorCode, new[] { EngineMessageCodes.WebUrlNotAllowed, EngineMessageCodes.WebAddressBlocked, EngineMessageCodes.WebHttpError });
    }

    [Fact]
    public async Task A_public_name_that_resolves_to_a_private_address_is_not_connected()
    {
        Assert.SkipUnless(IsLive, "Set CONTEXTINDEX_WEB_LIVE=1 to run the tests against the real web.");
        // localtest.me is a public name that resolves to 127.0.0.1; our own listener must see no connection.
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var connected = false;
        _ = Task.Run(async () =>
        {
            try
            {
                using var client = await listener.AcceptTcpClientAsync(TestContext.Current.CancellationToken);
                connected = true;
            }
            catch (Exception exception) when (exception is OperationCanceledException or ObjectDisposedException or SocketException)
            {
            }
        }, TestContext.Current.CancellationToken);
        using var fetcher = new WebPageFetcher(Options());
        var exception = await Assert.ThrowsAsync<WebSearchException>(async () => await fetcher.FetchAsync(new Uri("https://localtest.me/")));
        Assert.True(exception.ErrorCode is EngineMessageCodes.WebAddressBlocked or EngineMessageCodes.WebRequestFailed, exception.ErrorCode);
        await Task.Delay(200, TestContext.Current.CancellationToken);
        Assert.False(connected);
    }

    [Fact]
    public async Task Limits_hold_and_no_cookie_or_contact_data_is_sent()
    {
        Assert.SkipUnless(IsLive, "Set CONTEXTINDEX_WEB_LIVE=1 to run the tests against the real web.");
        using var fetcher = new WebPageFetcher(Options(options => options with
        {
            ContentTypes = ["application/json", "application/octet-stream", "text/html"],
            MaxBytes = 5000,
            Timeout = TimeSpan.FromSeconds(4),
        }));
        // Size: 100 000 bytes are offered, 5000 are read.
        var big = await fetcher.FetchAsync(new Uri("https://httpbingo.org/bytes/100000"));
        Assert.True(big.IsTruncated);
        // Time: the server waits 10 s, the limit is 4 s.
        var slow = await Assert.ThrowsAsync<WebSearchException>(async () => await fetcher.FetchAsync(new Uri("https://httpbingo.org/delay/10")));
        Assert.Equal(EngineMessageCodes.WebTimeout, slow.ErrorCode);
        // Cookies: the server sets one and redirects; the second request must not carry it.
        var cookies = await fetcher.FetchAsync(new Uri("https://httpbingo.org/cookies/set?probe=1"));
        Assert.DoesNotContain("probe", cookies.Text.Value, StringComparison.Ordinal);
        // The user agent and the other headers are exactly what the package announces.
        var headers = (await fetcher.FetchAsync(new Uri("https://httpbingo.org/headers"))).Text.Value;
        Assert.Contains(Agent, headers, StringComparison.Ordinal);
        Assert.DoesNotContain("@", headers, StringComparison.Ordinal);
        Assert.DoesNotContain("Cookie", headers, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Authorization", headers, StringComparison.OrdinalIgnoreCase);
    }
}
