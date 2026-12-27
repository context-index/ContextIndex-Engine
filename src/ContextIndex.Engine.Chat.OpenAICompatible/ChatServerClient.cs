// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Buffers;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;

namespace ContextIndex.Engine.Chat.OpenAICompatible;

/// <summary>
/// Sends requests to one server and reads the streamed answers: address check, time limits, repetitions and errors as engine messages. What
/// the server writes about an error is only looked at: it can repeat the prompt or parts of the key, so it reaches no message.
/// </summary>
internal sealed class ChatServerClient : IDisposable
{
    private const int MaxErrorBytes = 64 * 1024;
    private const int MaxKeyLength = 8192;
    private const int MaxJsonBytes = 16 * 1024 * 1024;

    private static readonly SearchValues<char> PathCharacters =
        SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-._~:/");

    private readonly ChatServerOptions _options;
    private readonly Call _generate;
    private readonly HttpClient _client;
    private readonly CancellationTokenSource _disposing = new();
    private int _disposed;

    public ChatServerClient(ChatServerOptions options, string path, string accept, ChatServerNetwork? network)
    {
        _options = options;
        _generate = new Call(Address(options.BaseUrl, path), accept);
        if (options.HttpHandler is { } handler)
        {
            _client = new HttpClient(handler, disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan };
            return;
        }
        var connector = new ChatServerConnector(network ?? ChatServerNetwork.System, options.AllowInternalAddress);
        _client = new HttpClient(new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseProxy = false, // it would resolve the name itself
            UseCookies = false,
            ActivityHeadersPropagator = null,
            ConnectTimeout = options.ConnectTimeout,
            MaxResponseHeadersLength = 32,
            MaxResponseDrainSize = 0, // an answer nobody reads any more ends at once
            PooledConnectionIdleTimeout = TimeSpan.FromSeconds(30),
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            ConnectCallback = connector.ConnectAsync,
        })
        {
            Timeout = Timeout.InfiniteTimeSpan,
        };
    }

    /// <summary>A request: where to, and what comes back.</summary>
    private sealed record Call(Uri Address, string Accept);

    public void ThrowIfDisposed(object model) => ObjectDisposedException.ThrowIf(_disposed != 0, model);

    /// <summary>Ends running answers and closes the connections.</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            // The source has no timer and stays undisposed: an answer that starts at this moment still links to it.
            _disposing.Cancel();
            _client.Dispose();
        }
    }

    /// <param name="body">The request.</param>
    /// <param name="hasImages">The request has images: an error about them is one of the image.</param>
    /// <param name="promptTokens">Estimates the tokens of the prompt, for the message that it is too long.</param>
    /// <param name="reader">Reads the lines of the answer.</param>
    /// <param name="cancellationToken">The caller's token.</param>
    public async IAsyncEnumerable<ChatModelUpdate> GenerateAsync(
        byte[] body, bool hasImages, Func<int> promptTokens, AnswerReader reader, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _disposing.Token);
        var failures = new FailureReader(_options.ContextTokens, hasImages, promptTokens);
        using var exchange = await OpenAsync(_generate, body, failures, stop.Token, cancellationToken);
        var updates = new List<ChatModelUpdate>();
        while (!reader.Ended)
        {
            updates.Clear();
            var isComplete = await ReadAsync(exchange, reader, failures, updates, cancellationToken);
            foreach (var update in updates)
            {
                yield return update;
            }
            if (isComplete)
            {
                break;
            }
        }
        if (reader.Filtered)
        {
            throw new ChatFailureException(EngineMessage.Create(EngineMessageCodes.ChatModelFailed, ("Error", "content filter")));
        }
    }

    /// <summary>Asks the server something else than an answer. The key and the time limits are those of an answer.</summary>
    /// <param name="baseUrl">The address in front of <paramref name="path"/>.</param>
    /// <param name="path">The path, with its query.</param>
    /// <param name="body">The body; null: GET.</param>
    /// <param name="cancellationToken">The caller's token.</param>
    /// <exception cref="ChatFailureException">As for an answer; what is no JSON has <see cref="EngineMessageCodes.ChatServerAnswerInvalid"/>.</exception>
    public async Task<JsonDocument> ReadJsonAsync(Uri baseUrl, string path, byte[]? body, CancellationToken cancellationToken)
    {
        var query = path.IndexOf('?', StringComparison.Ordinal);
        var address = new UriBuilder(Address(baseUrl, query < 0 ? path : path[..query])) { Query = query < 0 ? string.Empty : path[query..] }.Uri;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _disposing.Token);
        var failures = new FailureReader(_options.ContextTokens, false, () => 0);
        using var exchange = await OpenAsync(new Call(address, "application/json"), body, failures, stop.Token, cancellationToken);
        try
        {
            return JsonDocument.Parse(await exchange.ReadAllAsync(Math.Min(_options.MaxResponseBytes, MaxJsonBytes)));
        }
        catch (JsonException exception)
        {
            throw new ChatFailureException(new EngineMessage(EngineMessageCodes.ChatServerAnswerInvalid), exception);
        }
        catch (Exception exception) when (IsNetwork(exception))
        {
            throw Translate(exception, exchange, cancellationToken);
        }
    }

    private static Uri Address(Uri baseUrl, string path)
    {
        const string message =
            "The base URL must be an http or https address without sign-in data, query and fragment; its path has only ASCII letters, digits and - . _ ~ : /";
        if (!baseUrl.IsAbsoluteUri || (baseUrl.Scheme != Uri.UriSchemeHttps && baseUrl.Scheme != Uri.UriSchemeHttp)
            || baseUrl.UserInfo.Length > 0 || baseUrl.Query.Length > 0 || baseUrl.Fragment.Length > 0 || baseUrl.AbsoluteUri.Length > 2048
            || baseUrl.AbsolutePath.AsSpan().ContainsAnyExcept(PathCharacters))
        {
            throw new ArgumentException(message, nameof(baseUrl));
        }
        string host;
        try
        {
            host = baseUrl.IdnHost;
        }
        catch (UriFormatException exception)
        {
            // Uri accepts some names that cannot be written in ASCII and says so only here.
            throw new ArgumentException(message, nameof(baseUrl), exception);
        }
        var scheme = baseUrl.Scheme == Uri.UriSchemeHttps ? Uri.UriSchemeHttps : Uri.UriSchemeHttp;
        return new UriBuilder(scheme, host, baseUrl.Port, baseUrl.AbsolutePath.TrimEnd('/') + path).Uri;
    }

    /// <summary>Sends the request, again after a failure that may pass, until an answer begins.</summary>
    private async Task<Exchange> OpenAsync(Call call, byte[]? body, FailureReader failures, CancellationToken stop, CancellationToken caller)
    {
        string? key;
        try
        {
            key = _options.GetApiKeyAsync is { } getKey ? await getKey(stop) : null;
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            ThrowIfStopped(caller);
            throw;
        }
        // Checked here, because the error text of the header class would contain the key.
        if (!string.IsNullOrEmpty(key) && (key.Length > MaxKeyLength || !key.All(c => c is > ' ' and <= '~')))
        {
            throw new ChatFailureException(new EngineMessage(EngineMessageCodes.ChatServerKeyRefused));
        }
        for (var repetition = 0; ; repetition++)
        {
            var (exchange, failure, wait) = await TryOpenAsync(call, body, key, failures, stop, caller);
            if (exchange is not null)
            {
                return exchange;
            }
            var backoff = TimeSpan.FromTicks((long)Math.Min(_options.MaxRetryDelay.Ticks, _options.RetryDelay.Ticks * Math.Pow(2, repetition)));
            if (wait is null || wait > _options.MaxRetryDelay || repetition >= _options.MaxRetries)
            {
                throw failure!;
            }
            try
            {
                await Task.Delay(wait > backoff ? wait.Value : backoff, _options.TimeProvider, stop);
            }
            catch (OperationCanceledException)
            {
                ThrowIfStopped(caller);
                throw;
            }
        }
    }

    /// <summary>One attempt. A failure that may pass comes with the wait the server asks for, or zero; any other without one.</summary>
    private async Task<(Exchange? Exchange, ChatFailureException? Failure, TimeSpan? Wait)> TryOpenAsync(
        Call call, byte[]? body, string? key, FailureReader failures, CancellationToken stop, CancellationToken caller)
    {
        var exchange = new Exchange(_options, stop);
        try
        {
            using var request = new HttpRequestMessage(body is null ? HttpMethod.Get : HttpMethod.Post, call.Address);
            // Exactly 1.1: HTTP/3 would open its connection without the check of the connector.
            request.Version = HttpVersion.Version11;
            request.VersionPolicy = HttpVersionPolicy.RequestVersionExact;
            request.Headers.UserAgent.ParseAdd("ContextIndex.Engine");
            request.Headers.Accept.ParseAdd(call.Accept);
            if (!string.IsNullOrEmpty(key))
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            }
            if (body is not null)
            {
                request.Content = new ByteArrayContent(body);
                request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            }
            var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, exchange.Token);
            await exchange.StartAsync(response);
            if (response.IsSuccessStatusCode)
            {
                if (response.Content.Headers.ContentType?.MediaType is "text/html")
                {
                    throw new ChatFailureException(new EngineMessage(EngineMessageCodes.ChatServerAnswerInvalid));
                }
                return (exchange, null, null);
            }
            var failure = failures.FromStatus(response.StatusCode, await exchange.ReadTextAsync(MaxErrorBytes));
            var wait = IsPassing(response.StatusCode) && failure.ErrorCode is EngineMessageCodes.WebHttpError or EngineMessageCodes.WebRateLimited
                ? RetryAfter(response) : (TimeSpan?)null;
            exchange.Dispose();
            return (null, failure, wait);
        }
        catch (Exception exception) when (IsNetwork(exception))
        {
            var failure = Translate(exception, exchange, caller);
            var isLate = exchange.IsLate;
            exchange.Dispose();
            return (null, failure, !isLate && MayPass(exception, failure) ? TimeSpan.Zero : null);
        }
        catch
        {
            exchange.Dispose();
            throw;
        }
    }

    /// <summary>Reads the next line. Returns whether the answer is complete.</summary>
    private async Task<bool> ReadAsync(
        Exchange exchange, AnswerReader reader, FailureReader failures, List<ChatModelUpdate> updates, CancellationToken caller)
    {
        try
        {
            if (await exchange.NextLineAsync() is not { } line)
            {
                if (!exchange.HasBegun)
                {
                    throw new ChatFailureException(new EngineMessage(EngineMessageCodes.ChatServerAnswerInvalid));
                }
                if (!reader.Finished)
                {
                    throw new ChatFailureException(EngineMessage.Create(
                        EngineMessageCodes.WebRequestFailed, ("Error", nameof(HttpRequestError.ResponseEnded))));
                }
                reader.End(updates);
                return true;
            }
            if (reader.Read(line, updates))
            {
                exchange.Begin();
            }
            return reader.Error is null ? reader.Ended : throw failures.FromAnswer(reader.Error);
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException and not ObjectDisposedException)
        {
            throw new ChatFailureException(new EngineMessage(EngineMessageCodes.ChatServerAnswerInvalid), exception);
        }
        catch (Exception exception) when (IsNetwork(exception))
        {
            throw Translate(exception, exchange, caller);
        }
    }

    private static bool IsNetwork(Exception exception) =>
        exception is OperationCanceledException or HttpRequestException or IOException or ObjectDisposedException;

    private static bool IsPassing(HttpStatusCode status) => status is HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests
        or HttpStatusCode.InternalServerError or HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout;

    /// <summary>A wrong name, a refused address and a wrong certificate stay as they are.</summary>
    private static bool MayPass(Exception exception, ChatFailureException failure) =>
        failure.ErrorCode is EngineMessageCodes.WebTimeout or EngineMessageCodes.WebRequestFailed
        && exception is not HttpRequestException { HttpRequestError: HttpRequestError.NameResolutionError or HttpRequestError.SecureConnectionError };

    private TimeSpan RetryAfter(HttpResponseMessage response)
    {
        var after = response.Headers.RetryAfter;
        var wait = after?.Delta ?? (after?.Date is { } date ? date - _options.TimeProvider.GetUtcNow() : TimeSpan.Zero);
        return wait > TimeSpan.Zero ? wait : TimeSpan.Zero;
    }

    /// <summary>A cancellation has the caller's own token; one by <see cref="Dispose"/> is reported as such.</summary>
    private void ThrowIfStopped(CancellationToken caller)
    {
        caller.ThrowIfCancellationRequested();
        ObjectDisposedException.ThrowIf(_disposed != 0, this);
    }

    private ChatFailureException Translate(Exception exception, Exchange exchange, CancellationToken caller)
    {
        ThrowIfStopped(caller);
        for (var inner = exception.InnerException; inner is not null; inner = inner.InnerException)
        {
            if (inner is ChatFailureException coded)
            {
                return new ChatFailureException(coded.EngineMessage, exception);
            }
        }
        if (exchange.IsLate || exception is OperationCanceledException)
        {
            // What was cancelled without one of our tokens is the opening of the connection.
            var limit = exchange.IsLate ? exchange.Limit : _options.ConnectTimeout;
            return new ChatFailureException(EngineMessage.Create(EngineMessageCodes.WebTimeout, ("Seconds", limit.TotalSeconds)), exception);
        }
        var error = exception is HttpRequestException { HttpRequestError: not HttpRequestError.Unknown } request
            ? request.HttpRequestError.ToString()
            : exception.GetBaseException() is SocketException socket ? socket.SocketErrorCode.ToString() : exception.GetType().Name;
        return new ChatFailureException(EngineMessage.Create(EngineMessageCodes.WebRequestFailed, ("Error", error)), exception);
    }

    /// <summary>One request with its answer and its time limits.</summary>
    private sealed class Exchange : IDisposable
    {
        private readonly ChatServerOptions _options;
        private readonly CancellationTokenSource _deadline;
        private readonly CancellationTokenSource _linked;
        private readonly LineReader _lines;
        private HttpResponseMessage? _response;
        private Stream? _stream;

        public Exchange(ChatServerOptions options, CancellationToken stop)
        {
            _options = options;
            _deadline = new CancellationTokenSource(options.ResponseTimeout, options.TimeProvider);
            _linked = CancellationTokenSource.CreateLinkedTokenSource(stop, _deadline.Token);
            _lines = new LineReader(ReadAsync, options.MaxResponseBytes);
        }

        public CancellationToken Token => _linked.Token;

        /// <summary>The first data of the answer has arrived.</summary>
        public bool HasBegun { get; private set; }

        public bool IsLate => _deadline.IsCancellationRequested;

        /// <summary>The time limit that counts now.</summary>
        public TimeSpan Limit => HasBegun ? _options.StallTimeout : _options.ResponseTimeout;

        public async Task StartAsync(HttpResponseMessage response)
        {
            _response = response;
            _stream = await response.Content.ReadAsStreamAsync(Token);
        }

        public void Begin()
        {
            HasBegun = true;
            Pause();
        }

        public ValueTask<ReadOnlyMemory<byte>?> NextLineAsync() => _lines.NextAsync();

        /// <summary>The beginning of the body as text.</summary>
        public async Task<string> ReadTextAsync(int maxBytes)
        {
            var bytes = new byte[maxBytes];
            var length = await _stream!.ReadAtLeastAsync(bytes, maxBytes, throwOnEndOfStream: false, Token);
            return Encoding.UTF8.GetString(bytes, 0, length);
        }

        /// <summary>The whole body.</summary>
        public async Task<ReadOnlyMemory<byte>> ReadAllAsync(int maxBytes)
        {
            var body = new MemoryStream();
            var buffer = new byte[16 * 1024];
            for (int count; (count = await _stream!.ReadAsync(buffer, Token)) > 0;)
            {
                body.Write(buffer, 0, count);
                if (body.Length > maxBytes)
                {
                    throw new ChatFailureException(EngineMessage.Create(EngineMessageCodes.WebResponseTooLarge, ("MaxBytes", maxBytes)));
                }
            }
            return body.GetBuffer().AsMemory(0, (int)body.Length);
        }

        public void Dispose()
        {
            _response?.Dispose();
            _linked.Dispose();
            _deadline.Dispose();
        }

        private async ValueTask<int> ReadAsync(Memory<byte> buffer)
        {
            if (!HasBegun)
            {
                return await _stream!.ReadAsync(buffer, Token);
            }
            // Only the silence of the server counts, not the time the caller takes between two updates.
            _deadline.CancelAfter(_options.StallTimeout);
            var count = await _stream!.ReadAsync(buffer, Token);
            Pause();
            return count;
        }

        private void Pause() => _deadline.CancelAfter(Timeout.InfiniteTimeSpan);
    }
}
