// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Collections.Concurrent;
using System.Net;

namespace ContextIndex.Engine.WebSearch.Tests;

/// <summary>The application can refuse connections the rules allow, and never opens one they refuse.</summary>
public sealed class ConnectionFilterTests
{
    private static readonly IPAddress Public = IPAddress.Parse(FakeWeb.PublicAddress);

    private static async Task Refused(WebPageFetcher fetcher, string url, string code = EngineMessageCodes.WebAddressBlocked)
    {
        var exception = await Assert.ThrowsAsync<WebSearchException>(async () => await fetcher.FetchAsync(new Uri(url)));
        Assert.Equal(code, exception.ErrorCode);
    }

    [Theory]
    [InlineData("http://site.test/")]
    [InlineData("http://93.184.216.34/")]
    [InlineData("http://[2606:4700:4700::1111]/")]
    public async Task A_refused_connection_is_not_opened(string url)
    {
        await using var web = new FakeWeb();
        using var fetcher = web.Fetcher(options => options with { ConnectionFilter = _ => false });
        await Refused(fetcher, url);
        Assert.Empty(web.Connections);
    }

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("10.1.2.3")]
    [InlineData("192.168.1.1")]
    [InlineData("169.254.169.254")]
    [InlineData("100.100.100.200")]
    [InlineData("::1")]
    [InlineData("::ffff:127.0.0.1")]
    [InlineData("fe80::1")]
    [InlineData("fc00::1")]
    public async Task A_filter_that_accepts_everything_opens_nothing(string address)
    {
        await using var web = new FakeWeb().Name("name.test", address).Redirect("site.test/", "http://name.test/");
        var asked = new ConcurrentQueue<WebConnectionTarget>();
        using var fetcher = web.Fetcher(options => options with { ConnectionFilter = target => { asked.Enqueue(target); return true; } });
        var host = address.Contains(':', StringComparison.Ordinal) ? $"[{address}]" : address;

        await Refused(fetcher, $"http://{host}/");
        await Refused(fetcher, "http://name.test/");
        await Refused(fetcher, "http://site.test/");

        // Only the public page that redirects was asked about and reached.
        Assert.Equal(new WebConnectionTarget("site.test", 80, Public), Assert.Single(asked));
        Assert.Equal(Public, Assert.Single(web.Connections).Address);
    }

    [Theory]
    [InlineData("http://Site.Test./", "site.test", "93.184.216.34")]
    [InlineData("http://bücher.test/", "xn--bcher-kva.test", "93.184.216.34")]
    [InlineData("http://mapped.test/", "mapped.test", "8.8.8.8")]
    [InlineData("http://[2606:4700:4700::1111]/", "2606:4700:4700::1111", "2606:4700:4700::1111")]
    [InlineData("http://0x08.8.8.8/", "8.8.8.8", "8.8.8.8")]
    public async Task The_filter_gets_one_spelling_of_host_and_address(string url, string host, string address)
    {
        await using var web = new FakeWeb().Name("mapped.test", "::ffff:8.8.8.8");
        WebConnectionTarget? asked = null;
        using var fetcher = web.Fetcher(options => options with { ConnectionFilter = target => { asked = target; return false; } });
        await Refused(fetcher, url);
        Assert.Equal(new WebConnectionTarget(host, 80, IPAddress.Parse(address)), asked);
    }

    [Fact]
    public async Task The_filter_is_asked_again_after_a_redirect()
    {
        await using var web = new FakeWeb().Redirect("site.test/", "http://other.test/").Page("other.test/", "<p>text</p>");
        using var fetcher = web.Fetcher(options => options with { ConnectionFilter = target => target.Host != "other.test" });
        await Refused(fetcher, "http://site.test/");
        Assert.Single(web.Connections);
    }

    [Fact]
    public async Task The_filter_is_asked_for_every_answer_of_the_resolver()
    {
        await using var web = new FakeWeb().Page("rebind.test/", "<p>first</p>").Name("rebind.test", FakeWeb.PublicAddress, "8.8.8.8");
        using var fetcher = web.Fetcher(options => options with { ConnectionFilter = target => target.Address.Equals(Public) });
        Assert.Equal("first", (await fetcher.FetchAsync(new Uri("http://rebind.test/"))).Text.Value);
        await Refused(fetcher, "http://rebind.test/");
        Assert.Equal(Public, Assert.Single(web.Connections).Address);
    }

    [Fact]
    public async Task Of_many_addresses_only_the_accepted_one_is_used()
    {
        // More refused addresses than are tried for one name: they take no place of the accepted one.
        var refused = Enumerable.Range(1, 12).Select(number => $"8.8.4.{number}");
        await using var web = new FakeWeb().Page("many.test/", "<p>text</p>").Name("many.test", string.Join(',', refused.Append(FakeWeb.PublicAddress)));
        using var fetcher = web.Fetcher(options => options with { ConnectionFilter = target => target.Address.Equals(Public) });
        await fetcher.FetchAsync(new Uri("http://many.test/"));
        Assert.Equal(Public, Assert.Single(web.Connections).Address);
    }

    [Fact]
    public async Task An_internal_target_can_be_refused_by_its_address()
    {
        await using var web = new FakeWeb().Page("wiki.lan/", "<p>internal</p>").Name("wiki.lan", "192.168.1.5", "127.0.0.1");
        using var fetcher = web.Fetcher(options => options with
        {
            InternalTargets = [new("wiki.lan", 80)],
            ConnectionFilter = target => !IPAddress.IsLoopback(target.Address),
        });
        Assert.Equal("internal", (await fetcher.FetchAsync(new Uri("http://wiki.lan/"))).Text.Value);
        await Refused(fetcher, "http://wiki.lan/");
        Assert.Equal("192.168.1.5", Assert.Single(web.Connections).Address.ToString());
    }

    [Fact]
    public async Task A_filter_that_throws_opens_nothing()
    {
        await using var web = new FakeWeb();
        using var fetcher = web.Fetcher(options => options with { ConnectionFilter = _ => throw new InvalidOperationException("broken") });
        await Refused(fetcher, "http://site.test/", EngineMessageCodes.WebRequestFailed);
        Assert.Empty(web.Connections);
    }

    [Fact]
    public async Task The_search_instance_can_be_limited_to_public_addresses()
    {
        await using var web = new FakeWeb().Answer("searx.test/search", """{"results": []}"""u8.ToArray(), "application/json")
            .Name("searx.test", FakeWeb.PublicAddress, "192.168.1.9");
        using var provider = web.Searxng("http://searx.test/", options => options with
        {
            AllowHttp = true,
            ConnectionFilter = target => WebAddresses.IsPublic(target.Address),
        });
        Assert.Empty(await provider.SearchAsync(new WebSearchQuery("x")));
        var exception = await Assert.ThrowsAsync<WebSearchException>(async () => await provider.SearchAsync(new WebSearchQuery("x")));
        Assert.Equal(EngineMessageCodes.WebAddressBlocked, exception.ErrorCode);
        Assert.Equal(Public, Assert.Single(web.Connections).Address);
    }

    [Theory]
    [InlineData("8.8.8.8", true)]
    [InlineData("::ffff:8.8.8.8", true)]
    [InlineData("2606:4700:4700::1111", true)]
    [InlineData("127.0.0.1", false)]
    [InlineData("::ffff:127.0.0.1", false)]
    [InlineData("::ffff:169.254.169.254", false)]
    [InlineData("168.63.129.16", false)]
    [InlineData("10.0.0.1", false)]
    [InlineData("::1", false)]
    [InlineData("fe80::1%3", false)]
    [InlineData("64:ff9b::a9fe:a9fe", false)]
    public void The_public_rule_reads_every_form_of_an_address(string address, bool isPublic) =>
        Assert.Equal(isPublic, WebAddresses.IsPublic(IPAddress.Parse(address)));

    [Fact]
    public void The_public_rule_needs_an_address() => Assert.Throws<ArgumentNullException>(() => WebAddresses.IsPublic(null!));
}
