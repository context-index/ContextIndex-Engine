// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Text.Json;
using static ContextIndex.Engine.Chat.OpenAICompatible.Tests.ModelExtensions;

namespace ContextIndex.Engine.Chat.OpenAICompatible.Tests;

/// <summary>The requests and answers of Ollama's own interface.</summary>
public sealed class OllamaTests
{
    private const string Done = """{"message":{"role":"assistant","content":""},"done":true,"done_reason":"stop","prompt_eval_count":20,"eval_count":3}""";

    private static string Part(string text) => $$$"""{"model":"m","message":{"role":"assistant","content":{{{JsonSerializer.Serialize(text)}}}},"done":false}""";

    [Fact]
    public async Task Streams_the_text_and_sets_the_context_window()
    {
        await using var server = new FakeChatServer().Lines(
            """{"message":{"role":"assistant","content":"","thinking":"Hm."},"done":false}""", Part("Hel"), Part("lo"), Done);
        using var model = server.Ollama(options => options with { SupportsReasoning = true, KeepAlive = TimeSpan.FromMinutes(5) });
        var updates = await model.RunAsync(
            Ask() with { MaxOutputTokens = 50, Temperature = 0.5, TopP = 0.9, TopK = 40, MinP = 0.05, RepeatPenalty = 1.1, Seed = 42, Thinking = false });
        Assert.Equal([new ChatModelText("Hel"), new ChatModelText("lo"), new ChatModelUsage(20, 3)], updates);
        Assert.Equal("/api/chat", server.Request.Target);
        Assert.Equal(
            """{"model":"qwen3:8b","stream":true,"truncate":false,"shift":false,"think":false,"keep_alive":"300s","options":{"num_ctx":8000,"num_predict":50,"temperature":0.5,"top_p":0.9,"top_k":40,"min_p":0.05,"repeat_penalty":1.1,"seed":42},"messages":[{"role":"system","content":"Answer briefly."},{"role":"user","content":"Hello?"}]}""",
            server.Request.Body);
    }

    [Fact]
    public async Task Passes_on_the_reasoning_when_asked_for()
    {
        await using var server = new FakeChatServer().Lines(
            """{"message":{"role":"assistant","content":"","thinking":"Hm"},"done":false}""",
            """{"message":{"role":"assistant","content":"","thinking":"."},"done":false}""", Part("Yes."), Done);
        using var model = server.Ollama(options => options with { SupportsReasoning = true });
        Assert.Equal(
            [new ChatModelReasoning("Hm"), new ChatModelReasoning("."), new ChatModelText("Yes."), new ChatModelUsage(20, 3)],
            await model.RunAsync(Ask() with { Thinking = true, IncludeReasoning = true }));
    }

    [Theory]
    [InlineData(-1, "-1s")]
    [InlineData(0, "0s")]
    [InlineData(1500, "2s")]
    public async Task Says_how_long_the_model_stays_in_memory(int milliseconds, string sent)
    {
        await using var server = new FakeChatServer().Lines(Done);
        using var model = server.Ollama(options => options with { KeepAlive = TimeSpan.FromMilliseconds(milliseconds) });
        await model.RunAsync();
        Assert.Equal(sent, server.Request.Json.GetProperty("keep_alive").GetString());
    }

    [Fact]
    public async Task Sends_and_reads_tool_calls()
    {
        await using var server = new FakeChatServer().Lines(
            """{"message":{"role":"assistant","content":"","tool_calls":[{"function":{"name":"read","arguments":{"path":"x"}}},{"id":"b","function":{}}]},"done":false}""", Done);
        using var model = server.Ollama(options => options with { SupportsTools = true });
        var updates = await model.RunAsync(new([
            new(ChatRole.User, "q"),
            new(ChatRole.Assistant, "") { ToolCalls = [new("c1", "read", """{"a":1}"""), new("c2", "list", "no JSON")] },
            new(ChatRole.Tool, "one") { ToolCallId = "c1" },
            new(ChatRole.Tool, "two") { ToolCallId = "c2" }]));
        Assert.Equal(
            [new("call", "read", """{"path":"x"}"""), new("b", "(unreadable)", "{}")], updates.OfType<ChatModelToolCall>().Select(update => update.Call));
        Assert.Equal(
            """[{"role":"user","content":"q"},{"role":"assistant","content":"","tool_calls":[{"function":{"name":"read","arguments":{"a":1}}},{"function":{"name":"list","arguments":{}}}]},{"role":"tool","content":"one","tool_name":"read"},{"role":"tool","content":"two","tool_name":"list"}]""",
            server.Request.Json.GetProperty("messages").GetRawText());
    }

    [Fact]
    public async Task Sends_images_and_names_an_error_about_them()
    {
        await using var server = new FakeChatServer().Lines(Part("A dot."), Done)
            .Error("500 Internal Server Error", "this model is missing data required for image input");
        using var model = server.Ollama(options => options with { SupportsImages = true });
        Assert.Equal("A dot.", (await model.RunAsync(OpenAITests.WithImage())).Text());
        Assert.Equal(Convert.ToBase64String(OpenAITests.Png), server.Request.Json.GetProperty("messages")[0].GetProperty("images")[0].GetString());
        Assert.Equal(EngineMessageCodes.ChatImageUnsupported, (await model.FailAsync(OpenAITests.WithImage())).ErrorCode);
        Assert.Equal(2, server.Requests.Count);
    }

    [Theory]
    [InlineData("""{"error":"the input length exceeds the context length"}""", EngineMessageCodes.ChatPromptTooLong)]
    [InlineData("""{"error":"an error was encountered while running the model"}""", EngineMessageCodes.ChatModelFailed)]
    [InlineData("""{"status":"ok"}""", EngineMessageCodes.ChatServerAnswerInvalid)]
    [InlineData("[1]", EngineMessageCodes.ChatServerAnswerInvalid)]
    public async Task Reports_an_error_inside_the_answer(string line, string code)
    {
        await using var server = new FakeChatServer().Lines(Part("Hel"), line);
        using var model = server.Ollama();
        Assert.Equal(code, (await model.FailAsync()).ErrorCode);
    }

    [Fact]
    public async Task An_answer_without_its_last_line_is_incomplete()
    {
        await using var server = new FakeChatServer().Lines(Part("Hel"));
        using var model = server.Ollama();
        Assert.Equal(EngineMessageCodes.WebRequestFailed, (await model.FailAsync()).ErrorCode);
    }
}
