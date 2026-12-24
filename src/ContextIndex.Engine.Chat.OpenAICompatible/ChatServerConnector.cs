// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Net;
using System.Net.Sockets;

namespace ContextIndex.Engine.Chat.OpenAICompatible;

/// <summary>How names are resolved and connections opened. Tests replace it to reach a local server under any address.</summary>
internal sealed record ChatServerNetwork(
    Func<string, CancellationToken, Task<IPAddress[]>> ResolveAsync, Func<IPEndPoint, CancellationToken, ValueTask<Stream>> ConnectAsync)
{
    public static ChatServerNetwork System { get; } = new(Dns.GetHostAddressesAsync, ConnectSocketAsync);

    private static async ValueTask<Stream> ConnectSocketAsync(IPEndPoint endpoint, CancellationToken cancellationToken)
    {
        var socket = new Socket(endpoint.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(endpoint, cancellationToken);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }
}

/// <summary>
/// Opens the connections of a chat model. The addresses of a name are checked here, and the connection goes to a checked address, so a name
/// that changes its address between a check and the connection gains nothing.
/// </summary>
internal sealed class ChatServerConnector(ChatServerNetwork network, bool allowInternal)
{
    private const int MaxAddresses = 8;

    public async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken cancellationToken)
    {
        var (host, port) = (context.DnsEndPoint.Host, context.DnsEndPoint.Port);
        var addresses = WebAddressRules.TryParseLiteral(host, out var literal) ? [literal] : await network.ResolveAsync(host, cancellationToken);
        if (addresses.Length == 0)
        {
            throw new ChatFailureException(EngineMessage.Create(
                EngineMessageCodes.WebRequestFailed, ("Error", nameof(HttpRequestError.NameResolutionError))));
        }
        IPAddress[] allowed =
        [
            .. addresses.Select(WebAddressRules.Normalize)
                .Where(address => WebAddressRules.IsPublic(address) || (allowInternal && WebAddressRules.IsInternal(address)))
                .Distinct().Take(MaxAddresses),
        ];
        if (allowed.Length == 0)
        {
            throw new ChatFailureException(new EngineMessage(EngineMessageCodes.WebAddressBlocked));
        }
        if (context.InitialRequestMessage.RequestUri?.Scheme != Uri.UriSchemeHttps)
        {
            // The prompt and the key leave the own network only encrypted.
            allowed = [.. allowed.Where(address => !WebAddressRules.IsPublic(address))];
            if (allowed.Length == 0)
            {
                throw new ChatFailureException(EngineMessage.Create(
                    EngineMessageCodes.WebUrlNotAllowed, ("Reason", "it is not encrypted (http)")));
            }
        }
        for (var next = 0; ; next++)
        {
            try
            {
                return await network.ConnectAsync(new IPEndPoint(allowed[next], port), cancellationToken);
            }
            catch (SocketException) when (next < allowed.Length - 1)
            {
                // The next address of the name may answer.
            }
        }
    }
}
