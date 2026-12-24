// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Globalization;
using ContextIndex.Engine.Testing;
using static ContextIndex.Engine.Chat.OpenAICompatible.Tests.FakeChatServer;
using static ContextIndex.Engine.Chat.OpenAICompatible.Tests.ModelExtensions;

namespace ContextIndex.Engine.Chat.OpenAICompatible.Tests;

/// <summary>Errors, repetitions, time limits, cancellation, addresses and the key.</summary>
public sealed class ServerTests
{
    private const string Key = "sk-test-123";

    [Theory]
    [InlineData("401 Unauthorized", "", EngineMessageCodes.ChatServerKeyRefused)]
    [InlineData("403 Forbidden", "", EngineMessageCodes.ChatServerKeyRefused)]
    [InlineData("404 Not Found", "", EngineMessageCodes.ChatServerModelNotFound)]
    [InlineData("400 Bad Request", "Incorrect key sk-test-123", EngineMessageCodes.WebHttpError)]
    [InlineData("400 Bad Request", "This model's maximum context length is 4096 tokens", EngineMessageCodes.ChatPromptTooLong)]
    [InlineData("302 Found", "", EngineMessageCodes.WebHttpError)]
    public async Task Names_an_error_and_does_not_repeat_the_request(string status, string text, string code)
    {
        await using var server = new FakeChatServer().Error(status, text, "Location: http://other.test/\r\n");
        using var model = server.OpenAI(options => options with { GetApiKeyAsync = _ => new(Key) });
        var failure = await model.FailAsync();
        Assert.Equal(code, failure.ErrorCode);
        Assert.DoesNotContain(Key, failure.ToString(), StringComparison.Ordinal);
        Assert.Single(server.Requests);
    }

    [Theory]
    [InlineData("429 Too Many Requests", EngineMessageCodes.WebRateLimited)]
    [InlineData("500 Internal Server Error", EngineMessageCodes.WebHttpError)]
    [InlineData("503 Service Unavailable", EngineMessageCodes.WebHttpError)]
    public async Task Repeats_a_request_that_may_succeed_later(string status, string code)
    {
        await using var server = new FakeChatServer().Error(status).Error(status).Events(Delta("ok"), Stop, Done).Error(status);
        using var model = server.OpenAI();
        Assert.Equal("ok", (await model.RunAsync()).Text());
        Assert.Equal(3, server.Requests.Count);
        Assert.Equal(code, (await model.FailAsync()).ErrorCode);
        Assert.Equal(6, server.Requests.Count);
        using var once = server.OpenAI(options => options with { MaxRetries = 0 });
        await once.FailAsync();
        Assert.Equal(7, server.Requests.Count);
    }

    [Fact]
    public async Task Repeats_after_a_refused_connection_but_not_an_answer_that_has_begun()
    {
        await using var server = new FakeChatServer { RefusedConnections = 2 }.Events(Delta("ok"), Stop, Done).Events(Delta("o"));
        using var model = server.OpenAI();
        Assert.Equal("ok", (await model.RunAsync()).Text());
        Assert.Equal(3, server.Connections.Count);
        await model.FailAsync();
        Assert.Equal(2, server.Requests.Count);
        server.RefusedConnections = 3;
        Assert.Contains("ConnectionError", (await model.FailAsync()).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Waits_as_long_as_the_server_asks_and_gives_up_when_that_is_too_long()
    {
        var clock = new VirtualTimeProvider();
        await using var server = new FakeChatServer().Error("429 Too Many Requests", headers: "Retry-After: 20\r\n").Events(Delta("ok"), Stop, Done)
            .Error("429 Too Many Requests", headers: "Retry-After: 31\r\n");
        using var model = server.OpenAI(options => options with { TimeProvider = clock, RetryDelay = TimeSpan.FromSeconds(1) });
        var answer = model.RunAsync();
        await UntilAsync(() => server.Requests.Count == 1 && clock.ActiveTimers == 1);
        clock.Advance(TimeSpan.FromSeconds(19));
        Assert.False(answer.IsCompleted);
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal("ok", (await answer).Text());
        Assert.Equal(EngineMessageCodes.WebRateLimited, (await model.FailAsync()).ErrorCode);
        Assert.Equal(3, server.Requests.Count);
    }

    [Fact]
    public async Task Ends_an_answer_that_does_not_begin_in_time()
    {
        var clock = new VirtualTimeProvider();
        // Comments keep a connection open; they are not the beginning of an answer.
        await using var server = new FakeChatServer().Silent($"{Head()}\r\n: waiting\n\n");
        using var model = server.OpenAI(options => options with { TimeProvider = clock, ResponseTimeout = TimeSpan.FromSeconds(90) });
        var answer = model.FailAsync();
        await UntilAsync(() => server.Requests.Count == 1);
        clock.Advance(TimeSpan.FromSeconds(90));
        var failure = await answer;
        Assert.Equal(EngineMessageCodes.WebTimeout, failure.ErrorCode);
        Assert.Contains("90", failure.Message, StringComparison.Ordinal);
        Assert.Single(server.Requests);
    }

    [Fact]
    public async Task Ends_an_answer_that_stops_but_gives_the_caller_all_the_time()
    {
        var clock = new VirtualTimeProvider();
        await using var server = new FakeChatServer().Silent($"{Head()}\r\ndata: {Delta("a")}\n\ndata: {Delta("b")}\n\n");
        using var model = server.OpenAI(options => options with { TimeProvider = clock, StallTimeout = TimeSpan.FromSeconds(7) });
        await using var updates = model.GenerateAsync(Ask(), Cancellation).GetAsyncEnumerator(Cancellation);
        Assert.True(await updates.MoveNextAsync());
        clock.Advance(TimeSpan.FromHours(1));
        Assert.True(await updates.MoveNextAsync());
        clock.Advance(TimeSpan.FromHours(1));
        var next = updates.MoveNextAsync().AsTask();
        await UntilAsync(() => clock.ActiveTimers == 1);
        clock.Advance(TimeSpan.FromSeconds(7));
        var failure = await Assert.ThrowsAsync<ChatFailureException>(() => next);
        Assert.Equal(EngineMessageCodes.WebTimeout, failure.ErrorCode);
        Assert.Contains("7", failure.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Cancelling_ends_the_answer_with_the_token_of_the_caller(bool hasBegun)
    {
        await using var server = new FakeChatServer().Silent(hasBegun ? $"{Head()}\r\ndata: {Delta("a")}\n\n" : string.Empty);
        using var model = server.OpenAI();
        using var source = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        await using var updates = model.GenerateAsync(Ask(), source.Token).GetAsyncEnumerator(source.Token);
        if (hasBegun)
        {
            Assert.True(await updates.MoveNextAsync());
        }
        var next = updates.MoveNextAsync().AsTask();
        await UntilAsync(() => server.Requests.Count == 1);
        await source.CancelAsync();
        var exception = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => next);
        Assert.Equal(source.Token, exception.CancellationToken);
        await server.Closed.Task.WaitAsync(TimeSpan.FromSeconds(30), Cancellation);
        Assert.Single(server.Requests);
    }

    [Fact]
    public async Task Cancelling_ends_the_wait_before_a_repetition()
    {
        var clock = new VirtualTimeProvider();
        await using var server = new FakeChatServer().Error("503 Service Unavailable");
        using var model = server.OpenAI(options => options with { TimeProvider = clock, RetryDelay = TimeSpan.FromSeconds(9) });
        using var source = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        await using var updates = model.GenerateAsync(Ask(), source.Token).GetAsyncEnumerator(source.Token);
        var next = updates.MoveNextAsync().AsTask();
        await UntilAsync(() => server.Requests.Count == 1 && clock.ActiveTimers == 1);
        await source.CancelAsync();
        Assert.Equal(source.Token, (await Assert.ThrowsAnyAsync<OperationCanceledException>(() => next)).CancellationToken);
    }

    [Fact]
    public async Task Disposing_ends_running_answers()
    {
        await using var server = new FakeChatServer().Silent($"{Head()}\r\n");
        var model = server.OpenAI();
        var answer = model.RunAsync();
        await UntilAsync(() => server.Requests.Count == 1);
        model.Dispose();
        model.Dispose();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => answer);
        Assert.Throws<ObjectDisposedException>(() => model.GenerateAsync(Ask()));
    }

    [Theory]
    [InlineData("data: {\"choices\":[{\"delta\":{\"content\":\"a\"},\"finish_reason\":\"content_filter\"}]}\n\ndata: [DONE]\n\n", EngineMessageCodes.ChatModelFailed)]
    [InlineData("data: {\"error\":{\"message\":\"sk-test-123\"}}\n\n", EngineMessageCodes.ChatModelFailed)]
    [InlineData("data: {\"choices\":\n\n", EngineMessageCodes.ChatServerAnswerInvalid)]
    [InlineData("data: 5\n\n", EngineMessageCodes.ChatServerAnswerInvalid)]
    [InlineData("{\"choices\":[]}", EngineMessageCodes.ChatServerAnswerInvalid)]
    [InlineData("", EngineMessageCodes.ChatServerAnswerInvalid)]
    public async Task Reports_an_answer_that_is_none(string body, string code)
    {
        await using var server = new FakeChatServer().Answer(body);
        using var model = server.OpenAI();
        var failure = await model.FailAsync();
        Assert.Equal(code, failure.ErrorCode);
        Assert.DoesNotContain(Key, failure.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_page_instead_of_an_answer_means_a_wrong_address()
    {
        await using var server = new FakeChatServer().Answer("<html></html>", contentType: "text/html; charset=utf-8");
        using var model = server.OpenAI();
        Assert.Equal(EngineMessageCodes.ChatServerAnswerInvalid, (await model.FailAsync()).ErrorCode);
    }

    [Fact]
    public async Task Reads_long_lines_up_to_the_limit()
    {
        var text = new string('x', 100_000);
        await using var server = new FakeChatServer().Events(Delta("a"), Delta(text), Stop, Done);
        using var model = server.OpenAI();
        Assert.Equal("a" + text, (await model.RunAsync()).Text());
        using var small = server.OpenAI(options => options with { MaxResponseBytes = 50_000 });
        Assert.Equal(EngineMessageCodes.WebResponseTooLarge, (await small.FailAsync()).ErrorCode);
    }

    [Theory]
    [InlineData("http://llm.test/v1", "127.0.0.1", false, EngineMessageCodes.WebAddressBlocked)]
    [InlineData("https://llm.test/v1", "10.0.0.5", false, EngineMessageCodes.WebAddressBlocked)]
    [InlineData("http://192.168.1.5:8000/v1", "", false, EngineMessageCodes.WebAddressBlocked)]
    [InlineData("http://[::1]:8000/v1", "", false, EngineMessageCodes.WebAddressBlocked)]
    [InlineData("http://169.254.169.254/v1", "", true, EngineMessageCodes.WebAddressBlocked)]
    [InlineData("http://llm.test/v1", "169.254.169.254", true, EngineMessageCodes.WebAddressBlocked)]
    [InlineData("http://llm.test/v1", PublicAddress, false, EngineMessageCodes.WebUrlNotAllowed)]
    [InlineData("http://llm.test/v1", PublicAddress, true, EngineMessageCodes.WebUrlNotAllowed)]
    public async Task Refuses_addresses_nobody_allowed(string url, string addresses, bool allowInternal, string code)
    {
        await using var server = new FakeChatServer { Addresses = addresses.Split(',', StringSplitOptions.RemoveEmptyEntries) };
        using var model = server.OpenAI(options => options with { AllowInternalAddress = allowInternal, GetApiKeyAsync = _ => new(Key) }, url);
        Assert.Equal(code, (await model.FailAsync()).ErrorCode);
        Assert.Empty(server.Connections);
    }

    [Theory]
    [InlineData("http://llm.test:8000/v1", "10.0.0.5", "10.0.0.5:8000")]
    [InlineData("http://127.0.0.1:8000/v1", "", "127.0.0.1:8000")]
    [InlineData("http://[::1]:8000/v1", "", "[::1]:8000")]
    [InlineData("http://llm.test/v1", "93.184.216.34,192.168.1.5", "192.168.1.5:80")]
    public async Task Reaches_an_internal_server_that_is_allowed(string url, string addresses, string connected)
    {
        await using var server = new FakeChatServer { Addresses = addresses.Split(',', StringSplitOptions.RemoveEmptyEntries) }
            .Events(Delta("ok"), Stop, Done);
        using var model = server.OpenAI(baseUrl: url);
        Assert.Equal("ok", (await model.RunAsync()).Text());
        Assert.Equal(connected, Assert.Single(server.Connections).ToString());
    }

    [Fact]
    public async Task Reaches_a_public_server_only_encrypted()
    {
        await using var server = new FakeChatServer { Addresses = [PublicAddress] };
        using var model = server.OpenAI(
            options => options with { AllowInternalAddress = false, MaxRetries = 0, ConnectTimeout = TimeSpan.FromMilliseconds(300) }, "https://llm.test/v1");
        // The fake server speaks no TLS and stays silent: the time to open the connection ends, and no request was sent.
        var failure = await model.FailAsync();
        Assert.Equal(EngineMessageCodes.WebTimeout, failure.ErrorCode);
        Assert.Contains("0.3", failure.Message, StringComparison.Ordinal);
        Assert.Equal($"{PublicAddress}:443", Assert.Single(server.Connections).ToString());
        Assert.Empty(server.Requests);
    }

    [Theory]
    [InlineData("sk-test-123\r\nX-Other: 1")]
    [InlineData("sk-test-123 ")]
    [InlineData("sk-test-123é")]
    public async Task A_key_that_cannot_be_a_header_is_refused_without_naming_it(string key)
    {
        await using var server = new FakeChatServer();
        using var model = server.OpenAI(options => options with { GetApiKeyAsync = _ => new(key) });
        var failure = await model.FailAsync();
        Assert.Equal(EngineMessageCodes.ChatServerKeyRefused, failure.ErrorCode);
        Assert.DoesNotContain(Key, failure.ToString(), StringComparison.Ordinal);
        Assert.Empty(server.Requests);
    }

    [Fact]
    public async Task The_key_is_asked_for_every_answer_and_is_in_no_text_of_the_options()
    {
        await using var server = new FakeChatServer().Events(Delta("ok"), Stop, Done);
        var asked = 0;
        var options = new OpenAICompatibleChatOptions(new Uri("http://llm.test/v1"), "m", 8000)
        {
            AllowInternalAddress = true, GetApiKeyAsync = _ => new($"{Key}-{++asked}"),
        };
        using var model = new OpenAICompatibleChatModel(options, server.Network);
        await model.RunAsync();
        await model.RunAsync();
        Assert.Equal([$"Bearer {Key}-1", $"Bearer {Key}-2"], server.Requests.Select(request => request.Headers["Authorization"]));
        Assert.DoesNotContain(Key, options.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("ftp://llm.test/v1")]
    [InlineData("https://user:secret@llm.test/v1")]
    [InlineData("https://llm.test/v1?a=b")]
    [InlineData("https://llm.test/v1#a")]
    [InlineData("https://llm.test/v%31/%0d")]
    [InlineData("/v1")]
    public void Refuses_a_base_address_that_is_none(string url)
    {
        var exception = Assert.Throws<ArgumentException>(
            () => new OpenAICompatibleChatModel(new OpenAICompatibleChatOptions(new Uri(url, UriKind.RelativeOrAbsolute), "m", 8000)));
        Assert.DoesNotContain("secret", exception.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Refuses_options_out_of_range()
    {
        var good = new OllamaChatOptions(new Uri("http://localhost:11434"), "m", 8000);
        new OllamaChatModel(good).Dispose();
        OllamaChatOptions[] bad =
        [
            good with { Model = " " }, good with { Model = "a\nb" }, good with { Model = new string('m', 257) }, good with { ContextTokens = 63 },
            good with { ImageTokens = -1 }, good with { MaxRetries = 11 }, good with { MaxRetries = -1 }, good with { MaxResponseBytes = 0 },
            good with { ConnectTimeout = TimeSpan.Zero }, good with { ResponseTimeout = TimeSpan.FromDays(2) }, good with { StallTimeout = TimeSpan.Zero },
            good with { RetryDelay = TimeSpan.FromSeconds(-1) }, good with { MaxRetryDelay = TimeSpan.FromSeconds(-1) },
            good with { KeepAlive = TimeSpan.FromSeconds(-5) }, good with { BaseUrl = null! }, good with { TimeProvider = null! },
        ];
        Assert.All(bad, options => Assert.ThrowsAny<ArgumentException>(() => new OllamaChatModel(options)));
    }

    [Theory]
    [InlineData("", 0)]
    [InlineData("The quick brown fox jumps over the lazy dog.", 15)]
    [InlineData("  if (a)", 5)]
    [InlineData("12345", 5)]
    [InlineData("مرحبا", 5)]
    [InlineData("你好", 4)]
    [InlineData("👋", 4)]
    [InlineData("camelCaseName", 6)]
    public async Task Estimates_the_tokens_of_a_text(string text, int tokens)
    {
        await using var server = new FakeChatServer();
        using var model = server.OpenAI();
        Assert.Equal(tokens, model.CountTokens(text));
        using var exact = server.Ollama(options => options with { TokenCounter = value => value.Length });
        Assert.Equal(text.Length, exact.CountTokens(text));
    }

    [Fact]
    public async Task A_prompt_that_is_too_long_is_reported_with_its_estimate()
    {
        await using var server = new FakeChatServer().Error("400 Bad Request", "context_length_exceeded");
        using var model = server.OpenAI();
        var message = (await model.FailAsync()).EngineMessage.EnglishText;
        Assert.Contains((8000 - 1).ToString(CultureInfo.InvariantCulture), message, StringComparison.Ordinal);
    }

    private static async Task UntilAsync(Func<bool> condition)
    {
        while (!condition())
        {
            await Task.Delay(5, Cancellation);
        }
    }
}
