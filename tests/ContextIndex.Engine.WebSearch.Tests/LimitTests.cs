// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Text;
using ContextIndex.Engine.Testing;

namespace ContextIndex.Engine.WebSearch.Tests;

/// <summary>Size, time, redirects, content types, requests per host, cancellation and events.</summary>
public sealed class LimitTests
{
    private static async Task<WebSearchException> Fails(WebPageFetcher fetcher, string url, string code)
    {
        var exception = await Assert.ThrowsAsync<WebSearchException>(async () => await fetcher.FetchAsync(new Uri(url)));
        Assert.Equal(code, exception.ErrorCode);
        Assert.DoesNotContain("site.test", exception.Message, StringComparison.Ordinal);
        return exception;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Of_a_body_of_10_GB_only_the_allowed_part_is_read(bool isAnnounced)
    {
        const long size = 10L * 1024 * 1024 * 1024;
        long sent = 0;
        await using var web = new FakeWeb().Raw("site.test/", async (_, stream, token) =>
        {
            var length = isAnnounced ? $"Content-Length: {size}\r\n" : "";
            await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: text/plain\r\n{length}Connection: close\r\n\r\n"), token);
            var part = new byte[64 * 1024];
            Array.Fill(part, (byte)'a');
            for (; sent < size; sent += part.Length)
            {
                await stream.WriteAsync(part, token);
            }
        });
        using var fetcher = web.Fetcher(options => options with { MaxBytes = 100_000, Timeout = TimeSpan.FromSeconds(60) });

        var page = await fetcher.FetchAsync(new Uri("http://site.test/"));

        Assert.True(page.IsTruncated);
        Assert.Equal(100_000, page.Text.Value.Length);
        Assert.Equal(100_001, Assert.Single(web.Events.OfType<WebOperationMeasured>()).Bytes);
        // What the buffers of the connection hold was sent too.
        Assert.True(sent < 100L * 1024 * 1024, $"{sent} bytes were sent.");
    }

    [Fact]
    public async Task A_body_of_exactly_the_limit_is_complete()
    {
        await using var web = new FakeWeb().Answer("site.test/", new byte[1000].Select(_ => (byte)'a').ToArray(), "text/plain");
        using var fetcher = web.Fetcher(options => options with { MaxBytes = 1000 });
        Assert.False((await fetcher.FetchAsync(new Uri("http://site.test/"))).IsTruncated);
    }

    [Fact]
    public async Task A_compressed_bomb_is_cut_at_the_decompressed_size()
    {
        var packed = new MemoryStream();
        await using (var gzip = new GZipStream(packed, CompressionLevel.Fastest))
        {
            var part = new byte[1024 * 1024];
            for (var i = 0; i < 100; i++)
            {
                gzip.Write(part);
            }
        }
        await using var web = new FakeWeb().Answer("site.test/", packed.ToArray(), "text/html", headers: "Content-Encoding: gzip\r\n");
        using var fetcher = web.Fetcher(options => options with { MaxBytes = 50_000 });
        Assert.True((await fetcher.FetchAsync(new Uri("http://site.test/"))).IsTruncated);
        Assert.Equal(50_001, Assert.Single(web.Events.OfType<WebOperationMeasured>()).Bytes);
    }

    [Theory]
    [InlineData("headers")]
    [InlineData("body")]
    [InlineData("silence")]
    public async Task A_server_that_sends_very_slowly_ends_with_a_timeout(string part)
    {
        await using var web = new FakeWeb().Raw("site.test/", async (_, stream, token) =>
        {
            if (part == "silence")
            {
                await Task.Delay(Timeout.Infinite, token);
            }
            await stream.WriteAsync("HTTP/1.1 200 OK\r\nContent-Type: text/html\r\n"u8.ToArray(), token);
            if (part == "body")
            {
                await stream.WriteAsync("\r\n"u8.ToArray(), token);
            }
            while (true)
            {
                await stream.WriteAsync(part == "body" ? "a"u8.ToArray() : "X: y\r\n"u8.ToArray(), token);
                await Task.Delay(20, token);
            }
        });
        using var fetcher = web.Fetcher(options => options with { Timeout = TimeSpan.FromMilliseconds(400) });
        var watch = Stopwatch.StartNew();
        await Fails(fetcher, "http://site.test/", EngineMessageCodes.WebTimeout);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(20), $"It took {watch.Elapsed}.");
    }

    [Fact]
    public async Task The_time_limit_holds_for_all_redirects_together()
    {
        await using var web = new FakeWeb();
        for (var i = 0; i < 20; i++)
        {
            var next = i + 1;
            web.Raw($"site.test/{i}", async (_, stream, token) =>
            {
                await Task.Delay(150, token);
                await stream.WriteAsync(
                    Encoding.ASCII.GetBytes($"HTTP/1.1 302 Found\r\nLocation: /{next}\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"), token);
            });
        }
        using var fetcher = web.Fetcher(options => options with { Timeout = TimeSpan.FromMilliseconds(600), MaxRedirects = 20 });
        await Fails(fetcher, "http://site.test/0", EngineMessageCodes.WebTimeout);
    }

    [Fact]
    public async Task Endless_headers_are_refused()
    {
        await using var web = new FakeWeb().Raw("site.test/", async (_, stream, token) =>
        {
            await stream.WriteAsync("HTTP/1.1 200 OK\r\n"u8.ToArray(), token);
            var line = Encoding.ASCII.GetBytes("X: " + new string('y', 1000) + "\r\n");
            while (true)
            {
                await stream.WriteAsync(line, token);
            }
        });
        using var fetcher = web.Fetcher();
        await Fails(fetcher, "http://site.test/", EngineMessageCodes.WebRequestFailed);
    }

    [Fact]
    public async Task Redirects_are_followed_up_to_the_limit()
    {
        await using var web = new FakeWeb().Redirect("site.test/1", "/2", "301 Moved Permanently").Redirect("site.test/2", "http://other.test/3", "308 Permanent Redirect")
            .Page("other.test/3", "<p>end</p>").Redirect("loop.test/", "/");
        using var fetcher = web.Fetcher(options => options with { MaxRedirects = 2 });

        var page = await fetcher.FetchAsync(new Uri("http://site.test/1"));
        Assert.Equal(("http://other.test/3", "end"), (page.Url.AbsoluteUri, page.Text.Value));
        Assert.Equal(2, Assert.Single(web.Events.OfType<WebOperationMeasured>()).Redirects);

        await Fails(fetcher, "http://loop.test/", EngineMessageCodes.WebTooManyRedirects);
        Assert.Equal(3, web.Requests.Count(request => request.Host == "loop.test"));
    }

    [Theory]
    [InlineData("application/pdf")]
    [InlineData("image/svg+xml")]
    [InlineData("application/octet-stream")]
    [InlineData(null)]
    public async Task Another_content_type_is_refused_without_reading_the_body(string? contentType)
    {
        await using var web = new FakeWeb().Answer("site.test/", "<p>text</p>"u8.ToArray(), contentType);
        using var fetcher = web.Fetcher();
        await Fails(fetcher, "http://site.test/", EngineMessageCodes.WebContentTypeNotAllowed);
        Assert.Equal(0, Assert.Single(web.Events.OfType<WebOperationMeasured>()).Bytes);
    }

    [Fact]
    public async Task An_unknown_content_encoding_is_refused()
    {
        await using var web = new FakeWeb().Answer("site.test/", [1, 2, 3], "text/html", headers: "Content-Encoding: secret\r\n");
        using var fetcher = web.Fetcher();
        await Fails(fetcher, "http://site.test/", EngineMessageCodes.WebContentTypeNotAllowed);
    }

    [Theory]
    [InlineData("404 Not Found", EngineMessageCodes.WebHttpError)]
    [InlineData("500 Internal Server Error", EngineMessageCodes.WebHttpError)]
    [InlineData("302 Found", EngineMessageCodes.WebHttpError)]
    [InlineData("429 Too Many Requests", EngineMessageCodes.WebRateLimited)]
    public async Task An_error_status_has_a_code(string status, string code)
    {
        await using var web = new FakeWeb().Answer("site.test/", [], "text/html", status);
        using var fetcher = web.Fetcher();
        await Fails(fetcher, "http://site.test/", code);
    }

    [Fact]
    public async Task A_broken_connection_and_an_unknown_name_have_a_code()
    {
        await using var web = new FakeWeb().Raw("site.test/", (_, stream, _) =>
        {
            stream.Close();
            return Task.CompletedTask;
        }).Name("unknown.test", "");
        using var fetcher = web.Fetcher();
        await Fails(fetcher, "http://site.test/", EngineMessageCodes.WebRequestFailed);
        await Fails(fetcher, "http://unknown.test/", EngineMessageCodes.WebRequestFailed);
        await Fails(fetcher, "http://cut.test/", EngineMessageCodes.WebHttpError);
    }

    [Fact]
    public async Task A_request_names_the_application_and_nothing_else()
    {
        await using var web = new FakeWeb()
            .Answer("site.test/", [], null, "302 Found", "Location: /next\r\nSet-Cookie: id=1; Path=/\r\n")
            .Page("site.test/next", "<p>text</p>");
        using var fetcher = web.Fetcher(options => options with { UserAgent = "MyApp/2.1 (+https://example.org)" });
        using var activity = new Activity("test").Start();
        await fetcher.FetchAsync(new Uri("http://site.test/#fragment"));
        Assert.Equal(2, web.Requests.Count);
        Assert.All(web.Requests, request =>
        {
            Assert.Equal("MyApp/2.1 (+https://example.org)", request.Headers["User-Agent"]);
            Assert.Equal(["Accept", "Accept-Encoding", "Host", "User-Agent"], request.Headers.Keys.Order(StringComparer.Ordinal));
        });
    }

    [Theory]
    [InlineData("")]
    [InlineData("a\r\nX-Evil: 1")]
    public void An_invalid_user_agent_is_refused(string userAgent) =>
        Assert.ThrowsAny<ArgumentException>(() => new WebPageFetcher(new WebPageFetcherOptions(userAgent)));

    [Fact]
    public async Task Cancelling_ends_the_request_and_is_not_an_error_of_the_package()
    {
        using var cancel = new CancellationTokenSource();
        await using var web = new FakeWeb().Raw("site.test/", async (_, stream, token) =>
        {
            await stream.WriteAsync("HTTP/1.1 200 OK\r\nContent-Type: text/html\r\n\r\n<p>"u8.ToArray(), token);
            await cancel.CancelAsync();
            await Task.Delay(Timeout.Infinite, token);
        });
        using var fetcher = web.Fetcher();

        var exception = await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await fetcher.FetchAsync(new Uri("http://site.test/"), cancel.Token));

        Assert.Equal(cancel.Token, exception.CancellationToken);
        var measured = Assert.Single(web.Events.OfType<WebOperationMeasured>());
        Assert.Equal((WebOperationOutcome.Cancelled, (string?)null), (measured.Outcome, measured.ErrorCode));
    }

    [Fact]
    public async Task Every_fetch_publishes_one_event_without_an_address()
    {
        await using var web = new FakeWeb().Page("site.test/", "<p>text</p>");
        using var fetcher = web.Fetcher();
        await fetcher.FetchAsync(new Uri("http://site.test/"));
        await Fails(fetcher, "http://127.0.0.1/", EngineMessageCodes.WebAddressBlocked);

        var events = web.Events.OfType<WebOperationMeasured>();
        Assert.Equal([WebOperationOutcome.Completed, WebOperationOutcome.Failed], events.Select(measured => measured.Outcome));
        Assert.True(events[0].Duration > TimeSpan.Zero);
        Assert.Equal(11, events[0].Bytes);
        Assert.Equal(EngineMessageCodes.WebAddressBlocked, events[1].ErrorCode);
        Assert.All(events, measured => Assert.DoesNotContain("site.test", measured.ToString(), StringComparison.Ordinal));
    }

    [Fact]
    public async Task Requests_to_one_host_keep_their_distance()
    {
        var time = new VirtualTimeProvider();
        var interval = TimeSpan.FromSeconds(1);
        await using var web = new FakeWeb().Page("site.test/", "<p>a</p>").Page("other.test/", "<p>b</p>");
        using var fetcher = web.Fetcher(options => options with { MinHostInterval = interval, TimeProvider = time });
        // Every request takes its place before its call returns.
        var fetches = Enumerable.Range(0, 3).Select(_ => fetcher.FetchAsync(new Uri("http://site.test/")).AsTask()).ToArray();
        await fetches[0];
        await fetcher.FetchAsync(new Uri("http://other.test/"));
        for (var i = 1; i < fetches.Length; i++)
        {
            time.Advance(interval - TimeSpan.FromMilliseconds(1));
            Assert.Equal(i, web.Requests.Count(request => request.Host == "site.test"));
            Assert.False(fetches[i].IsCompleted);
            time.Advance(TimeSpan.FromMilliseconds(1));
            await fetches[i];
        }
        Assert.Equal([TimeSpan.Zero, TimeSpan.Zero, interval, 2 * interval],
            web.Events.OfType<WebOperationMeasured>().Select(measured => measured.Waiting));
    }

    [Fact]
    public async Task A_request_whose_turn_comes_after_the_time_limit_fails_at_once()
    {
        await using var web = new FakeWeb().Page("site.test/", "<p>a</p>");
        using var fetcher = web.Fetcher(options => options with { MinHostInterval = TimeSpan.FromMinutes(1) });
        await fetcher.FetchAsync(new Uri("http://site.test/"));
        await Fails(fetcher, "http://SITE.test./", EngineMessageCodes.WebHostBusy);
        Assert.Single(web.Requests);
    }

    [Fact]
    public void The_limiter_gives_places_in_order_and_forgets_old_hosts()
    {
        var time = new ManualTime();
        var limiter = new HostRateLimiter(TimeSpan.FromSeconds(2), time);
        var longest = TimeSpan.FromSeconds(5);
        Assert.Equal([TimeSpan.Zero, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4), null],
            Enumerable.Range(0, 4).Select(_ => limiter.Reserve("a", longest)));
        time.Seconds = 5;
        Assert.Equal(TimeSpan.FromSeconds(1), limiter.Reserve("A", longest));
        for (var i = 0; i < 5000; i++)
        {
            time.Seconds += 1;
            Assert.Equal(TimeSpan.Zero, limiter.Reserve($"host{i}", longest));
        }
        Assert.True(limiter.Count <= 1024);
    }

    private sealed class ManualTime : TimeProvider
    {
        public long Seconds { get; set; }

        public override long TimestampFrequency => 1000;

        public override long GetTimestamp() => Seconds * 1000;
    }
}
