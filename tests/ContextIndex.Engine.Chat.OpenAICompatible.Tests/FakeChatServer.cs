// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace ContextIndex.Engine.Chat.OpenAICompatible.Tests;

/// <summary>A request the fake server got.</summary>
internal sealed record ServerRequest(string Target, IReadOnlyDictionary<string, string> Headers, string Body)
{
    public JsonElement Json => JsonDocument.Parse(Body).RootElement;
}

/// <summary>
/// An HTTP server in the test process. The answers are given in the order of the requests, the last one stays. Every address the package has
/// checked is connected to it, so a test sees which addresses would have been reached. Every answer closes its connection.
/// </summary>
internal sealed class FakeChatServer : IAsyncDisposable
{
    public const string PublicAddress = "93.184.216.34";

    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();
    private readonly ConcurrentQueue<Func<Stream, CancellationToken, Task>> _answers = [];
    private readonly Task _accepting;

    public FakeChatServer()
    {
        _listener.Start();
        _accepting = AcceptAsync();
    }

    public ConcurrentQueue<ServerRequest> Requests { get; } = [];

    /// <summary>The addresses the package connected to.</summary>
    public ConcurrentQueue<IPEndPoint> Connections { get; } = [];

    /// <summary>The addresses of every host name.</summary>
    public string[] Addresses { get; set; } = ["127.0.0.1"];

    /// <summary>Connections that are refused before one succeeds.</summary>
    public int RefusedConnections { get; set; }

    /// <summary>Completed when the package closed the connection of an endless answer.</summary>
    public TaskCompletionSource Closed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public ServerRequest Request => Assert.Single(Requests);

    public ChatServerNetwork Network => new(
        (_, _) => Task.FromResult(Addresses.Select(IPAddress.Parse).ToArray()),
        async (endpoint, cancellationToken) =>
        {
            Connections.Enqueue(endpoint);
            if (RefusedConnections-- > 0)
            {
                throw new SocketException((int)SocketError.ConnectionRefused);
            }
            var client = new TcpClient();
            await client.ConnectAsync((IPEndPoint)_listener.LocalEndpoint, cancellationToken);
            return client.GetStream();
        });

    public OpenAICompatibleChatModel OpenAI(
        Func<OpenAICompatibleChatOptions, OpenAICompatibleChatOptions>? change = null, string baseUrl = "http://llm.test:8000/v1/")
    {
        var options = new OpenAICompatibleChatOptions(new Uri(baseUrl), "test-model", 8000) { AllowInternalAddress = true, RetryDelay = TimeSpan.Zero };
        return new OpenAICompatibleChatModel(change?.Invoke(options) ?? options, Network);
    }

    public OllamaChatModel Ollama(Func<OllamaChatOptions, OllamaChatOptions>? change = null)
    {
        var options = new OllamaChatOptions(new Uri("http://localhost:11434"), "qwen3:8b", 8000) { AllowInternalAddress = true, RetryDelay = TimeSpan.Zero };
        return new OllamaChatModel(change?.Invoke(options) ?? options, Network);
    }

    /// <summary>The next answer, written to the connection as it is.</summary>
    public FakeChatServer Raw(Func<Stream, CancellationToken, Task> answer)
    {
        _answers.Enqueue(answer);
        return this;
    }

    /// <summary>The answers of paths that give the same one every time; any other path has the next one of the queue.</summary>
    public ConcurrentDictionary<string, Func<Stream, CancellationToken, Task>> Routes { get; } = [];

    public FakeChatServer Route(string target, string json, string status = "200 OK")
    {
        Routes[target] = (stream, token) => stream.WriteAsync(
            Encoding.UTF8.GetBytes($"{Head(status, "application/json")}Content-Length: {Encoding.UTF8.GetByteCount(json)}\r\n\r\n{json}"), token).AsTask();
        return this;
    }

    public FakeChatServer Answer(string body, string status = "200 OK", string contentType = "text/event-stream", string headers = "") =>
        Raw((stream, token) => stream.WriteAsync(
            Encoding.UTF8.GetBytes($"{Head(status, contentType)}{headers}Content-Length: {Encoding.UTF8.GetByteCount(body)}\r\n\r\n{body}"), token).AsTask());

    /// <summary>An error with a text that repeats a key, as some servers do.</summary>
    public FakeChatServer Error(string status, string text = "Incorrect key sk-test-123", string headers = "") =>
        Answer(JsonSerializer.Serialize(new { error = new { message = text } }), status, "application/json", headers);

    /// <summary>A streamed answer with one event per text.</summary>
    public FakeChatServer Events(params string[] events) => Answer(string.Concat(events.Select(data => $"data: {data}\n\n")));

    /// <summary>A streamed answer with one line per text.</summary>
    public FakeChatServer Lines(params string[] lines) => Answer(string.Join('\n', lines) + "\n", contentType: "application/x-ndjson");

    /// <summary>Begins an answer and then sends nothing more until the package closes the connection.</summary>
    public FakeChatServer Silent(string beginning) => Raw(async (stream, token) =>
    {
        await stream.WriteAsync(Encoding.UTF8.GetBytes(beginning), token);
        try
        {
            while (await stream.ReadAsync(new byte[16], token) > 0)
            {
            }
        }
        catch (IOException)
        {
            // Closed hard.
        }
        Closed.TrySetResult();
    });

    public static string Head(string status = "200 OK", string contentType = "text/event-stream") =>
        $"HTTP/1.1 {status}\r\nContent-Type: {contentType}\r\nConnection: close\r\n";

    public static string Delta(string text) => $$$"""{"choices":[{"index":0,"delta":{"content":{{{JsonSerializer.Serialize(text)}}}},"finish_reason":null}]}""";

    public const string Stop = """{"choices":[{"index":0,"delta":{},"finish_reason":"stop"}]}""";

    public const string Done = "[DONE]";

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
        catch (Exception exception) when (exception is OperationCanceledException or SocketException or ObjectDisposedException or InvalidOperationException)
        {
            // The test ended.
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
                var head = new StringBuilder();
                var one = new byte[1];
                while (!head.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal))
                {
                    if (await stream.ReadAsync(one, _stop.Token) == 0)
                    {
                        return;
                    }
                    head.Append((char)one[0]);
                }
                var lines = head.ToString().Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
                var headers = lines.Skip(1).Select(line => line.Split(':', 2))
                    .ToDictionary(pair => pair[0], pair => pair[1].Trim(), StringComparer.OrdinalIgnoreCase);
                var body = new byte[int.Parse(headers.GetValueOrDefault("Content-Length", "0"), System.Globalization.CultureInfo.InvariantCulture)];
                await stream.ReadExactlyAsync(body, _stop.Token);
                Requests.Enqueue(new ServerRequest(lines[0].Split(' ')[1], headers, Encoding.UTF8.GetString(body)));
                var answer = Routes.TryGetValue(lines[0].Split(' ')[1], out var route) ? route : _answers.Count > 1 && _answers.TryDequeue(out var next) ? next : _answers.TryPeek(out var last) ? last : null;
                await (answer ?? throw new InvalidOperationException("The test gave no answer."))(stream, _stop.Token);
            }
            catch (Exception exception) when (exception is IOException or OperationCanceledException)
            {
                // The package closed the connection, or the test ended.
            }
        }
    }
}

internal static class ModelExtensions
{
    public static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public static ChatModelRequest Ask(string question = "Hello?") =>
        new([new ChatMessage(ChatRole.System, "Answer briefly."), new ChatMessage(ChatRole.User, question)]);

    public static async Task<List<ChatModelUpdate>> RunAsync(this IChatModel model, ChatModelRequest? request = null)
    {
        var updates = new List<ChatModelUpdate>();
        await foreach (var update in model.GenerateAsync(request ?? Ask(), Cancellation))
        {
            updates.Add(update);
        }
        return updates;
    }

    public static string Text(this IEnumerable<ChatModelUpdate> updates) => string.Concat(updates.OfType<ChatModelText>().Select(update => update.Text));

    public static async Task<ChatFailureException> FailAsync(this IChatModel model, ChatModelRequest? request = null) =>
        await Assert.ThrowsAsync<ChatFailureException>(() => model.RunAsync(request));
}
