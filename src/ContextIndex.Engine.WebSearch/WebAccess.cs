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
