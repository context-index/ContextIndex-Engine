// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Net;
using System.Text;

namespace ContextIndex.Engine.WebSearch.Tests;

/// <summary>The fake web itself: what a client sends must not become a failure of the test that uses it.</summary>
public sealed class FakeWebTests
{
    /// <summary>
    /// The fake web speaks no TLS, so an https request sends it a TLS client hello. Its random bytes (more than 1,000 with the post-quantum key
    /// share of OpenSSL 3.5) sometimes hold an empty line, and the fake web used to read what came before as a request and fail on it.
    /// Every case ends with its first empty line: bytes the fake web has not read when it closes would reset the connection.
    /// </summary>
    [Theory]
    [InlineData("\u0016\u0003\u0001\u0006\u00F4\u0001\nx\u00C3\u0007\n\n")]
    [InlineData("\u0016\u0003\u0001\u0006\u00F4\u0001\u0000\n\r\n")]
    [InlineData("\r\n")]
    [InlineData("GET\r\n\r\n")]
    [InlineData("GET / HTTP/1.1\r\nno colon\r\n\r\n")]
    [InlineData("GET / HTTP/1.1\r\nAccept: */*\r\n\r\n")]
    [InlineData("GET / HTTP/1.1\r\nHost: a.test\r\nHost: b.test\r\n\r\n")]
    public async Task Bytes_that_are_no_request_get_a_bad_request(string sent)
    {
        var token = TestContext.Current.CancellationToken;
        var web = new FakeWeb();
        string answer;
        await using (var stream = await web.ConnectAsync(new IPEndPoint(IPAddress.Parse(FakeWeb.PublicAddress), 443), token))
        {
            await stream.WriteAsync(Encoding.Latin1.GetBytes(sent), token);
            using var reader = new StreamReader(stream, Encoding.Latin1);
            answer = await reader.ReadToEndAsync(token);
        }
        await web.DisposeAsync();
        Assert.StartsWith("HTTP/1.1 400 ", answer, StringComparison.Ordinal);
        Assert.Empty(web.Requests);
    }

    [Fact]
    public async Task A_request_with_a_header_without_a_space_is_read()
    {
        var token = TestContext.Current.CancellationToken;
        await using var web = new FakeWeb().Page("a.test/", "<p>x</p>");
        await using var stream = await web.ConnectAsync(new IPEndPoint(IPAddress.Parse(FakeWeb.PublicAddress), 80), token);
        await stream.WriteAsync("GET / HTTP/1.1\r\nHost:a.test\r\n\r\n"u8.ToArray(), token);
        using var reader = new StreamReader(stream, Encoding.Latin1);
        Assert.StartsWith("HTTP/1.1 200 ", await reader.ReadToEndAsync(token), StringComparison.Ordinal);
        Assert.Equal("a.test", Assert.Single(web.Requests).Host);
    }
}
