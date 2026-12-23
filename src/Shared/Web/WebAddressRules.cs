// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Net;
using System.Net.Sockets;

namespace ContextIndex.Engine;

/// <summary>
/// Which addresses a request may reach. All methods expect addresses from <see cref="Normalize"/>. This file is compiled into every package that
/// connects to an address of the application, so that they agree on what is public.
/// </summary>
internal static class WebAddressRules
{
    private static readonly IPNetwork[] NotPublicV4 =
    [
        IPNetwork.Parse("0.0.0.0/8"),
        IPNetwork.Parse("10.0.0.0/8"),
        IPNetwork.Parse("100.64.0.0/10"), // carrier-grade NAT
        IPNetwork.Parse("127.0.0.0/8"),
        IPNetwork.Parse("169.254.0.0/16"), // link-local, cloud metadata
        IPNetwork.Parse("172.16.0.0/12"),
        IPNetwork.Parse("192.0.0.0/24"),
        IPNetwork.Parse("192.0.2.0/24"),
        IPNetwork.Parse("192.88.99.0/24"),
        IPNetwork.Parse("192.168.0.0/16"),
        IPNetwork.Parse("198.18.0.0/15"),
        IPNetwork.Parse("198.51.100.0/24"),
        IPNetwork.Parse("203.0.113.0/24"),
        IPNetwork.Parse("224.0.0.0/3"), // multicast, reserved, broadcast
    ];

    private static readonly IPNetwork GlobalV6 = IPNetwork.Parse("2000::/3");

    private static readonly IPNetwork[] NotPublicV6 =
    [
        IPNetwork.Parse("2001::/23"), // Teredo, benchmarking, ORCHID
        IPNetwork.Parse("2001:db8::/32"),
        IPNetwork.Parse("2002::/16"), // 6to4: a relay forwards to the IPv4 address inside
        IPNetwork.Parse("3fff::/20"),
    ];

    /// <summary>What a host name in the list of internal targets opens.</summary>
    private static readonly IPNetwork[] Internal =
    [
        IPNetwork.Parse("10.0.0.0/8"),
        IPNetwork.Parse("100.64.0.0/10"),
        IPNetwork.Parse("127.0.0.0/8"),
        IPNetwork.Parse("172.16.0.0/12"),
        IPNetwork.Parse("192.168.0.0/16"),
        IPNetwork.Parse("::1/128"),
        IPNetwork.Parse("fc00::/7"),
    ];

    /// <summary>Metadata services outside the link-local range; some of them have addresses that look public or private.</summary>
    private static readonly IPAddress[] Metadata =
    [
        IPAddress.Parse("168.63.129.16"),
        IPAddress.Parse("100.100.100.200"),
        IPAddress.Parse("fd00:ec2::254"),
        IPAddress.Parse("fd20:ce::254"),
    ];

    /// <summary>The address without an IPv4-mapped form and without a scope.</summary>
    public static IPAddress Normalize(IPAddress address) =>
        address.IsIPv4MappedToIPv6 ? address.MapToIPv4()
        : address.AddressFamily == AddressFamily.InterNetworkV6 && address.ScopeId != 0 ? new IPAddress(address.GetAddressBytes())
        : address;

    /// <summary>An address of the public internet.</summary>
    public static bool IsPublic(IPAddress address) =>
        !Metadata.Contains(address)
        && (address.AddressFamily == AddressFamily.InterNetwork
            ? !Array.Exists(NotPublicV4, network => network.Contains(address))
            : GlobalV6.Contains(address) && !Array.Exists(NotPublicV6, network => network.Contains(address)));

    /// <summary>An address an internal target given by its name may have.</summary>
    public static bool IsInternal(IPAddress address) =>
        !Metadata.Contains(address) && Array.Exists(Internal, network => network.Contains(address));

    /// <summary>Reads the host of a URL as a normalized address.</summary>
    public static bool TryParseLiteral(string host, out IPAddress address)
    {
        var found = IPAddress.TryParse(host.Trim('[', ']'), out var parsed);
        address = found ? Normalize(parsed!) : IPAddress.None;
        return found;
    }
}
