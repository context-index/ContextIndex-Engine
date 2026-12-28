// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Chat.OpenAICompatible;

/// <summary>
/// A model of an <a href="https://docs.ollama.com/api/chat">Ollama</a> server (<c>POST {BaseUrl}/api/chat</c>, streamed) as
/// <see cref="IChatModel"/>. It uses the own interface of Ollama, because the OpenAI-compatible one cannot set the context window: Ollama would
/// use a small one and could cut the prompt. A prompt that does not fit fails instead. Create one and keep it; it is thread-safe.
/// </summary>
public sealed class OllamaChatModel : IChatModel, IDisposable
{
    private readonly OllamaChatOptions _options;
    private readonly ChatServerClient _client;

    /// <summary>Creates a model. Options out of range are refused; the server is not asked.</summary>
    public OllamaChatModel(OllamaChatOptions options)
        : this(options, null)
    {
    }

    internal OllamaChatModel(OllamaChatOptions options, ChatServerNetwork? network)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();
        _options = options;
        _client = new ChatServerClient(options, "/api/chat", "application/x-ndjson", network);
        Info = options.ToInfo();
    }

    /// <summary>
    /// Creates a model whose <see cref="Info"/> says whether it can think, as Ollama states it (<see cref="ChatServerModels.DescribeAsync(ChatServerOptions, CancellationToken)"/>). What
    /// the options say about reasoning counts only when Ollama says nothing. The other options stay as they are.
    /// </summary>
    /// <param name="options">The options.</param>
    /// <param name="cancellationToken">Ends the question to the server.</param>
    /// <exception cref="ChatFailureException">The server cannot be reached or does not have the model; see the codes in the README.</exception>
    public static Task<OllamaChatModel> OpenAsync(OllamaChatOptions options, CancellationToken cancellationToken = default) =>
        OpenAsync(options, null, cancellationToken);

    internal static async Task<OllamaChatModel> OpenAsync(OllamaChatOptions options, ChatServerNetwork? network, CancellationToken cancellationToken)
    {
        var model = await ChatServerModels.DescribeAsync(options, network, cancellationToken);
        return new OllamaChatModel(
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

    /// <summary>Generates an answer. Ollama loads the model first when it is not in memory.</summary>
    /// <exception cref="ChatFailureException">The server cannot be reached, refused the request or failed; see the codes in the README.</exception>
    /// <exception cref="ArgumentException">
    /// The request needs something the options do not declare, or has a sampling value out of its range.
    /// </exception>
    public IAsyncEnumerable<ChatModelUpdate> GenerateAsync(ChatModelRequest request, CancellationToken cancellationToken = default)
    {
        _client.ThrowIfDisposed(this);
        var hasImages = RequestWriter.Check(request, Info);
        return _client.GenerateAsync(
            RequestWriter.Ollama(request, _options), hasImages, () => TokenEstimate.Prompt(request, this), new OllamaAnswerReader(request.IncludeReasoning), cancellationToken);
    }

    /// <summary>Ends running answers with <see cref="ObjectDisposedException"/> and closes the connections.</summary>
    public void Dispose() => _client.Dispose();
}
