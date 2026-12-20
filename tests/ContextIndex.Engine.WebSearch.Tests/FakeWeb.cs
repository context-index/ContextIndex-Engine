// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using ContextIndex.Engine.Testing;

namespace ContextIndex.Engine.WebSearch.Tests;

/// <summary>A request the fake web got.</summary>
internal sealed record FakeRequest(string Host, string Target, IReadOnlyDictionary<string, string> Headers);

/// <summary>
/// A small web on one local port. Every checked address is connected to it, so tests see which addresses the package would have reached.
/// Every answer closes its connection.
/// </summary>
internal sealed class FakeWeb : IWebHostResolver, IAsyncDisposable
{
    public const string PublicAddress = "93.184.216.34";

    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();
    private readonly Dictionary<string, Func<FakeRequest, Stream, CancellationToken, Task>> _routes = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, ConcurrentQueue<IPAddress[]>> _names = new(StringComparer.OrdinalIgnoreCase);
    private readonly Task _accepting;

    public FakeWeb()
    {
        _listener.Start();
        _accepting = AcceptAsync();
    }

    public ConcurrentQueue<FakeRequest> Requests { get; } = [];

    /// <summary>The addresses the package connected to.</summary>
    public ConcurrentQueue<IPEndPoint> Connections { get; } = [];

    public ConcurrentQueue<string> Resolved { get; } = [];

    public RecordingEventSink Events { get; } = new();

    public WebPageFetcherOptions Options => new("EngineTests/1.0")
    {
        AllowHttp = true,
        MinHostInterval = TimeSpan.Zero,
        Resolver = this,
        Events = Events,
    };

    public WebPageFetcher Fetcher(Func<WebPageFetcherOptions, WebPageFetcherOptions>? change = null) =>
        new(change is null ? Options : change(Options), ConnectAsync);

    public SearxngSearchProvider Searxng(string baseUrl, Func<SearxngOptions, SearxngOptions>? change = null)
    {
        var options = new SearxngOptions(new Uri(baseUrl), "EngineTests/1.0") { MinInterval = TimeSpan.Zero, Resolver = this, Events = Events };
        return new SearxngSearchProvider(change is null ? options : change(options), ConnectAsync);
    }

    /// <summary>The answers of the resolver for a name, one after the other; the last one stays. Unknown names have a public address.</summary>
    public FakeWeb Name(string host, params string[] answers)
    {
        _names[host] = new ConcurrentQueue<IPAddress[]>(answers.Select(answer =>
            answer.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(IPAddress.Parse).ToArray()));
        return this;
    }

    /// <summary>Answers requests for <c>host/path</c> (without query) by writing to the connection.</summary>
    public FakeWeb Raw(string address, Func<FakeRequest, Stream, CancellationToken, Task> answer)
    {
        _routes[address] = answer;
        return this;
    }

    public FakeWeb Answer(string address, byte[] body, string? contentType, string status = "200 OK", string headers = "") =>
        Raw(address, async (_, stream, token) =>
        {
            var type = contentType is null ? "" : $"Content-Type: {contentType}\r\n";
            await stream.WriteAsync(
                Encoding.UTF8.GetBytes($"HTTP/1.1 {status}\r\n{type}Content-Length: {body.Length}\r\n{headers}Connection: close\r\n\r\n"), token);
            await stream.WriteAsync(body, token);
        });

    public FakeWeb Page(string address, string html, string contentType = "text/html; charset=utf-8") =>
        Answer(address, Encoding.UTF8.GetBytes(html), contentType);

    public FakeWeb Redirect(string address, string location, string status = "302 Found") =>
        Answer(address, [], null, status, $"Location: {location}\r\n");

    public async ValueTask<Stream> ConnectAsync(IPEndPoint endpoint, CancellationToken cancellationToken)
    {
        Connections.Enqueue(endpoint);
        var client = new TcpClient();
        await client.ConnectAsync((IPEndPoint)_listener.LocalEndpoint, cancellationToken);
        return client.GetStream();
    }

    public ValueTask<IReadOnlyList<IPAddress>> ResolveAsync(string host, CancellationToken cancellationToken = default)
    {
        Resolved.Enqueue(host);
        if (!_names.TryGetValue(host, out var answers))
        {
            return new([IPAddress.Parse(PublicAddress)]);
        }
        return answers.Count > 1 && answers.TryDequeue(out var next) ? new(next) : new(answers.TryPeek(out var last) ? last : []);
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        _listener.Stop();
        await _accepting;
        _stop.Dispose();
    }

    private async Task AcceptAsync()
    {
        var running = new List<Task>();
        try
        {
            while (true)
            {
                running.Add(AnswerAsync(await _listener.AcceptTcpClientAsync(_stop.Token)));
            }
        }
        catch (Exception exception) when (exception is OperationCanceledException or SocketException or ObjectDisposedException)
        {
        }
        catch (InvalidOperationException) when (_stop.IsCancellationRequested)
        {
            // The listener was stopped between two connections, before the next one was awaited.
        }
        await Task.WhenAll(running);
    }

    private async Task AnswerAsync(TcpClient client)
    {
        using (client)
        {
            try
            {
                var stream = client.GetStream();
                var lines = new List<string>();
                var line = new StringBuilder();
                var one = new byte[1];
                while (true)
                {
                    if (await stream.ReadAsync(one, _stop.Token) == 0)
                    {
                        return;
                    }
                    if (one[0] != '\n')
                    {
                        line.Append((char)one[0]);
                        continue;
                    }
                    var text = line.ToString().TrimEnd('\r');
                    line.Clear();
                    if (text.Length == 0)
                    {
                        break;
                    }
                    lines.Add(text);
                }
                if (Parse(lines) is not { } request)
                {
                    await stream.WriteAsync("HTTP/1.1 400 Bad Request\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray(), _stop.Token);
                    return;
                }
                Requests.Enqueue(request);
                if (_routes.TryGetValue(request.Host + request.Target.Split('?')[0], out var answer))
                {
                    await answer(request, stream, _stop.Token);
                }
                else
                {
                    await stream.WriteAsync("HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray(), _stop.Token);
                }
            }
            catch (Exception exception) when (exception is IOException or OperationCanceledException)
            {
                // The package closed the connection, or the test ended.
            }
        }
    }

    /// <summary>
    /// The request line and the headers, or null for bytes that are no HTTP request. The fake web speaks no TLS, so an https request sends
    /// it a TLS client hello, whose random bytes can hold an empty line; that must end as a bad request and not fail the test that uses this.
    /// </summary>
    private static FakeRequest? Parse(List<string> lines)
    {
        if (lines.Count == 0 || lines[0].Split(' ') is not [{ Length: > 0 }, { Length: > 0 } target, { Length: > 0 }])
        {
            return null;
        }
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in lines.Skip(1))
        {
            var colon = line.IndexOf(':', StringComparison.Ordinal);
            if (colon <= 0 || !headers.TryAdd(line[..colon], line[(colon + 1)..].Trim()))
            {
                return null;
            }
        }
        return headers.TryGetValue("Host", out var host) ? new FakeRequest(host, target, headers) : null;
    }
}
