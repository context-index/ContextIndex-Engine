// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Chat.OpenAICompatible;

/// <summary>
/// Where a chat model runs and how it is asked: what <see cref="OpenAICompatibleChatOptions"/> and <see cref="OllamaChatOptions"/> share. The
/// server gets the whole prompt: the question, the passages of the index, earlier turns and results of tools.
/// </summary>
public abstract record ChatServerOptions
{
    private protected ChatServerOptions(Uri baseUrl, string model, int contextTokens)
    {
        BaseUrl = baseUrl;
        Model = model;
        ContextTokens = contextTokens;
    }

    /// <summary>
    /// The address of the server, http or https, without sign-in data, query and fragment. Its path has only ASCII letters, digits and
    /// <c>- . _ ~ : /</c>. A public server needs https. Redirects are not followed and no proxy is used.
    /// </summary>
    public Uri BaseUrl { get; init; }

    /// <summary>The name of the model as the server knows it.</summary>
    public string Model { get; init; }

    /// <summary>
    /// The context window in tokens, prompt and answer together. The package cannot ask the server for it: a value above the real one makes
    /// long prompts fail, or lets some servers cut them.
    /// </summary>
    public int ContextTokens { get; init; }

    /// <summary>
    /// The server may be on this computer or in the own network, also with http: loopback, private and carrier-grade NAT addresses, never
    /// link-local ones and cloud metadata services. Without it such an address is refused with
    /// <see cref="EngineMessageCodes.WebAddressBlocked"/>. Set it only when somebody who may decide that named the address.
    /// </summary>
    public bool AllowInternalAddress { get; init; }

    /// <summary>
    /// Returns the API key, or null. Asked once per answer, so a key can change. It is sent to <see cref="BaseUrl"/> only, as a bearer token,
    /// and appears in no message, exception or text of this type. Null: no key.
    /// </summary>
    public Func<CancellationToken, ValueTask<string?>>? GetApiKeyAsync { get; init; }

    /// <summary>The model was trained to call tools (<see cref="ChatModelInfo.SupportsTools"/>).</summary>
    public bool SupportsTools { get; init; }

    /// <summary>
    /// The model can reason (<see cref="ChatModelInfo.SupportsReasoning"/>), and unless <see cref="AlwaysReasons"/> is set too, its reasoning can
    /// be turned on and off. <c>OpenAsync</c> of the model asks the server for both.
    /// </summary>
    public bool SupportsReasoning { get; init; }

    /// <summary>
    /// The model reasons before every answer (<see cref="ChatModelInfo.AlwaysReasons"/>): <see cref="ChatModelRequest.Thinking"/> false is
    /// refused, because the server would ignore it or refuse the request. It includes <see cref="SupportsReasoning"/>.
    /// </summary>
    public bool AlwaysReasons { get; init; }

    /// <summary>The model reads images (<see cref="ChatModelInfo.SupportsImages"/>).</summary>
    public bool SupportsImages { get; init; }

    /// <summary>The tokens one image is expected to take at most (<see cref="ChatModelInfo.ImageTokens"/>).</summary>
    public int ImageTokens { get; init; } = 1024;

    /// <summary>
    /// The languages the model can answer in (<see cref="ChatModelInfo.SupportedReplyLanguages"/>), as language tags such as <c>de</c> or <c>pt-BR</c>,
    /// as its publisher states them. The server is not asked. Null: every language is accepted.
    /// </summary>
    public IReadOnlyList<string>? SupportedReplyLanguages { get; init; }

    /// <summary>
    /// Counts the tokens of a text with the tokenizer of the model; it is used by several answers at once. Null: an estimate that is too high
    /// for most texts, so less of the context window is used.
    /// </summary>
    public Func<string, int>? TokenCounter { get; init; }

    /// <summary>
    /// Sends the requests in place of the package's own handler, for the tests of an application. <b>The checks of the address are then those of
    /// this handler</b>: <see cref="AllowInternalAddress"/>, the rule that a public server needs https, <see cref="ConnectTimeout"/> and the rules
    /// about redirects and proxies are applied by the own handler only. It is not disposed with the model. Null: the own handler.
    /// </summary>
    public HttpMessageHandler? HttpHandler { get; init; }

    /// <summary>The time to open a connection.</summary>
    public TimeSpan ConnectTimeout { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>
    /// The time until the first data of the answer arrives, with <see cref="ConnectTimeout"/>. A local server may first load the model and read
    /// a long prompt.
    /// </summary>
    public TimeSpan ResponseTimeout { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>
    /// The longest silence of the server once the answer has begun. Some servers send nothing while the model reasons.
    /// </summary>
    public TimeSpan StallTimeout { get; init; } = TimeSpan.FromMinutes(2);

    /// <summary>
    /// How often a request is sent again when no connection was possible or the server answered with the status 408, 429, 500, 502, 503 or 504;
    /// 0 to 10. An answer that has begun and a timeout are never repeated.
    /// </summary>
    public int MaxRetries { get; init; } = 2;

    /// <summary>The wait before the first repetition; it doubles with each one. A longer <c>Retry-After</c> of the server counts instead.</summary>
    public TimeSpan RetryDelay { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>The longest wait before a repetition. A server that asks for more is not asked again.</summary>
    public TimeSpan MaxRetryDelay { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>The largest answer in bytes, with everything the protocol adds to the text; at most 1 GiB.</summary>
    public int MaxResponseBytes { get; init; } = 16 * 1024 * 1024;

    /// <summary>The clock of the time limits, except <see cref="ConnectTimeout"/>, and of the waits.</summary>
    public TimeProvider TimeProvider { get; init; } = TimeProvider.System;

    internal virtual void Validate()
    {
        ArgumentNullException.ThrowIfNull(BaseUrl);
        ArgumentNullException.ThrowIfNull(TimeProvider);
        ArgumentException.ThrowIfNullOrWhiteSpace(Model);
        if (Model.Length > 256 || Model.Any(char.IsControl))
        {
            throw new ArgumentException("The name of the model has at most 256 characters and no control characters.", nameof(Model));
        }
        ArgumentOutOfRangeException.ThrowIfLessThan(ContextTokens, 64);
        ArgumentOutOfRangeException.ThrowIfNegative(ImageTokens);
        LanguageTags.CheckList(SupportedReplyLanguages, nameof(SupportedReplyLanguages));
        ArgumentOutOfRangeException.ThrowIfNegative(MaxRetries);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(MaxRetries, 10);
        ArgumentOutOfRangeException.ThrowIfLessThan(MaxResponseBytes, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(MaxResponseBytes, 1024 * 1024 * 1024);
        InRange(ConnectTimeout, TimeSpan.FromMilliseconds(1), nameof(ConnectTimeout));
        InRange(ResponseTimeout, TimeSpan.FromMilliseconds(1), nameof(ResponseTimeout));
        InRange(StallTimeout, TimeSpan.FromMilliseconds(1), nameof(StallTimeout));
        InRange(RetryDelay, TimeSpan.Zero, nameof(RetryDelay));
        InRange(MaxRetryDelay, TimeSpan.Zero, nameof(MaxRetryDelay));
    }

    private static void InRange(TimeSpan value, TimeSpan least, string name)
    {
        if (value < least || value > TimeSpan.FromDays(1))
        {
            throw new ArgumentOutOfRangeException(name, value, "The time is out of range; at most one day.");
        }
    }

    internal ChatModelInfo ToInfo() => new(ContextTokens)
    {
        SupportsTools = SupportsTools,
        SupportsReasoning = SupportsReasoning || AlwaysReasons,
        AlwaysReasons = AlwaysReasons,
        SupportsImages = SupportsImages,
        ImageTokens = SupportsImages ? ImageTokens : 0,
        SupportedReplyLanguages = SupportedReplyLanguages?.ToArray(),
        // The chat template is on the server and cannot be measured: what the templates of common models add, rounded up.
        ToolPromptTokens = SupportsTools ? 256 : 0,
        ToolOverheadTokens = SupportsTools ? 32 : 0,
    };
}

/// <summary>How a request tells an OpenAI-compatible server to reason or not (<see cref="ChatModelRequest.Thinking"/>).</summary>
public enum ReasoningSwitchFormat
{
    /// <summary>
    /// <c>reasoning_effort</c>, <c>medium</c> or <c>none</c>: OpenAI and other providers, and current versions of vLLM and of the server of llama.cpp.
    /// </summary>
    Effort,

    /// <summary>
    /// <c>chat_template_kwargs</c> with <c>enable_thinking</c> and <c>thinking</c>, the variables of the chat templates: vLLM, SGLang and the server
    /// of llama.cpp, also older versions. It also turns reasoning on where the server was started with it off. Providers can refuse the field.
    /// </summary>
    ChatTemplate,

    /// <summary>
    /// <c>/think</c> or <c>/no_think</c> at the end of the last user message, as Qwen 3 was trained for: for a server that knows no field. Other models
    /// read it as a part of the question.
    /// </summary>
    Prompt,
}

/// <summary>A model behind the OpenAI-compatible interface.</summary>
/// <param name="BaseUrl">
/// The address in front of <c>chat/completions</c>, for example <c>https://llm.example/v1</c>. See <see cref="ChatServerOptions.BaseUrl"/>.
/// </param>
/// <param name="Model">The name of the model as the server knows it.</param>
/// <param name="ContextTokens">The context window in tokens; see <see cref="ChatServerOptions.ContextTokens"/>.</param>
public sealed record OpenAICompatibleChatOptions(Uri BaseUrl, string Model, int ContextTokens) : ChatServerOptions(BaseUrl, Model, ContextTokens)
{
    /// <summary>
    /// Sends the limit of the answer as <c>max_completion_tokens</c> instead of <c>max_tokens</c>. Newer models of OpenAI need it; many other
    /// servers know only <c>max_tokens</c>.
    /// </summary>
    public bool UseMaxCompletionTokens { get; init; }

    /// <summary>
    /// Sends <see cref="ChatModelRequest.Temperature"/>. Set it to <c>false</c> for a model that accepts only its own temperature, as some
    /// reasoning models do; the temperature of a request then has no effect, and <see cref="ChatModelRequest.TopP"/> is refused.
    /// </summary>
    public bool SendTemperature { get; init; } = true;

    /// <summary>
    /// Asks the server for the token counts of a streamed answer (<c>stream_options</c>). Set it to <c>false</c> for a server that refuses this
    /// field; the engine then counts by itself.
    /// </summary>
    public bool RequestUsage { get; init; } = true;

    /// <summary>
    /// How <see cref="ChatModelRequest.Thinking"/> is sent, for a model whose reasoning can be turned on and off.
    /// <see cref="OpenAICompatibleChatModel.OpenAsync(OpenAICompatibleChatOptions, CancellationToken)"/> chooses it when it recognizes the server.
    /// </summary>
    public ReasoningSwitchFormat ReasoningSwitch { get; init; }

    internal override void Validate()
    {
        base.Validate();
        if (!Enum.IsDefined(ReasoningSwitch))
        {
            throw new ArgumentOutOfRangeException(nameof(ReasoningSwitch));
        }
    }
}

/// <summary>A model of an Ollama server.</summary>
/// <param name="BaseUrl">
/// The address in front of <c>api/chat</c>, for example <c>http://localhost:11434</c>; a server on this computer or in the own network needs
/// <see cref="ChatServerOptions.AllowInternalAddress"/>.
/// </param>
/// <param name="Model">The name of an installed model, for example <c>qwen3:8b</c>. The package does not install models.</param>
/// <param name="ContextTokens">
/// The context window in tokens. Ollama gets it with every request (<c>num_ctx</c>) and needs memory for it; it loads a model again when the
/// value changes.
/// </param>
public sealed record OllamaChatOptions(Uri BaseUrl, string Model, int ContextTokens) : ChatServerOptions(BaseUrl, Model, ContextTokens)
{
    /// <summary>
    /// How long Ollama keeps the model in memory after an answer. <see cref="TimeSpan.Zero"/>: not at all;
    /// <see cref="Timeout.InfiniteTimeSpan"/>: always. Null: as the server is configured.
    /// </summary>
    public TimeSpan? KeepAlive { get; init; }

    internal override void Validate()
    {
        base.Validate();
        if (KeepAlive is { } time && time != Timeout.InfiniteTimeSpan && (time < TimeSpan.Zero || time > TimeSpan.FromDays(365)))
        {
            throw new ArgumentOutOfRangeException(nameof(KeepAlive));
        }
    }
}
