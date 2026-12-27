// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Chat.OpenAICompatible;

/// <summary>
/// A model behind the OpenAI-compatible interface (<c>POST {BaseUrl}/chat/completions</c>, streamed) as <see cref="IChatModel"/>: OpenAI and
/// other providers, and local servers such as vLLM, the server of llama.cpp and LM Studio. The whole prompt leaves the application. Create one
/// and keep it; it is thread-safe. For Ollama use <see cref="OllamaChatModel"/>.
/// </summary>
public sealed class OpenAICompatibleChatModel : IChatModel, IDisposable
{
    private readonly OpenAICompatibleChatOptions _options;
    private readonly ChatServerClient _client;

    /// <summary>Creates a model. Options out of range are refused; the server is not asked.</summary>
    public OpenAICompatibleChatModel(OpenAICompatibleChatOptions options)
        : this(options, null)
    {
    }

    internal OpenAICompatibleChatModel(OpenAICompatibleChatOptions options, ChatServerNetwork? network)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();
        _options = options;
        _client = new ChatServerClient(options, "/chat/completions", "text/event-stream", network);
        Info = options.ToInfo();
    }

    /// <summary>
    /// Creates a model whose <see cref="Info"/> says whether it can think, as the server states it
    /// (<see cref="ChatServerModels.DescribeAsync(ChatServerOptions, CancellationToken)"/>). What the options say about reasoning counts only when the server says nothing, and
    /// <see cref="OpenAICompatibleChatOptions.ReasoningSwitch"/> only when the server is not recognized. The other options stay as they are.
    /// </summary>
    /// <param name="options">The options.</param>
    /// <param name="cancellationToken">Ends the questions to the server.</param>
    /// <exception cref="ChatFailureException">The server cannot be reached or refused the key; see the codes in the README.</exception>
    public static Task<OpenAICompatibleChatModel> OpenAsync(OpenAICompatibleChatOptions options, CancellationToken cancellationToken = default) =>
        OpenAsync(options, null, cancellationToken);

    internal static async Task<OpenAICompatibleChatModel> OpenAsync(
        OpenAICompatibleChatOptions options, ChatServerNetwork? network, CancellationToken cancellationToken)
    {
        var model = await ChatServerModels.DescribeAsync(options, network, cancellationToken);
        options = options with { ReasoningSwitch = model.ReasoningSwitch ?? options.ReasoningSwitch };
        return new OpenAICompatibleChatModel(
            model.Replaces(options) ? options with { SupportsReasoning = model.SupportsReasoning, AlwaysReasons = model.AlwaysReasons } : options, network);
    }

    /// <inheritdoc/>
    public ChatModelInfo Info { get; }

    /// <summary>The number of tokens by <see cref="ChatServerOptions.TokenCounter"/>, otherwise an estimate.</summary>
    public int CountTokens(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return (_options.TokenCounter ?? TokenEstimate.Count)(text);
    }

    /// <summary>
    /// Generates an answer. <see cref="ChatModelRequest.Thinking"/> is sent as <see cref="OpenAICompatibleChatOptions.ReasoningSwitch"/> says, by
    /// default as <c>reasoning_effort</c>: <c>medium</c> or <c>none</c>. For a model that always reasons nothing is sent.
    /// <see cref="ChatModelRequest.Seed"/> is sent; whether the same seed gives the same answer depends on the server.
    /// </summary>
    /// <exception cref="ChatFailureException">The server cannot be reached, refused the request or failed; see the codes in the README.</exception>
    /// <exception cref="ArgumentException">
    /// The request needs something the options do not declare, has a sampling value out of its range, or sets top-k, min-p or a repeat penalty:
    /// the interface has no such fields.
    /// </exception>
    public IAsyncEnumerable<ChatModelUpdate> GenerateAsync(ChatModelRequest request, CancellationToken cancellationToken = default)
    {
        _client.ThrowIfDisposed(this);
        var hasImages = RequestWriter.Check(request, Info);
        if (request.TopK is not null || request.MinP is not null || request.RepeatPenalty is not null)
        {
            throw new ArgumentException("The OpenAI-compatible interface has no TopK, MinP and RepeatPenalty.", nameof(request));
        }
        if (request.TopP is not null && !_options.SendTemperature)
        {
            throw new ArgumentException("TopP needs a temperature, and the options do not send one.", nameof(request));
        }
        return _client.GenerateAsync(
            RequestWriter.OpenAI(request, _options), hasImages, () => TokenEstimate.Prompt(request, this), new OpenAIAnswerReader(request.IncludeReasoning), cancellationToken);
    }

    /// <summary>Ends running answers with <see cref="ObjectDisposedException"/> and closes the connections.</summary>
    public void Dispose() => _client.Dispose();
}
