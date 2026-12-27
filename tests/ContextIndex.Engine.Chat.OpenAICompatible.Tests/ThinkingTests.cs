// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Text.Json;
using static ContextIndex.Engine.Chat.OpenAICompatible.Tests.FakeChatServer;
using static ContextIndex.Engine.Chat.OpenAICompatible.Tests.ModelExtensions;

namespace ContextIndex.Engine.Chat.OpenAICompatible.Tests;

/// <summary>Whether a model of a server can think, the switch for it, and the reasoning beside the answer.</summary>
public sealed class ThinkingTests
{
    // The ends of the real templates.
    private const string Qwen3 = "{%- if '</think>' in content %}{% endif %}{%- if enable_thinking is defined and enable_thinking is false %}{{- '<think>\\n\\n</think>\\n\\n' }}{%- endif %}";
    private const string R1 = "{{content.split('</think>')[-1]}}{{'<|Assistant|><think>\\n'}}";
    private const string Gemma4 = "{%- if enable_thinking %}{{- '<|think|>' }}{%- endif %}{{- '<|channel>thought' }}";
    private const string GptOss = "{{- '<|start|>assistant<|channel|>analysis<|message|>' }}{{ reasoning_effort }}";
    private const string Granite = "{%- elif thinking %}Write your thoughts between <think></think> and write your response between <response></response>";

    private static OpenAICompatibleChatOptions Options(string model = "m", string baseUrl = "http://llm.test:8000/v1") =>
        new(new Uri(baseUrl), model, 8000) { AllowInternalAddress = true, RetryDelay = TimeSpan.Zero };

    private static OllamaChatOptions OllamaOptions(string model) =>
        new(new Uri("http://localhost:11434"), model, 8000) { AllowInternalAddress = true, RetryDelay = TimeSpan.Zero };

    private static string List(params string[] entries) => $$"""{"object":"list","data":[{{string.Join(',', entries)}}]}""";

    private static (bool Supports, bool Always, bool CanSwitch, ReasoningSource Source) Facts(ChatServerModel model) =>
        (model.SupportsReasoning, model.AlwaysReasons, model.CanSwitchReasoning, model.ReasoningSource);

    /// <summary>A server that thinks as its request says, like the one of llama.cpp with a hybrid model.</summary>
    private static FakeChatServer Hybrid() => new FakeChatServer()
        .Route("/v1/models", List("""{"id":"m","owned_by":"llamacpp"}"""))
        .Route("/props", JsonSerializer.Serialize(new { chat_template = Qwen3 }));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_switch_reaches_a_recognized_server_and_the_reasoning_is_never_in_the_answer(bool thinking)
    {
        await using var server = Hybrid();
        server.Raw((stream, token) =>
        {
            var on = server.Requests.Last().Json.GetProperty("chat_template_kwargs").GetProperty("enable_thinking").GetBoolean();
            string[] events = on
                ? ["""{"choices":[{"delta":{"reasoning_content":"SECRET "}}]}""", """{"choices":[{"delta":{"reasoning_content":"thought"}}]}""", Delta("Paris."), Stop, Done]
                : [Delta("Paris."), Stop, Done];
            return stream.WriteAsync(System.Text.Encoding.UTF8.GetBytes(Head() + "\r\n" + string.Concat(events.Select(data => $"data: {data}\n\n"))), token).AsTask();
        });
        using var model = await OpenAICompatibleChatModel.OpenAsync(Options(), server.Network, Cancellation);
        Assert.True(model.Info is { SupportsReasoning: true, AlwaysReasons: false, CanSwitchReasoning: true });

        var updates = await model.RunAsync(Ask() with { Thinking = thinking, IncludeReasoning = true });

        Assert.Equal("Paris.", updates.Text());
        Assert.Equal(thinking ? "SECRET thought" : "", string.Concat(updates.OfType<ChatModelReasoning>().Select(update => update.Text)));
        var sent = server.Requests.Last().Json;
        Assert.Equal(thinking, sent.GetProperty("chat_template_kwargs").GetProperty("thinking").GetBoolean());
        Assert.False(sent.TryGetProperty("reasoning_effort", out _));
    }

    [Theory]
    [InlineData(ReasoningSwitchFormat.Effort, true, "\"reasoning_effort\":\"medium\"")]
    [InlineData(ReasoningSwitchFormat.Effort, false, "\"reasoning_effort\":\"none\"")]
    [InlineData(ReasoningSwitchFormat.ChatTemplate, true, "\"chat_template_kwargs\":{\"enable_thinking\":true,\"thinking\":true}")]
    [InlineData(ReasoningSwitchFormat.ChatTemplate, false, "\"chat_template_kwargs\":{\"enable_thinking\":false,\"thinking\":false}")]
    [InlineData(ReasoningSwitchFormat.Prompt, true, "{\"role\":\"user\",\"content\":\"second /no_think /think\"}")]
    [InlineData(ReasoningSwitchFormat.Prompt, false, "{\"role\":\"user\",\"content\":\"second /no_think /no_think\"}")]
    public async Task Each_format_sends_its_switch_and_only_when_asked(ReasoningSwitchFormat format, bool thinking, string expected)
    {
        await using var server = new FakeChatServer().Events(Delta("ok"), Stop, Done);
        using var model = server.OpenAI(options => options with { SupportsReasoning = true, ReasoningSwitch = format });
        var request = new ChatModelRequest([new(ChatRole.User, "first"), new(ChatRole.Assistant, "a"), new(ChatRole.User, "second /no_think")]);
        await model.RunAsync(request);
        var plain = server.Requests.Last().Body;
        await model.RunAsync(request with { Thinking = thinking });
        var switched = server.Requests.Last().Body;

        Assert.Contains(expected, switched, StringComparison.Ordinal);
        Assert.Contains("\"content\":\"first\"", switched, StringComparison.Ordinal);
        Assert.DoesNotContain("reasoning_effort", plain, StringComparison.Ordinal);
        Assert.DoesNotContain("chat_template_kwargs", plain, StringComparison.Ordinal);
        Assert.Contains("\"second /no_think\"", plain, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_mark_in_the_prompt_also_goes_with_an_image()
    {
        await using var server = new FakeChatServer().Events(Delta("ok"), Stop, Done);
        using var model = server.OpenAI(options => options with { SupportsReasoning = true, SupportsImages = true, ReasoningSwitch = ReasoningSwitchFormat.Prompt });
        await model.RunAsync(OpenAITests.WithImage() with { Thinking = false });
        Assert.Contains("\"text\":\"What is it? /no_think\"", server.Request.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_model_that_always_reasons_has_no_switch_and_no_field()
    {
        await using var server = new FakeChatServer().Events("""{"choices":[{"delta":{"reasoning":"Hm."}}]}""", Delta("Yes."), Stop, Done);
        using var model = server.OpenAI(options => options with { AlwaysReasons = true });
        Assert.True(model.Info is { SupportsReasoning: true, CanSwitchReasoning: false });
        Assert.Throws<ArgumentException>(() => model.GenerateAsync(Ask() with { Thinking = false }));
        Assert.Equal("Yes.", (await model.RunAsync(Ask() with { Thinking = true, IncludeReasoning = true })).Text());
        Assert.DoesNotContain("reasoning_effort", server.Request.Body, StringComparison.Ordinal);
        using var ollama = server.Ollama(options => options with { AlwaysReasons = true });
        Assert.Throws<ArgumentException>(() => ollama.GenerateAsync(Ask() with { Thinking = false }));
    }

    public static TheoryData<string, bool, bool> Templates => new()
    {
        { Qwen3, true, false }, { R1, true, true }, { Gemma4, true, false }, { GptOss, true, true }, { Granite, false, false }, { "{{ content }}", false, false },
    };

    [Theory]
    [MemberData(nameof(Templates))]
    public async Task Reads_the_chat_template_of_a_llama_cpp_server(string template, bool supports, bool always)
    {
        await using var server = new FakeChatServer()
            .Route("/v1/models", List("""{"id":"file.gguf","owned_by":"llamacpp"}""")).Route("/props", JsonSerializer.Serialize(new { chat_template = template }));
        var expected = (supports, always, supports && !always, ReasoningSource.Server);
        // This server has one model and answers with it whatever name is asked for.
        var described = await ChatServerModels.DescribeAsync(Options("any"), server.Network, Cancellation);
        Assert.Equal(("any", expected), (described.Name, Facts(described)));
        var listed = Assert.Single(await ChatServerModels.ListAsync(Options(), server.Network, Cancellation));
        Assert.Equal(("file.gguf", expected), (listed.Name, Facts(listed)));
        Assert.Equal(ReasoningSwitchFormat.ChatTemplate, listed.ReasoningSwitch);
    }

    [Fact]
    public async Task Asks_a_llama_cpp_server_with_several_models_about_one_without_loading_it()
    {
        await using var server = new FakeChatServer()
            .Route("/v1/models", List("""{"id":"org/a:Q4","owned_by":"llamacpp"}""", """{"id":"b","owned_by":"llamacpp"}"""))
            .Route("/props?model=org%2Fa%3AQ4&autoload=false", JsonSerializer.Serialize(new { chat_template = R1 }))
            .Route("/props?model=b&autoload=false", "{}", "400 Bad Request");
        Assert.Equal((true, true, false, ReasoningSource.Server), Facts(await ChatServerModels.DescribeAsync(Options("org/a:Q4"), server.Network, Cancellation)));
        Assert.Equal((false, false, false, ReasoningSource.Unknown), Facts(await ChatServerModels.DescribeAsync(Options("b"), server.Network, Cancellation)));
    }

    [Fact]
    public async Task Reads_what_a_provider_says_in_its_list()
    {
        await using var server = new FakeChatServer().Route("/v1/models", List(
            """{"id":"a","reasoning":{"mandatory":false},"supported_parameters":["reasoning"]}""", """{"id":"b","reasoning":{"mandatory":true}}""",
            """{"id":"qwen3-8b","supported_parameters":["tools"]}""", """{"id":"d","supported_parameters":["tools","reasoning"]}""",
            """{"id":"e","reasoning":null}""", """{"name":"no id"}"""));
        var models = await ChatServerModels.ListAsync(Options() with { GetApiKeyAsync = _ => new("sk-test-123") }, server.Network, Cancellation);
        Assert.Equal(["a", "b", "qwen3-8b", "d", "e"], models.Select(model => model.Name));
        Assert.Equal(
            [
                (true, false, true, ReasoningSource.Server), (true, true, false, ReasoningSource.Server), (false, false, false, ReasoningSource.Server),
                (true, false, true, ReasoningSource.Server), (false, false, false, ReasoningSource.Unknown),
            ],
            models.Select(Facts));
        Assert.Equal("Bearer sk-test-123", server.Request.Headers["Authorization"]);
    }

    [Fact]
    public async Task Reads_the_settings_LM_Studio_allows()
    {
        await using var server = new FakeChatServer()
            .Route("/v1/models", List(
                """{"id":"google/gemma-4","owned_by":"organization_owner"}""", """{"id":"copy:2","owned_by":"organization_owner"}""",
                """{"id":"plain","owned_by":"organization_owner"}"""))
            .Route("/api/v1/models", """
                {"models":[
                {"key":"google/gemma-4","capabilities":{"reasoning":{"allowed_options":["off","on"],"default":"on"}}},
                {"key":"deepseek","loaded_instances":[{"id":"copy:2"}],"capabilities":{"reasoning":{"allowed_options":["on"],"default":"on"}}},
                {"key":"plain","capabilities":{"vision":false}}]}
                """);
        Assert.Equal(
            [(true, false, true, ReasoningSource.Server), (true, true, false, ReasoningSource.Server), (false, false, false, ReasoningSource.Unknown)],
            (await ChatServerModels.ListAsync(Options(), server.Network, Cancellation)).Select(Facts));
    }

    [Theory]
    [InlineData("""{"capabilities":["completion","thinking"]}""", "qwen3:8b", true, false)]
    [InlineData("""{"capabilities":["completion","thinking"]}""", "gpt-oss:20b", true, true)]
    [InlineData("""{"capabilities":["completion"]}""", "qwen3:8b", false, false)]
    [InlineData("""{"capabilities":["thinking"],"thinking":{"values":[true,false]}}""", "x", true, false)]
    [InlineData("""{"capabilities":["thinking"],"thinking":{"values":["low","high"]}}""", "x", true, true)]
    [InlineData("""{"thinking":{"values":[false]}}""", "x", false, false)]
    public async Task Asks_Ollama_about_the_model(string shown, string name, bool supports, bool always)
    {
        await using var server = new FakeChatServer().Route("/api/show", shown);
        using var model = await OllamaChatModel.OpenAsync(OllamaOptions(name) with { SupportsReasoning = !supports }, server.Network, Cancellation);
        Assert.Equal((supports, always, supports && !always), (model.Info.SupportsReasoning, model.Info.AlwaysReasons, model.Info.CanSwitchReasoning));
        Assert.Equal($$"""{"model":"{{name}}"}""", server.Request.Body);
    }

    [Fact]
    public async Task Lists_the_models_of_Ollama_and_fails_for_a_missing_one()
    {
        await using var server = new FakeChatServer()
            .Route("/api/tags", """{"models":[{"name":"llama3:8b","capabilities":["completion"]},{"name":"qwen3:8b"}]}""")
            .Route("/api/show", """{"error":"model not found"}""", "404 Not Found");
        Assert.Equal(
            [("llama3:8b", (false, false, false, ReasoningSource.Server)), ("qwen3:8b", (true, false, true, ReasoningSource.ModelName))],
            (await ChatServerModels.ListAsync(OllamaOptions("any"), server.Network, Cancellation)).Select(model => (model.Name, Facts(model))));
        var failure = await Assert.ThrowsAsync<ChatFailureException>(() => OllamaChatModel.OpenAsync(OllamaOptions("x"), server.Network, Cancellation));
        Assert.Equal(EngineMessageCodes.ChatServerModelNotFound, failure.ErrorCode);
    }

    [Theory]
    [InlineData("Qwen/Qwen3-8B", true, false)]
    [InlineData("qwen3:4b", true, false)]
    [InlineData("Qwen3_5-9B-Q4_K_M.gguf", true, false)]
    [InlineData("zai-org/GLM-4.6V-Flash", true, false)]
    [InlineData("HuggingFaceTB/SmolLM3-3B", true, false)]
    [InlineData("Qwen3-4B-Thinking-2507", true, true)]
    [InlineData("DeepSeek-R1-0528-Qwen3-8B", true, true)]
    [InlineData("QwQ-32B", true, true)]
    [InlineData("openai/gpt-oss-20b", true, true)]
    [InlineData("Qwen3-235B-A22B-Instruct-2507", false, false)]
    [InlineData("Qwen3-Coder-30B", false, false)]
    [InlineData("Qwen3-Embedding-0.6B", false, false)]
    [InlineData("qwen2.5-0.5b-instruct", null, false)]
    [InlineData("gpt-4o", null, false)]
    public async Task Without_a_word_of_the_server_the_name_counts(string name, bool? supports, bool always)
    {
        await using var server = new FakeChatServer().Error("404 Not Found");
        var model = await ChatServerModels.DescribeAsync(Options(name), server.Network, Cancellation);
        var source = supports is null ? ReasoningSource.Unknown : ReasoningSource.ModelName;
        Assert.Equal((supports == true, always, supports == true && !always, source), Facts(model));
        Assert.Null(model.ReasoningSwitch);
    }

    [Fact]
    public async Task The_application_counts_more_than_the_name_and_the_server_more_than_the_application()
    {
        await using var server = new FakeChatServer().Route("/v1/models", List("""{"id":"qwen3-8b","owned_by":"vllm"}""", """{"id":"s","reasoning":{"mandatory":true}}"""));
        using var named = await OpenAICompatibleChatModel.OpenAsync(Options("qwen3-8b") with { AlwaysReasons = true }, server.Network, Cancellation);
        Assert.True(named.Info.AlwaysReasons);
        using var guessed = await OpenAICompatibleChatModel.OpenAsync(Options("qwen3-8b"), server.Network, Cancellation);
        Assert.True(guessed.Info.CanSwitchReasoning);
        using var unknown = await OpenAICompatibleChatModel.OpenAsync(Options("alias") with { SupportsReasoning = true }, server.Network, Cancellation);
        Assert.True(unknown.Info.CanSwitchReasoning);
        using var stated = await OpenAICompatibleChatModel.OpenAsync(Options("s") with { SupportsReasoning = true }, server.Network, Cancellation);
        Assert.False(stated.Info.CanSwitchReasoning);
    }

    [Theory]
    [InlineData("401 Unauthorized", "{}", EngineMessageCodes.ChatServerKeyRefused)]
    [InlineData("200 OK", "<html>", EngineMessageCodes.ChatServerAnswerInvalid)]
    [InlineData("200 OK", "{\"data\":7}", EngineMessageCodes.ChatServerAnswerInvalid)]
    public async Task A_list_that_fails_has_the_codes_of_an_answer(string status, string body, string code)
    {
        await using var server = new FakeChatServer().Route("/v1/models", body, status);
        var failure = await Assert.ThrowsAsync<ChatFailureException>(() => ChatServerModels.ListAsync(Options(), server.Network, Cancellation));
        Assert.Equal(code, failure.ErrorCode);
    }

    [Fact]
    public async Task A_list_above_the_size_and_a_blocked_address_are_refused()
    {
        await using var server = new FakeChatServer().Route("/v1/models", List("""{"id":"m"}"""));
        var tooLarge = await Assert.ThrowsAsync<ChatFailureException>(
            () => ChatServerModels.ListAsync(Options() with { MaxResponseBytes = 10 }, server.Network, Cancellation));
        Assert.Equal(EngineMessageCodes.WebResponseTooLarge, tooLarge.ErrorCode);
        var blocked = await Assert.ThrowsAsync<ChatFailureException>(
            () => ChatServerModels.ListAsync(Options() with { AllowInternalAddress = false }, server.Network, Cancellation));
        Assert.Equal(EngineMessageCodes.WebAddressBlocked, blocked.ErrorCode);
    }

    /// <summary>The handler of an application's test, instead of a server.</summary>
    private sealed class Handler : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];

        public bool IsDisposed { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add($"{request.Method} {request.RequestUri}");
            return Task.FromResult(new HttpResponseMessage
            {
                Content = new StringContent(request.Method == HttpMethod.Get ? List("""{"id":"qwen3-8b"}""") : $"data: {Delta("Hi")}\n\ndata: {Done}\n\n"),
            });
        }

        protected override void Dispose(bool disposing)
        {
            IsDisposed = true;
            base.Dispose(disposing);
        }
    }

    [Fact]
    public async Task An_application_can_put_its_own_handler_in_place()
    {
        using var handler = new Handler();
        using (var model = await OpenAICompatibleChatModel.OpenAsync(new(new Uri("https://llm.invalid/v1"), "qwen3-8b", 8000) { HttpHandler = handler }, Cancellation))
        {
            Assert.True(model.Info.CanSwitchReasoning);
            Assert.Equal("Hi", (await model.RunAsync()).Text());
        }
        Assert.Equal(["GET https://llm.invalid/v1/models", "POST https://llm.invalid/v1/chat/completions"], handler.Requests);
        Assert.False(handler.IsDisposed);
    }
}
