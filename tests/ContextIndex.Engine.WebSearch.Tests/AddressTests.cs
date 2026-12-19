// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Net;

namespace ContextIndex.Engine.WebSearch.Tests;

/// <summary>Requests reach only public addresses and the targets the host allowed.</summary>
public sealed class AddressTests
{
    private static async Task<WebSearchException> Refused(WebPageFetcher fetcher, string url, string code)
    {
        var exception = await Assert.ThrowsAsync<WebSearchException>(async () => await fetcher.FetchAsync(new Uri(url)));
        Assert.Equal(code, exception.ErrorCode);
        return exception;
    }

    [Theory]
    [InlineData("0.0.0.0")]
    [InlineData("10.1.2.3")]
    [InlineData("100.64.0.1")]
    [InlineData("100.100.100.200")]
    [InlineData("127.0.0.1")]
    [InlineData("127.8.8.8")]
    [InlineData("168.63.129.16")]
    [InlineData("169.254.169.254")]
    [InlineData("172.16.0.1")]
    [InlineData("172.31.255.255")]
    [InlineData("192.0.0.192")]
    [InlineData("192.168.1.1")]
    [InlineData("198.18.0.1")]
    [InlineData("203.0.113.9")]
    [InlineData("224.0.0.1")]
    [InlineData("255.255.255.255")]
    [InlineData("::")]
    [InlineData("::1")]
    [InlineData("::ffff:127.0.0.1")]
    [InlineData("::ffff:169.254.169.254")]
    [InlineData("::7f00:1")]
    [InlineData("64:ff9b::a9fe:a9fe")]
    [InlineData("2001::1")]
    [InlineData("2001:db8::1")]
    [InlineData("2002:7f00:1::")]
    [InlineData("fc00::1")]
    [InlineData("fd00:ec2::254")]
    [InlineData("fe80::1")]
    [InlineData("fec0::1")]
    [InlineData("ff02::1")]
    public async Task An_address_that_is_not_public_is_refused_in_a_url_and_behind_a_name(string address)
    {
        await using var web = new FakeWeb().Name("name.test", address);
        using var fetcher = web.Fetcher();
        var host = address.Contains(':', StringComparison.Ordinal) ? $"[{address}]" : address;

        await Refused(fetcher, $"http://{host}/", EngineMessageCodes.WebAddressBlocked);
        await Refused(fetcher, "http://name.test/", EngineMessageCodes.WebAddressBlocked);

        Assert.Empty(web.Connections);
    }

    [Theory]
    [InlineData("8.8.8.8")]
    [InlineData("172.32.0.1")]
    [InlineData("100.128.0.1")]
    [InlineData("2606:4700:4700::1111")]
    public void A_public_address_is_public(string address) => Assert.True(WebAddressRules.IsPublic(WebAddressRules.Normalize(IPAddress.Parse(address))));

    [Theory]
    [InlineData("http://2130706433/")]
    [InlineData("http://0x7f.0.0.1/")]
    [InlineData("http://0177.0.0.1/")]
    [InlineData("http://127.1/")]
    [InlineData("http://127。0。0。1/")]
    [InlineData("http://[::ffff:7f00:1]/")]
    [InlineData("http://[fe80::1%251]/")]
    public async Task Another_spelling_of_an_internal_address_is_refused(string url)
    {
        // A spelling .NET does not read as an address is a name; the system would then read it as this one.
        await using var web = new FakeWeb();
        using var fetcher = web.Fetcher(options => options with { Resolver = new Fixed(IPAddress.Loopback) });
        await Refused(fetcher, url, EngineMessageCodes.WebAddressBlocked);
        Assert.Empty(web.Connections);
    }

    [Fact]
    public async Task The_system_resolver_does_not_open_localhost()
    {
        await using var web = new FakeWeb();
        using var fetcher = web.Fetcher(options => options with { Resolver = null });
        await Refused(fetcher, "http://localhost/", EngineMessageCodes.WebAddressBlocked);
        Assert.Empty(web.Connections);
    }

    [Theory]
    [InlineData("http://169.254.169.254/latest/meta-data/")]
    [InlineData("http://127.0.0.1/")]
    [InlineData("http://metadata.test/")]
    [InlineData("//10.0.0.1/")]
    public async Task A_redirect_to_an_internal_address_is_refused(string location)
    {
        await using var web = new FakeWeb().Redirect("site.test/", location).Name("metadata.test", "169.254.169.254");
        using var fetcher = web.Fetcher();

        await Refused(fetcher, "http://site.test/", EngineMessageCodes.WebAddressBlocked);

        Assert.Equal(IPAddress.Parse(FakeWeb.PublicAddress), Assert.Single(web.Connections).Address);
    }

    [Theory]
    [InlineData("file:///etc/passwd")]
    [InlineData("ftp://site.test/")]
    [InlineData("gopher://site.test/")]
    [InlineData("http://user:secret@site.test/")]
    [InlineData("http://site.test:22/")]
    public async Task A_redirect_to_a_url_that_is_not_allowed_is_refused(string location)
    {
        await using var web = new FakeWeb().Redirect("site.test/", location);
        using var fetcher = web.Fetcher();
        await Refused(fetcher, "http://site.test/", EngineMessageCodes.WebUrlNotAllowed);
        Assert.Single(web.Connections);
    }

    [Fact]
    public async Task A_name_that_changes_its_address_is_checked_for_every_connection()
    {
        await using var web = new FakeWeb().Page("rebind.test/", "<p>first</p>").Name("rebind.test", FakeWeb.PublicAddress, "169.254.169.254");
        using var fetcher = web.Fetcher();

        Assert.Equal("first", (await fetcher.FetchAsync(new Uri("http://rebind.test/"))).Text.Value);
        await Refused(fetcher, "http://rebind.test/", EngineMessageCodes.WebAddressBlocked);

        // One question per connection: the checked answer is the one that is used.
        Assert.Equal(2, web.Resolved.Count);
        Assert.Equal(IPAddress.Parse(FakeWeb.PublicAddress), Assert.Single(web.Connections).Address);
    }

    [Fact]
    public async Task A_name_that_changes_during_a_redirect_to_itself_is_refused()
    {
        await using var web = new FakeWeb().Redirect("rebind.test/", "/again").Page("rebind.test/again", "<p>secret</p>")
            .Name("rebind.test", FakeWeb.PublicAddress, "127.0.0.1");
        using var fetcher = web.Fetcher();
        await Refused(fetcher, "http://rebind.test/", EngineMessageCodes.WebAddressBlocked);
        Assert.Single(web.Connections);
    }

    [Fact]
    public async Task Of_several_addresses_only_the_public_one_is_used()
    {
        await using var web = new FakeWeb().Page("mixed.test/", "<p>text</p>").Name("mixed.test", $"127.0.0.1,::1,{FakeWeb.PublicAddress}");
        using var fetcher = web.Fetcher();
        await fetcher.FetchAsync(new Uri("http://mixed.test/"));
        Assert.Equal(IPAddress.Parse(FakeWeb.PublicAddress), Assert.Single(web.Connections).Address);
    }

    [Fact]
    public async Task An_allowed_internal_server_is_read_and_only_on_its_port()
    {
        await using var web = new FakeWeb().Page("wiki.lan:8080/", "<p>internal</p>").Name("wiki.lan", "192.168.1.5");
        using var fetcher = web.Fetcher(options => options with { AllowHttp = false, InternalTargets = [new("Wiki.LAN", 8080)] });

        Assert.Equal("internal", (await fetcher.FetchAsync(new Uri("http://wiki.lan:8080/"))).Text.Value);
        await Refused(fetcher, "http://wiki.lan:8081/", EngineMessageCodes.WebUrlNotAllowed);
        await Refused(fetcher, "https://wiki.lan/", EngineMessageCodes.WebAddressBlocked);
        await Refused(fetcher, "http://192.168.1.5:8080/", EngineMessageCodes.WebAddressBlocked);

        Assert.Single(web.Connections);
    }

    [Theory]
    [InlineData("169.254.169.254")]
    [InlineData("100.100.100.200")]
    [InlineData("fd00:ec2::254")]
    [InlineData("fe80::1")]
    [InlineData("224.0.0.1")]
    public async Task A_name_in_the_list_does_not_open_metadata_services(string address)
    {
        await using var web = new FakeWeb().Name("wiki.lan", address);
        using var fetcher = web.Fetcher(options => options with { InternalTargets = [new("wiki.lan", 80)] });
        await Refused(fetcher, "http://wiki.lan/", EngineMessageCodes.WebAddressBlocked);
        Assert.Empty(web.Connections);
    }

    [Fact]
    public async Task An_IPv4_address_in_IPv6_form_follows_the_rules_of_IPv4()
    {
        await using var web = new FakeWeb().Page("site.test/", "<p>public</p>").Page("wiki.lan/", "<p>internal</p>")
            .Name("site.test", $"::ffff:{FakeWeb.PublicAddress}").Name("wiki.lan", "::ffff:10.0.0.1").Name("other.lan", "::ffff:169.254.169.254");
        using var fetcher = web.Fetcher(options => options with { InternalTargets = [new("wiki.lan", 80), new("other.lan", 80)] });
        Assert.Equal("public", (await fetcher.FetchAsync(new Uri("http://site.test/"))).Text.Value);
        Assert.Equal("internal", (await fetcher.FetchAsync(new Uri("http://wiki.lan/"))).Text.Value);
        await Refused(fetcher, "http://other.lan/", EngineMessageCodes.WebAddressBlocked);
        Assert.Equal([FakeWeb.PublicAddress, "10.0.0.1"], web.Connections.Select(endpoint => endpoint.Address.ToString()));
    }

    [Fact]
    public async Task An_address_in_the_list_opens_only_itself()
    {
        await using var web = new FakeWeb().Page("10.0.0.5/", "<p>internal</p>").Name("name.test", "10.0.0.5");
        using var fetcher = web.Fetcher(options => options with { InternalTargets = [new("10.0.0.5", 80)] });

        Assert.Equal("internal", (await fetcher.FetchAsync(new Uri("http://10.0.0.5/"))).Text.Value);
        await Refused(fetcher, "http://10.0.0.6/", EngineMessageCodes.WebAddressBlocked);
        await Refused(fetcher, "http://name.test/", EngineMessageCodes.WebAddressBlocked);
    }

    [Fact]
    public async Task A_public_page_cannot_redirect_to_an_allowed_internal_server()
    {
        await using var web = new FakeWeb().Redirect("site.test/", "http://wiki.lan:8080/delete").Name("wiki.lan", "192.168.1.5");
        using var fetcher = web.Fetcher(options => options with { InternalTargets = [new("wiki.lan", 8080)] });
        await Refused(fetcher, "http://site.test/", EngineMessageCodes.WebAddressBlocked);
        Assert.Single(web.Connections);
    }

    [Fact]
    public async Task Http_is_refused_by_default_also_after_a_redirect()
    {
        await using var web = new FakeWeb().Redirect("wiki.lan:8080/", "http://site.test/").Name("wiki.lan", "10.0.0.1");
        using var fetcher = web.Fetcher(options => options with { AllowHttp = false, InternalTargets = [new("wiki.lan", 8080)] });
        await Refused(fetcher, "http://site.test/", EngineMessageCodes.WebUrlNotAllowed);
        await Refused(fetcher, "http://wiki.lan:8080/", EngineMessageCodes.WebUrlNotAllowed);
        Assert.Single(web.Connections);
    }

    [Theory]
    [InlineData("*.lan")]
    [InlineData("http://wiki.lan")]
    [InlineData("10.0.0.0/8")]
    [InlineData("")]
    public void A_target_that_is_not_one_host_is_refused(string host) =>
        Assert.ThrowsAny<ArgumentException>(() => new WebPageFetcher(new("Tests/1.0") { InternalTargets = [new(host, 80)] }));

    private sealed class Fixed(IPAddress address) : IWebHostResolver
    {
        public ValueTask<IReadOnlyList<IPAddress>> ResolveAsync(string host, CancellationToken cancellationToken = default) => new([address]);
    }
}
