// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.IO.Compression;
using System.Text;
using ContextIndex.Engine.Testing;

namespace ContextIndex.Engine.WebSearch.Tests;

/// <summary>Answers of broken and hostile servers: every one gives a result or a <see cref="WebSearchException"/> with a code.</summary>
[Collection(nameof(Robustness))]
public sealed class WebRobustnessTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(60);

    private static byte[] Packed(string encoding, byte[] content)
    {
        var packed = new MemoryStream();
        using (Stream stream = encoding switch
        {
            "gzip" => new GZipStream(packed, CompressionLevel.Fastest, leaveOpen: true),
            "br" => new BrotliStream(packed, CompressionLevel.Fastest, leaveOpen: true),
            _ => new ZLibStream(packed, CompressionLevel.Fastest, leaveOpen: true),
        })
        {
            stream.Write(content);
        }
        return packed.ToArray();
    }

    [Theory]
    [InlineData("gzip")]
    [InlineData("br")]
    [InlineData("deflate")]
    public Task Damaged_compressed_pages_have_a_code(string encoding)
    {
        var page = Encoding.UTF8.GetBytes("<html><body><p>" + string.Join(' ', Enumerable.Range(0, 2000)) + "</p></body></html>");
        return HostileInput.ReadAllAsync(
            $"web page, damaged {encoding}", HostileInput.Damaged(Packed(encoding, page), HostileInput.Rounds(60)),
            async (bytes, token) =>
            {
                await using var web = new FakeWeb().Answer("site.test/", bytes, "text/html", headers: $"Content-Encoding: {encoding}\r\n");
                using var fetcher = web.Fetcher();
                await fetcher.FetchAsync(new Uri("http://site.test/"), token);
            },
            exception => exception is WebSearchException, Limit);
    }

    [Theory]
    [InlineData("text/html")]
    [InlineData("text/html; charset=utf-16")]
    [InlineData("text/html; charset=utf-16be")]
    [InlineData("text/html; charset=iso-2022-jp")]
    [InlineData("text/html; charset=gb18030")]
    [InlineData("text/html; charset=utf-7")]
    [InlineData("text/html; charset=\"")]
    [InlineData("text/plain")]
    public Task Damaged_pages_are_read_or_have_a_code(string contentType) => HostileInput.ReadAllAsync(
        $"web page, damaged, {contentType}",
        HostileInput.Damaged(
            "<!doctype html><html><head><meta charset=shift_jis><title>T</title></head><body><main><h1>A</h1><p>b &amp; \u00E4</p></main></body></html>"u8.ToArray(),
            HostileInput.Rounds(60)),
        async (bytes, token) =>
        {
            await using var web = new FakeWeb().Answer("site.test/", bytes, contentType);
            using var fetcher = web.Fetcher();
            await fetcher.FetchAsync(new Uri("http://site.test/"), token);
        },
        exception => exception is WebSearchException, Limit);

    [Theory]
    [InlineData("http://[")]
    [InlineData("//[")]
    [InlineData("http://a..b/")]
    [InlineData("http://xn--/")]
    [InlineData("http://xn--a-ecp.ru\u0600/")]
    [InlineData("http://\uFF0E\uFF0E/")]
    [InlineData("http://site.test:99999999/")]
    [InlineData("http://%00/")]
    [InlineData("http://a%zz/")]
    [InlineData("file:///etc/passwd")]
    [InlineData("\\\\server\\share")]
    [InlineData("data:text/html,x")]
    [InlineData("")]
    public async Task A_redirect_to_a_strange_address_has_a_code(string location)
    {
        await using var web = new FakeWeb().Redirect("site.test/", location);
        using var fetcher = web.Fetcher();
        var result = await HostileInput.MeasureAsync(
            $"web page, redirect to '{location}'", async token => await fetcher.FetchAsync(new Uri("http://site.test/"), token), Limit);
        Assert.True(result.Failure is null or WebSearchException, result.Failure?.ToString());
    }

    /// <summary>As long as the largest page the options allow would be too slow for a test; the cost grows with the size.</summary>
    [Theory]
    [InlineData("<div>")]
    [InlineData("<p>")]
    [InlineData("<li>")]
    [InlineData("<b><p>")]
    [InlineData("<a><td>")]
    [InlineData("</b>")]
    [InlineData("<dt></dd>")]
    [InlineData("<a hidden style=x role=main>")]
    [InlineData("<h1></h1>x")]
    [InlineData("<!--")]
    [InlineData("&")]
    [InlineData("<svg><svg/>")]
    [InlineData("<main></main>x")]
    [InlineData("\0")]
    public async Task Large_pages_of_any_shape_cost_linear_time(string piece)
    {
        var html = string.Concat(Enumerable.Repeat("<div><b>", 250)) + HostileInput.Repeat(piece, 8_000_000);
        var result = await HostileInput.MeasureAsync(
            $"web page, 8 MB of '{piece.Replace("\0", "NUL", StringComparison.Ordinal)}'",
            token =>
            {
                PageText.Extract(html, 100_000, token);
                return Task.CompletedTask;
            }, Limit);
        Assert.Null(result.Failure);
        Assert.InRange(result.PeakGrowthBytes, long.MinValue, 2L << 30);
    }

    [Fact]
    public async Task Wrong_search_answers_have_a_code()
    {
        static (string, byte[]) Json(string name, string json) => (name, Encoding.UTF8.GetBytes(json));
        var valid = Encoding.UTF8.GetBytes("{\"results\":[{\"url\":\"https://a.test/\",\"title\":\"t\",\"content\":\"c\"}]}");
        (string, byte[])[] inputs =
        [
            Json("deep lists", "{\"results\":" + new string('[', 100_000) + new string(']', 100_000) + "}"),
            Json("deep objects", HostileInput.Repeat("{\"results\":", 1_000_000)),
            Json("a list", "[]"), Json("a number", "1"), Json("null", "null"), Json("nothing", ""), Json("results null", "{\"results\":null}"),
            Json("results of other types", "{\"results\":[1,\"a\",null,[],{},{\"url\":1},{\"url\":null,\"title\":{}}]}"),
            Json("half a surrogate pair", "{\"results\":[{\"url\":\"https://a.test/\",\"title\":\"\\ud800\"}]}"),
            Json("wrong escape in a name", "{\"results\":[{\"\\ud800\":1}]}"),
            Json("strange addresses", "{\"results\":[" + string.Join(',', new[] { "http://[", "//x", "https://xn--/", "https://a..b/", "https://%00/", "https://\\u0000/", "https://\\uD800/", "javascript:x", "https://\\uFF0E/" }
                .Select(url => $"{{\"url\":\"{url}\"}}")) + "]}"),
            Json("a huge text", "{\"results\":[{\"url\":\"https://a.test/\",\"title\":\"" + new string('x', 1_500_000) + "\"}]}"),
            Json("many results", "{\"results\":[" + HostileInput.Repeat("{\"url\":\"a\"},", 1_500_000) + "{}]}"),
            .. HostileInput.Damaged(valid, HostileInput.Rounds(60)),
        ];
        await HostileInput.ReadAllAsync("web search, wrong answers", inputs, async (bytes, token) =>
        {
            await using var web = new FakeWeb().Name("search.test", "127.0.0.1").Answer("search.test/search", bytes, "application/json");
            using var provider = web.Searxng("http://search.test/");
            foreach (var hit in await provider.SearchAsync(new WebSearchQuery("q"), token))
            {
                // What a caller does with every hit.
                // The fake web speaks no TLS: an https address only ends with the timeout.
                using var fetcher = web.Fetcher(options => options with { Timeout = TimeSpan.FromMilliseconds(300) });
                try
                {
                    await fetcher.FetchAsync(hit.Url, token);
                }
                catch (WebSearchException)
                {
                }
            }
        }, exception => exception is WebSearchException, Limit);
    }

    [Theory]
    [InlineData("HTTP/1.1 200 OK\r\nContent-Type: text/html\r\nContent-Length: 999999999999999\r\n\r\n<p>x")]
    [InlineData("HTTP/1.1 200 OK\r\nContent-Type: text/html\r\nContent-Length: -1\r\n\r\n<p>x")]
    [InlineData("HTTP/1.1 200 OK\r\nContent-Type: text/html\r\nTransfer-Encoding: chunked\r\n\r\nFFFFFFFFFFFFFFFF\r\nx")]
    [InlineData("HTTP/1.1 200 OK\r\nContent-Type: text/html\r\nTransfer-Encoding: chunked\r\n\r\nxyz\r\n")]
    [InlineData("HTTP/1.1 200 OK\r\nContent-Type: ;;;;\r\n\r\nx")]
    [InlineData("HTTP/1.1 999999 ?\r\n\r\n")]
    [InlineData("HTTP/9.9 200 OK\r\n\r\n")]
    [InlineData("\0\0\0\0\r\n\r\n")]
    [InlineData("HTTP/1.1 302 Found\r\n\r\n")]
    [InlineData("")]
    public async Task Broken_http_has_a_code(string answer)
    {
        await using var web = new FakeWeb().Raw("site.test/", async (_, stream, token) => await stream.WriteAsync(Encoding.Latin1.GetBytes(answer), token));
        using var fetcher = web.Fetcher(options => options with { Timeout = TimeSpan.FromSeconds(10) });
        var name = answer.Length == 0 ? "nothing" : answer.Replace("\0", "NUL", StringComparison.Ordinal).ReplaceLineEndings("|");
        var result = await HostileInput.MeasureAsync(
            $"web page, http '{name}'", async token => await fetcher.FetchAsync(new Uri("http://site.test/"), token), Limit);
        Assert.True(result.Failure is null or WebSearchException, result.Failure?.ToString());
    }
}
