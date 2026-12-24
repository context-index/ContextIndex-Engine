// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Net;

namespace ContextIndex.Engine.WebSearch;

/// <summary>
/// One server inside the own network or on this computer that may be requested although its address is not public. The port must match too.
/// </summary>
/// <param name="Host">
/// A host name or an IP address, without wildcards. A name opens loopback, private and carrier-grade NAT addresses, but never link-local ones
/// and cloud metadata services. An IP address opens exactly itself.
/// </param>
/// <param name="Port">The port.</param>
public sealed record InternalWebTarget(string Host, int Port);

/// <summary>A connection that the built-in rules allow and that is about to be opened. The application may still refuse it.</summary>
/// <param name="Host">
/// The host of the URL: a name in lower case and ASCII (<c>xn--</c>) without a dot at the end, or an IP address without brackets.
/// </param>
/// <param name="Port">The port.</param>
/// <param name="Address">The address the connection goes to. An IPv4 address in IPv6 form is given as IPv4.</param>
public sealed record WebConnectionTarget(string Host, int Port, IPAddress Address);

/// <summary>The rule of this package for addresses, for the connections an application opens itself.</summary>
public static class WebAddresses
{
    /// <summary>
    /// Whether an address belongs to the public internet. False for loopback, private, link-local, carrier-grade NAT, multicast, reserved and
    /// transition ranges and for cloud metadata services, also when an IPv4 address is written in IPv6 form.
    /// </summary>
    /// <remarks>
    /// Check the address the connection goes to, for example in <see cref="System.Net.Http.SocketsHttpHandler.ConnectCallback"/>. A check of the
    /// name before the request protects nothing: the name can have another address a moment later.
    /// </remarks>
    public static bool IsPublic(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        return WebAddressRules.IsPublic(WebAddressRules.Normalize(address));
    }
}

/// <summary>
/// Finds the addresses of a host name. It is asked once per connection, and the connection goes to one of the checked answers, so a name that
/// changes its address between two questions gains nothing.
/// </summary>
public interface IWebHostResolver
{
    /// <summary>The addresses of a host name. Never called for an IP address.</summary>
    ValueTask<IReadOnlyList<IPAddress>> ResolveAsync(string host, CancellationToken cancellationToken = default);
}

internal sealed class SystemHostResolver : IWebHostResolver
{
    public static SystemHostResolver Instance { get; } = new();

    public async ValueTask<IReadOnlyList<IPAddress>> ResolveAsync(string host, CancellationToken cancellationToken = default) =>
        await Dns.GetHostAddressesAsync(host, cancellationToken);
}
