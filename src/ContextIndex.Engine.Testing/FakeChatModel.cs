// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Runtime.CompilerServices;
using ContextIndex.Engine.Chat;

namespace ContextIndex.Engine.Testing;

/// <summary>What a <see cref="FakeChatModel"/> gives for one generation: its updates, then the end, an exception or silence.</summary>
/// <param name="updates">The updates in order: text, tool calls, and a <see cref="ChatModelUsage"/> when the model should report exact counts.</param>
public sealed class FakeChatReply(params IEnumerable<ChatModelUpdate> updates)
{
    /// <summary>The updates.</summary>
    public IReadOnlyList<ChatModelUpdate> Updates { get; } = [.. updates];

    /// <summary>Thrown after the last update; null: the generation ends well.</summary>
    public Exception? Error { get; init; }

    /// <summary>After the last update the model neither ends nor fails until the generation is cancelled.</summary>
    public bool WaitsForCancellation { get; init; }

    /// <summary>An answer that arrives in these pieces, one token event each.</summary>
    public static FakeChatReply Text(params IEnumerable<string> pieces) => new(pieces.Select(piece => new ChatModelText(piece)));

    /// <summary>A request for one tool call.</summary>
    /// <param name="toolName">The name of the tool.</param>
    /// <param name="arguments">The arguments, a JSON object as text.</param>
    public static FakeChatReply ToolCall(string toolName, string arguments) => new(new ChatModelToolCall(new ChatToolCall("", toolName, arguments)));
}

/// <summary>
/// An <see cref="IChatModel"/> for tests, without a model file: it answers from a script and keeps the requests it got. Like a real model it
/// refuses with an <see cref="ArgumentException"/> what its <see cref="Info"/> does not support, and stops at a cancellation. Thread-safe.
/// </summary>
public sealed class FakeChatModel : IChatModel
{
    private readonly Lock _gate = new();
    private readonly List<ChatModelRequest> _requests = [];
    private readonly Func<ChatModelRequest, int, FakeChatReply> _respond;
    private int _stopped;

    /// <summary>Creates a model with a script.</summary>
    /// <param name="replies">One reply for each generation, in order; the last one is repeated. A turn with tools has several generations.</param>
    public FakeChatModel(params IEnumerable<FakeChatReply> replies)
    {
        ArgumentNullException.ThrowIfNull(replies);
        FakeChatReply[] script = [.. replies];
        if (script.Length == 0)
        {
            throw new ArgumentException("A script has at least one reply.", nameof(replies));
        }
        _respond = (_, number) => script[Math.Min(number, script.Length - 1)];
    }

    /// <summary>Creates a model whose reply depends on the request, for example on a passage in its prompt.</summary>
    public FakeChatModel(Func<ChatModelRequest, FakeChatReply> respond)
    {
        ArgumentNullException.ThrowIfNull(respond);
        _respond = (request, _) => respond(request);
    }

    /// <summary>A model that always gives this answer in these pieces.</summary>
    public static FakeChatModel Says(params IEnumerable<string> pieces) => new(FakeChatReply.Text(pieces));

    /// <summary>The properties of the model; by default 8,000 tokens of context and tools.</summary>
    public ChatModelInfo Info { get; init; } = new(8000) { SupportsTools = true };

    /// <summary>The tokenizer; by default a token is up to four UTF-16 code units.</summary>
    public Func<string, int> TokenCounter { get; init; } = static text => (text.Length + 3) / 4;

    /// <summary>
    /// Awaited before every update, with its number in the generation from 0: move a virtual clock, wait for the test, cancel the turn.
    /// </summary>
    public Func<int, CancellationToken, Task>? BeforeUpdate { get; init; }

    /// <summary>The requests so far, in order: prompts, tools, sampling values.</summary>
    public IReadOnlyList<ChatModelRequest> Requests
    {
        get
        {
            lock (_gate)
            {
                return [.. _requests];
            }
        }
    }

    /// <summary>Generations that ended before their reply was complete: they were cancelled, or the reader stopped.</summary>
    public int StoppedGenerations => Volatile.Read(ref _stopped);

    /// <inheritdoc/>
    public int CountTokens(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return TokenCounter(text);
    }

    /// <inheritdoc/>
    public IAsyncEnumerable<ChatModelUpdate> GenerateAsync(ChatModelRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Tools.Count > 0 && !Info.SupportsTools)
        {
            throw new ArgumentException("The model does not support tools.", nameof(request));
        }
        if (request.Thinking == true && !Info.SupportsReasoning)
        {
            throw new ArgumentException("The model cannot reason.", nameof(request));
        }
        if (request.Thinking == false && Info.SupportsReasoning && Info.AlwaysReasons)
        {
            throw new ArgumentException("The model always reasons.", nameof(request));
        }
        if (!Info.SupportsImages && request.Messages.Any(message => message.Attachments.Count > 0))
        {
            throw new ArgumentException("The model reads no images.", nameof(request));
        }
        return ReplyAsync(request, cancellationToken);
    }

    private async IAsyncEnumerable<ChatModelUpdate> ReplyAsync(ChatModelRequest request, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        int number;
        lock (_gate)
        {
            number = _requests.Count;
            _requests.Add(request);
        }
        var ended = false;
        try
        {
            var reply = _respond(request, number);
            for (var i = 0; i < reply.Updates.Count; i++)
            {
                if (BeforeUpdate is { } wait)
                {
                    await wait(i, cancellationToken);
                }
                cancellationToken.ThrowIfCancellationRequested();
                yield return reply.Updates[i];
            }
            if (reply.WaitsForCancellation)
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }
            ended = true;
            if (reply.Error is { } error)
            {
                throw error;
            }
        }
        finally
        {
            if (!ended)
            {
                Interlocked.Increment(ref _stopped);
            }
        }
    }
}
