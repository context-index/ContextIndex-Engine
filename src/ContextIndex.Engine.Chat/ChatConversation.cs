// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Chat;

/// <summary>A passage the model was given, with the id it cites it by.</summary>
/// <param name="Id">The id in the prompt and in the answer, for example <c>P1</c>. It is valid within one turn.</param>
/// <param name="Citation">The place of the passage; <see cref="Engine.Citation.Passage"/> is the reference a host may store.</param>
/// <param name="Text">The text of the passage.</param>
public sealed record ChatSource(string Id, Citation Citation, string Text)
{
    /// <summary>The store of the passage when the engine has several.</summary>
    public string? StoreId { get; init; }

    /// <summary>Store-internal id, valid until the next write of the document; never store it.</summary>
    public required long DocumentId { get; init; }

    /// <summary>Store-internal id, valid until the next write of the document; never store it.</summary>
    public required long ChunkId { get; init; }
}

/// <summary>A finished question and its answer.</summary>
/// <param name="Question">The question as asked.</param>
/// <param name="Answer">The answer the model gave; it is output of a model, so a host shows it as untrusted text.</param>
public sealed record ChatTurn(string Question, string Answer)
{
    /// <summary>The sources the answer cites.</summary>
    public IReadOnlyList<ChatSource> Citations { get; init; } = [];

    /// <summary>When the answer was finished.</summary>
    public DateTimeOffset FinishedAt { get; init; }
}

/// <summary>
/// Host port that keeps conversations (optional; without one every turn stands alone). Only finished turns arrive: a cancelled or failed
/// one leaves nothing behind. The host runs one turn of a conversation at a time and checks that the user may read the conversation.
/// </summary>
public interface IConversationStore
{
    /// <summary>The newest turns of a conversation, oldest first; empty for an unknown one.</summary>
    ValueTask<IReadOnlyList<ChatTurn>> LoadAsync(string conversationId, int maxTurns, CancellationToken cancellationToken = default);

    /// <summary>Adds a finished turn.</summary>
    ValueTask AppendAsync(string conversationId, ChatTurn turn, CancellationToken cancellationToken = default);
}

/// <summary>Keeps conversations in memory until they are removed. Thread-safe.</summary>
public sealed class InMemoryConversationStore : IConversationStore
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, List<ChatTurn>> _conversations = new(StringComparer.Ordinal);

    /// <inheritdoc/>
    public ValueTask<IReadOnlyList<ChatTurn>> LoadAsync(string conversationId, int maxTurns, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            return ValueTask.FromResult<IReadOnlyList<ChatTurn>>(
                _conversations.TryGetValue(conversationId, out var turns) ? [.. turns.TakeLast(maxTurns)] : []);
        }
    }

    /// <inheritdoc/>
    public ValueTask AppendAsync(string conversationId, ChatTurn turn, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (!_conversations.TryGetValue(conversationId, out var turns))
            {
                _conversations[conversationId] = turns = [];
            }
            turns.Add(turn);
        }
        return ValueTask.CompletedTask;
    }

    /// <summary>Removes a conversation; false when there was none.</summary>
    public bool Remove(string conversationId)
    {
        lock (_gate)
        {
            return _conversations.Remove(conversationId);
        }
    }
}
