// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Text;
using System.Text.Json;
using static ContextIndex.Engine.Chat.OpenAICompatible.Tests.FakeChatServer;
using static ContextIndex.Engine.Chat.OpenAICompatible.Tests.ModelExtensions;

namespace ContextIndex.Engine.Chat.OpenAICompatible.Tests;

/// <summary>The requests and answers of the OpenAI-compatible interface.</summary>
public sealed class OpenAITests
{
    /// <summary>A PNG header; the package looks at no more.</summary>
    internal static readonly byte[] Png =
        [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, 0x49, 0x48, 0x44, 0x52, 0, 0, 0, 1, 0, 0, 0, 1, 8, 0, 0, 0, 0];

    [Fact]
    public async Task Streams_the_text_and_the_token_counts_and_sends_the_system_prompt()
    {
        await using var server = new FakeChatServer().Events(
            """{"choices":[{"index":0,"delta":{"role":"assistant","content":""},"finish_reason":null}]}""",
            Delta("Hel"), Delta("lo, "), Delta("مرحبا 👋"), Stop,
            """{"choices":[],"usage":{"prompt_tokens":12,"completion_tokens":5}}""", Done);
        using var model = server.OpenAI(options => options with { GetApiKeyAsync = _ => new("sk-test-123") });

        var updates = await model.RunAsync(Ask("ما هذا؟") with { MaxOutputTokens = 77, Temperature = 0.5, TopP = 0.9, Seed = 42 });

        Assert.Equal(["Hel", "lo, ", "مرحبا 👋"], updates.OfType<ChatModelText>().Select(update => update.Text));
        Assert.Equal(new ChatModelUsage(12, 5), updates[^1]);
        Assert.Equal("/v1/chat/completions", server.Request.Target);
        Assert.Equal("Bearer sk-test-123", server.Request.Headers["Authorization"]);
        Assert.Equal("application/json", server.Request.Headers["Content-Type"]);
        Assert.Equal(
            """{"model":"test-model","stream":true,"stream_options":{"include_usage":true},"max_tokens":77,"temperature":0.5,"top_p":0.9,"seed":42,"messages":[{"role":"system","content":"Answer briefly."},{"role":"user","content":"ما هذا؟"}]}""",
            server.Request.Body);
    }

    [Fact]
    public async Task Reads_an_answer_in_pieces_of_any_size()
    {
        var body = $": a comment\r\nevent: message\r\ndata:{Delta("é👋")}\r\n\r\ndata: {Delta("b")}\r\n\r\ndata: {Stop}\r\n\r\ndata: [DONE]\r\n\r\n";
        await using var server = new FakeChatServer().Raw(async (stream, token) =>
        {
            await stream.WriteAsync(Encoding.UTF8.GetBytes(Head() + "Transfer-Encoding: chunked\r\n\r\n"), token);
            foreach (var one in Encoding.UTF8.GetBytes(body))
            {
                await stream.WriteAsync(new byte[] { (byte)'1', 13, 10, one, 13, 10 }, token);
            }
            await stream.WriteAsync("0\r\n\r\n"u8.ToArray(), token);
        });
        using var model = server.OpenAI();
        Assert.Equal("é👋b", (await model.RunAsync()).Text());
        Assert.False(server.Request.Headers.ContainsKey("Authorization"));
    }

    [Fact]
    public async Task Text_arrives_before_the_answer_is_complete()
    {
        await using var server = new FakeChatServer().Silent($"{Head()}\r\ndata: {Delta("first")}\n\n");
        using var model = server.OpenAI();
        await foreach (var update in model.GenerateAsync(Ask(), Cancellation))
        {
            Assert.Equal(new ChatModelText("first"), update);
            break;
        }
        // Leaving the loop ends the generation at the server too.
        await server.Closed.Task.WaitAsync(TimeSpan.FromSeconds(30), Cancellation);
    }

    [Fact]
    public async Task An_answer_may_end_without_the_last_event_but_not_before_the_model_is_done()
    {
        await using var server = new FakeChatServer().Events(Delta("Yes."), Stop).Events(Delta("Ye"));
        using var model = server.OpenAI();
        Assert.Equal("Yes.", (await model.RunAsync()).Text());
        var failure = await model.FailAsync();
        Assert.Equal(EngineMessageCodes.WebRequestFailed, failure.ErrorCode);
        Assert.Contains("ResponseEnded", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Collects_tool_calls_from_their_pieces()
    {
        await using var server = new FakeChatServer().Events(
            """{"choices":[{"delta":{"content":"Let me look."}}]}""",
            """{"choices":[{"delta":{"tool_calls":[{"index":0,"id":"a","type":"function","function":{"name":"read","arguments":""}}]}}]}""",
            """{"choices":[{"delta":{"tool_calls":[{"index":0,"function":{"arguments":"{\"path\":"}}]}}]}""",
            """{"choices":[{"delta":{"tool_calls":[{"index":0,"function":{"arguments":"\"x\"}"}},{"index":1,"id":"b","function":{"name":"list"}}]}}]}""",
            // Another id under a known index, the arguments as an object, and a call without a name.
            """{"choices":[{"delta":{"tool_calls":[{"index":1,"id":"c","function":{"name":"find","arguments":{"n":1}}},{"index":2,"id":"d"}]}}]}""",
            """{"choices":[{"delta":{},"finish_reason":"tool_calls"}]}""", Done);
        using var model = server.OpenAI(options => options with { SupportsTools = true });
        var updates = await model.RunAsync(Ask() with { Tools = [new ChatToolDefinition("read", "Reads.", """{"type":"object"}""")] });
        Assert.Equal("Let me look.", updates.Text());
        Assert.Equal(
            [new("a", "read", """{"path":"x"}"""), new("b", "list", "{}"), new("c", "find", """{"n":1}"""), new("d", "(unreadable)", "{}")],
            updates.OfType<ChatModelToolCall>().Select(update => update.Call));
        Assert.Equal(
            """[{"type":"function","function":{"name":"read","description":"Reads.","parameters":{"type":"object"}}}]""",
            server.Request.Json.GetProperty("tools").GetRawText());
    }

    [Fact]
    public async Task Sends_calls_and_results_of_earlier_rounds()
    {
        await using var server = new FakeChatServer().Events(Delta("ok"), Stop, Done);
        using var model = server.OpenAI(options => options with { SupportsTools = true });
        await model.RunAsync(new([
            new(ChatRole.User, "q"),
            new(ChatRole.Assistant, "") { ToolCalls = [new("c1", "read", """{"a":1}""")] },
            new(ChatRole.Tool, "result") { ToolCallId = "c1" }]));
        Assert.Equal(
            """[{"role":"user","content":"q"},{"role":"assistant","content":"","tool_calls":[{"id":"c1","type":"function","function":{"name":"read","arguments":"{\"a\":1}"}}]},{"role":"tool","content":"result","tool_call_id":"c1"}]""",
            server.Request.Json.GetProperty("messages").GetRawText());
    }

    [Fact]
    public async Task Sends_images_as_data()
    {
        await using var server = new FakeChatServer().Events(Delta("A dot."), Stop, Done);
        using var model = server.OpenAI(options => options with { SupportsImages = true, ImageTokens = 500 });
        Assert.Equal(500, model.Info.ImageTokens);
        await model.RunAsync(WithImage());
        var content = server.Request.Json.GetProperty("messages")[0].GetProperty("content");
        Assert.Equal("data:image/png;base64," + Convert.ToBase64String(Png), content[0].GetProperty("image_url").GetProperty("url").GetString());
        Assert.Equal("What is it?", content[1].GetProperty("text").GetString());
    }

    internal static ChatModelRequest WithImage() =>
        new([new ChatMessage(ChatRole.User, "What is it?") { Attachments = [ChatImage.FromBytes(Png, ChatImage.Png)] }]);

    [Theory]
    [InlineData(null, null)]
    [InlineData(true, "medium")]
    [InlineData(false, "none")]
    public async Task Turns_reasoning_on_and_off_and_leaves_it_out_of_the_text(bool? thinking, string? effort)
    {
        await using var server = new FakeChatServer().Events(
            """{"choices":[{"delta":{"reasoning_content":"Hm."}}]}""",
            """{"choices":[{"delta":{"content":[{"type":"thinking","thinking":[]},{"type":"text","text":"<thi"}]}}]}""",
            Delta("nk>secret</th"), Delta("ink>\n\nYes."), Stop, Done);
        using var model = server.OpenAI(options => options with { SupportsReasoning = true });
        Assert.Equal("Yes.", (await model.RunAsync(Ask() with { Thinking = thinking })).Text());
        Assert.Equal(effort, server.Request.Json.TryGetProperty("reasoning_effort", out var sent) ? sent.GetString() : null);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Passes_on_the_reasoning_only_when_asked_for(bool include)
    {
        await using var server = new FakeChatServer().Events(
            """{"choices":[{"delta":{"reasoning_content":"Hm.","reasoning":"Hm."}}]}""",
            """{"choices":[{"delta":{"reasoning_content":"","reasoning":" Well."}}]}""",
            """{"choices":[{"delta":{"content":[{"type":"thinking","thinking":[{"type":"text","text":" So."}]},{"type":"text","text":"<thi"}]}}]}""",
            Delta("nk>secret</th"), Delta("ink>\n\nYes."), Stop, Done);
        using var model = server.OpenAI();
        ChatModelUpdate[] reasoning =
            [new ChatModelReasoning("Hm."), new ChatModelReasoning(" Well."), new ChatModelReasoning(" So."), new ChatModelReasoning("secret")];
        Assert.Equal([.. include ? reasoning : [], new ChatModelText("Yes.")], await model.RunAsync(Ask() with { IncludeReasoning = include }));
    }

    [Fact]
    public async Task Reasoning_that_never_ends_is_no_answer()
    {
        await using var server = new FakeChatServer().Events(Delta("<think>on and"), Delta(" on </th"), Stop, Done);
        using var model = server.OpenAI();
        var updates = await model.RunAsync(Ask() with { IncludeReasoning = true });
        Assert.Equal("on and on </th", string.Concat(updates.Cast<ChatModelReasoning>().Select(update => update.Text)));
    }

    [Fact]
    public async Task Leaves_out_the_fields_the_options_turn_off()
    {
        await using var server = new FakeChatServer().Events(Delta("ok"), Stop, Done);
        using var model = server.OpenAI(options => options with { SendTemperature = false, RequestUsage = false, UseMaxCompletionTokens = true });
        await model.RunAsync(Ask() with { Thinking = false });
        Assert.Equal(["model", "stream", "max_completion_tokens", "messages"], server.Request.Json.EnumerateObject().Select(property => property.Name));
        Assert.Throws<ArgumentException>(() => model.GenerateAsync(Ask() with { TopP = 0.5 }));
    }

    [Fact]
    public async Task Refuses_what_the_model_or_the_interface_does_not_have_before_anything_is_sent()
    {
        await using var server = new FakeChatServer();
        using var model = server.OpenAI();
        var tool = new ChatToolDefinition("t", "d", "{}");
        ChatModelRequest[] refused =
        [
            Ask() with { TopK = 5 }, Ask() with { MinP = 0.1 }, Ask() with { RepeatPenalty = 1.1 }, Ask() with { TopP = 2 }, Ask() with { Seed = -1 },
            Ask() with { Temperature = double.NaN }, Ask() with { Temperature = 0, TopP = 0.5 }, Ask() with { MaxOutputTokens = 0 },
            Ask() with { Thinking = true }, Ask() with { Tools = [tool] }, WithImage(),
        ];
        Assert.All(refused, request => Assert.ThrowsAny<ArgumentException>(() => model.GenerateAsync(request)));
        using var able = server.OpenAI(options => options with { SupportsTools = true, SupportsImages = true });
        Assert.Throws<ArgumentException>(() => able.GenerateAsync(Ask() with { Tools = [tool with { ParametersSchema = "{" }] }));
        Assert.Throws<ArgumentException>(() => able.GenerateAsync(
            new([new ChatMessage(ChatRole.System, "s") { Attachments = [ChatImage.FromBytes(Png, ChatImage.Png)] }])));
        Assert.Empty(server.Requests);
    }

    [Fact]
    public async Task The_reply_languages_come_from_the_options_and_limit_the_turns()
    {
        await using var server = new FakeChatServer().Events(Delta("Hallo."), Stop, Done);
        using var any = server.OpenAI();
        Assert.Null(any.Info.SupportedReplyLanguages);
        using var ollama = server.Ollama(options => options with { SupportedReplyLanguages = ["de", "ar"] });
        Assert.Equal(["de", "ar"], ollama.Info.SupportedReplyLanguages!);
        using var model = server.OpenAI(options => options with { SupportedReplyLanguages = ["de", "ar"] });
        var failure = await Assert.ThrowsAsync<ChatFailureException>(async () =>
        {
            await foreach (var _ in new ChatOrchestrator(model).AnswerAsync(new ChatTurnRequest("What is the capital of France?"), Cancellation))
            {
            }
        });
        Assert.Equal(EngineMessageCodes.ChatLanguageUnsupported, failure.ErrorCode);
        Assert.Empty(server.Requests);
        Assert.Throws<ArgumentException>(() => server.OpenAI(options => options with { SupportedReplyLanguages = ["German"] }));
        Assert.Throws<ArgumentException>(() => server.Ollama(options => options with { SupportedReplyLanguages = ["de", "DE"] }));
    }

    [Fact]
    public async Task Works_with_the_orchestrator()
    {
        await using var server = new FakeChatServer().Events(Delta("Hello "), Delta("there."), Stop, Done);
        using var model = server.OpenAI();
        ChatAnswer? answer = null;
        await foreach (var update in new ChatOrchestrator(model).AnswerAsync(new ChatTurnRequest("Hi"), Cancellation))
        {
            answer = (update as ChatTurnCompleted)?.Answer ?? answer;
        }
        Assert.Equal("Hello there.", answer?.Text);
        Assert.Equal("system", server.Request.Json.GetProperty("messages")[0].GetProperty("role").GetString());
    }

    [Fact]
    public async Task Answers_can_be_generated_at_once()
    {
        await using var server = new FakeChatServer().Events(Delta("ok"), Stop, Done);
        using var model = server.OpenAI();
        var answers = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => model.RunAsync()));
        Assert.All(answers, updates => Assert.Equal("ok", updates.Text()));
        Assert.Equal(8, server.Requests.Count);
    }
}
