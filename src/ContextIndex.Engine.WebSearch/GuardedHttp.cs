// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Net;
using System.Net.Sockets;
using ContextIndex.Engine.Events;

namespace ContextIndex.Engine.WebSearch;

/// <summary>Opens a connection to a checked address. Tests replace it to reach a local server under a public address.</summary>
internal delegate ValueTask<Stream> WebConnector(IPEndPoint endpoint, CancellationToken cancellationToken);

/// <summary>The settings the provider and the fetcher share.</summary>
internal sealed record GuardedHttpSettings(string UserAgent)
{
    public required TimeSpan Timeout { get; init; }

    public required TimeSpan MinHostInterval { get; init; }

    public required int MaxBytes { get; init; }

    public required bool AllowHttp { get; init; }

    public required IReadOnlyList<InternalWebTarget> InternalTargets { get; init; }

    public required IWebHostResolver? Resolver { get; init; }

    public required Func<WebConnectionTarget, bool>? ConnectionFilter { get; init; }

    public required IEngineEventSink? Events { get; init; }

    public required TimeProvider TimeProvider { get; init; }

    public WebConnector? Connector { get; init; }
}

/// <summary>What one operation used.</summary>
internal sealed class WebMeter
{
    public required long Started { get; init; }

    public TimeSpan Waiting { get; set; }

    public long Bytes { get; set; }

    public int Redirects { get; set; }
}

/// <summary>
/// Web requests that reach only allowed addresses. URLs are checked before a request; the addresses of a host name are checked when the
/// connection is opened, and the connection goes to a checked address. No redirect is followed here. No proxy is used, because it would
/// resolve the name itself. No cookies, sign-in data or trace headers are sent.
/// </summary>
internal sealed class GuardedHttp : IDisposable
{
    private const int MaxUrlLength = 2048;
    private const int MaxAddresses = 8;

    private readonly GuardedHttpSettings _settings;
    private readonly IWebHostResolver _resolver;
    private readonly WebConnector _connect;
    private readonly HostRateLimiter _limiter;
    private readonly HttpClient _client;

    public GuardedHttp(GuardedHttpSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings.TimeProvider);
        ArgumentNullException.ThrowIfNull(settings.InternalTargets);
        ArgumentException.ThrowIfNullOrWhiteSpace(settings.UserAgent);
        using (var probe = new HttpRequestMessage())
        {
            if (!probe.Headers.UserAgent.TryParseAdd(settings.UserAgent))
            {
                throw new ArgumentException("The user agent is not a valid header value.");
            }
        }
        InRange(settings.Timeout, TimeSpan.FromMilliseconds(1), TimeSpan.FromMinutes(10), "Timeout");
        InRange(settings.MinHostInterval, TimeSpan.Zero, TimeSpan.FromHours(1), "MinHostInterval");
        InRange(settings.MaxBytes, 1, 64 * 1024 * 1024, "MaxBytes");
        foreach (var target in settings.InternalTargets)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(target.Host);
            InRange(target.Port, 1, 65535, "Port");
            // A pattern or a URL would silently never match.
            if (Uri.CheckHostName(target.Host.Trim('[', ']')) == UriHostNameType.Unknown)
            {
                throw new ArgumentException("An internal target needs a host name or an IP address, without scheme, port or wildcard.");
            }
        }
        _settings = settings;
        _resolver = settings.Resolver ?? SystemHostResolver.Instance;
        _connect = settings.Connector ?? ConnectSocketAsync;
        _limiter = new HostRateLimiter(settings.MinHostInterval, settings.TimeProvider);
        _client = new HttpClient(new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseProxy = false,
            UseCookies = false,
            ActivityHeadersPropagator = null,
            AutomaticDecompression = DecompressionMethods.All,
            ConnectTimeout = settings.Timeout,
            MaxResponseHeadersLength = 32,
            MaxResponseDrainSize = 0,
            PooledConnectionIdleTimeout = TimeSpan.FromSeconds(30),
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            ConnectCallback = ConnectAsync,
        })
        {
            Timeout = Timeout.InfiniteTimeSpan,
        };
    }

    public void Dispose() => _client.Dispose();

    public static void InRange<T>(T value, T least, T most, string name)
        where T : IComparable<T>
    {
        if (value.CompareTo(least) < 0 || value.CompareTo(most) > 0)
        {
            throw new ArgumentOutOfRangeException(name, value, $"{name} must be between {least} and {most}.");
        }
    }

    /// <summary>Runs one operation with the time limit, turns its errors into coded ones and publishes its measurements.</summary>
    public async ValueTask<T> RunAsync<T>(WebOperation operation, Func<WebMeter, CancellationToken, Task<T>> work, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var time = _settings.TimeProvider;
        var meter = new WebMeter { Started = time.GetTimestamp() };
        using var deadline = new CancellationTokenSource(_settings.Timeout, time);
        using var both = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, deadline.Token);
        var outcome = WebOperationOutcome.Failed;
        string? error = null;
        try
        {
            var result = await work(meter, both.Token);
            outcome = WebOperationOutcome.Completed;
            return result;
        }
        catch (WebSearchException exception)
        {
            error = exception.ErrorCode;
            throw;
        }
        catch (Exception exception) when (exception is OperationCanceledException or HttpRequestException or IOException or InvalidDataException)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                outcome = WebOperationOutcome.Cancelled;
                cancellationToken.ThrowIfCancellationRequested();
            }
            var coded = Translate(exception, deadline.IsCancellationRequested);
            error = coded.ErrorCode;
            throw coded;
        }
        finally
        {
            _settings.Events?.Publish(new WebOperationMeasured(operation, outcome)
            {
                Duration = time.GetElapsedTime(meter.Started),
                Waiting = meter.Waiting,
                Bytes = meter.Bytes,
                Redirects = meter.Redirects,
                ErrorCode = error,
            });
        }
    }

    /// <summary>Checks a URL without connecting. Returns whether it is one of the internal targets.</summary>
    public bool Check(Uri url)
    {
        if (!url.IsAbsoluteUri || (url.Scheme != Uri.UriSchemeHttps && url.Scheme != Uri.UriSchemeHttp))
        {
            throw NotAllowed("only http and https are read");
        }
        if (url.UserInfo.Length > 0)
        {
            throw NotAllowed("it contains sign-in data");
        }
        if (url.AbsoluteUri.Length > MaxUrlLength)
        {
            throw NotAllowed("it is too long");
        }
        string host;
        try
        {
            host = url.IdnHost;
        }
        catch (UriFormatException)
        {
            // Uri accepts some names that cannot be written in ASCII and says so only here.
            throw NotAllowed("its host name is not valid");
        }
        var target = FindTarget(host, url.Port);
        if (WebAddressRules.TryParseLiteral(host, out var address) && !IsAllowed(address, target))
        {
            throw WebSearchException.Create(EngineMessageCodes.WebAddressBlocked);
        }
        if (target is null && url.Scheme == Uri.UriSchemeHttp && !_settings.AllowHttp)
        {
            throw NotAllowed("it is not encrypted (http)");
        }
        if (target is null && !url.IsDefaultPort)
        {
            throw NotAllowed("only the standard ports are used");
        }
        return target is not null;
    }

    /// <summary>Sends one GET request to a checked URL after waiting for the turn of its host. The body is not read yet.</summary>
    public async Task<HttpResponseMessage> GetAsync(Uri url, string accept, WebMeter meter, CancellationToken cancellationToken)
    {
        var remaining = _settings.Timeout - _settings.TimeProvider.GetElapsedTime(meter.Started);
        var wait = _limiter.Reserve(url.IdnHost.TrimEnd('.'), remaining) ?? throw WebSearchException.Create(EngineMessageCodes.WebHostBusy);
        if (wait > TimeSpan.Zero)
        {
            meter.Waiting += wait;
            await Task.Delay(wait, _settings.TimeProvider, cancellationToken);
        }
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        // Exactly 1.1: HTTP/3 would open its connection without the check in ConnectAsync.
        request.Version = HttpVersion.Version11;
        request.VersionPolicy = HttpVersionPolicy.RequestVersionExact;
        request.Headers.UserAgent.ParseAdd(_settings.UserAgent);
        request.Headers.Accept.ParseAdd(accept);
        var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            response.Dispose();
            throw WebSearchException.Create(EngineMessageCodes.WebRateLimited);
        }
        return response;
    }

    /// <summary>Reads at most <see cref="GuardedHttpSettings.MaxBytes"/> decompressed bytes, whatever the server announces.</summary>
    public async Task<(ReadOnlyMemory<byte> Bytes, bool IsComplete)> ReadAsync(HttpContent content, WebMeter meter, CancellationToken cancellationToken)
    {
        await using var stream = await content.ReadAsStreamAsync(cancellationToken);
        var bytes = new MemoryStream();
        var buffer = new byte[16 * 1024];
        while (true)
        {
            // One byte more than allowed tells a page of exactly the limit from a larger one.
            var room = _settings.MaxBytes - (int)bytes.Length;
            int read;
            try
            {
                read = await stream.ReadAsync(buffer.AsMemory(0, Math.Min(buffer.Length, room + 1)), cancellationToken);
            }
            catch (InvalidOperationException exception) when (exception is not ObjectDisposedException)
            {
                // What the Brotli reader says about damaged data.
                throw new WebSearchException(EngineMessage.Create(EngineMessageCodes.WebRequestFailed, ("Error", "damaged compression")), exception);
            }
            meter.Bytes += read;
            bytes.Write(buffer, 0, Math.Min(read, room));
            if (read == 0 || read > room)
            {
                return (bytes.GetBuffer().AsMemory(0, (int)bytes.Length), read == 0);
            }
        }
    }

    private static WebSearchException NotAllowed(string reason) => WebSearchException.Create(EngineMessageCodes.WebUrlNotAllowed, ("Reason", reason));

    private WebSearchException Translate(Exception exception, bool isLate)
    {
        for (var inner = exception; inner is not null; inner = inner.InnerException)
        {
            if (inner is WebSearchException coded)
            {
                return new WebSearchException(coded.EngineMessage, exception);
            }
        }
        if (isLate || exception is OperationCanceledException)
        {
            return new WebSearchException(
                EngineMessage.Create(EngineMessageCodes.WebTimeout, ("Seconds", _settings.Timeout.TotalSeconds)), exception);
        }
        var error = exception is HttpRequestException { HttpRequestError: not HttpRequestError.Unknown } request
            ? request.HttpRequestError.ToString()
            : exception.GetBaseException() is SocketException socket ? socket.SocketErrorCode.ToString() : exception.GetType().Name;
        return new WebSearchException(EngineMessage.Create(EngineMessageCodes.WebRequestFailed, ("Error", error)), exception);
    }

    private InternalWebTarget? FindTarget(string host, int port)
    {
        var isLiteral = WebAddressRules.TryParseLiteral(host, out var address);
        foreach (var target in _settings.InternalTargets)
        {
            if (target.Port == port
                && (WebAddressRules.TryParseLiteral(target.Host, out var allowed)
                    ? isLiteral && allowed.Equals(address)
                    : !isLiteral && string.Equals(AsciiName(target.Host), host.TrimEnd('.'), StringComparison.OrdinalIgnoreCase)))
            {
                return target;
            }
        }
        return null;
    }

    private static string AsciiName(string host) =>
        Uri.TryCreate("http://" + host.TrimEnd('.') + "/", UriKind.Absolute, out var url) ? url.IdnHost : host;

    private static bool IsAllowed(IPAddress address, InternalWebTarget? target) =>
        WebAddressRules.IsPublic(address)
        || (target is not null
            && (WebAddressRules.TryParseLiteral(target.Host, out var literal) ? literal.Equals(address) : WebAddressRules.IsInternal(address)));

    private async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken cancellationToken)
    {
        var (host, port) = (context.DnsEndPoint.Host, context.DnsEndPoint.Port);
        var target = FindTarget(host, port);
        var isLiteral = WebAddressRules.TryParseLiteral(host, out var literal);
        var addresses = isLiteral
            ? [literal]
            : await _resolver.ResolveAsync(host, cancellationToken);
        if (addresses.Count == 0)
        {
            throw WebSearchException.Create(EngineMessageCodes.WebRequestFailed, ("Error", nameof(HttpRequestError.NameResolutionError)));
        }
        // The filter is asked after the rules, so it can only refuse. When it throws, nothing is connected.
        var name = isLiteral ? literal.ToString() : host.TrimEnd('.').ToLowerInvariant();
        IPAddress[] allowed =
        [
            .. addresses.Select(WebAddressRules.Normalize).Where(address => IsAllowed(address, target)).Distinct()
                .Where(address => _settings.ConnectionFilter?.Invoke(new WebConnectionTarget(name, port, address)) ?? true).Take(MaxAddresses),
        ];
        if (allowed.Length == 0)
        {
            throw WebSearchException.Create(EngineMessageCodes.WebAddressBlocked);
        }
        if (!_settings.AllowHttp && context.InitialRequestMessage.RequestUri?.Scheme == Uri.UriSchemeHttp)
        {
            // An internal target may use http, but not when its name leads out of the own network.
            allowed = [.. allowed.Where(address => !WebAddressRules.IsPublic(address))];
            if (allowed.Length == 0)
            {
                throw NotAllowed("it is not encrypted (http)");
            }
        }
        SocketException? last = null;
        foreach (var address in allowed)
        {
            try
            {
                return await _connect(new IPEndPoint(address, port), cancellationToken);
            }
            catch (SocketException exception)
            {
                last = exception;
            }
        }
        throw new WebSearchException(EngineMessage.Create(EngineMessageCodes.WebRequestFailed, ("Error", last!.SocketErrorCode)), last);
    }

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
