// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Chat;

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
