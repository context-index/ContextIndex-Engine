// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Chat;

/// <summary>Keeps conversations in memory until they are removed. Thread-safe.</summary>
public sealed class InMemoryConversationStore : IManagedConversationStore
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

    /// <inheritdoc/>
    public ValueTask<IReadOnlyList<ConversationSummary>> ListPageAsync(
        int limit, ConversationSummary? after = null, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        lock (_gate)
        {
            return ValueTask.FromResult<IReadOnlyList<ConversationSummary>>(
                [.. _conversations
                    .Select(conversation => new ConversationSummary(conversation.Key, conversation.Value.Count, LastFinishedAt(conversation.Value)))
                    .Where(summary => after is null || summary.LastFinishedAt < after.LastFinishedAt
                        || (summary.LastFinishedAt == after.LastFinishedAt && string.CompareOrdinal(summary.Id, after.Id) > 0))
                    .OrderByDescending(summary => summary.LastFinishedAt)
                    .ThenBy(summary => summary.Id, StringComparer.Ordinal)
                    .Take(limit)]);
        }
    }

    /// <inheritdoc/>
    public ValueTask<int> CountAsync(CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            return ValueTask.FromResult(_conversations.Count);
        }
    }

    /// <inheritdoc/>
    public ValueTask<bool> ExistsAsync(string conversationId, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            return ValueTask.FromResult(_conversations.ContainsKey(conversationId));
        }
    }

    /// <inheritdoc/>
    public ValueTask<bool> DeleteAsync(string conversationId, CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(Remove(conversationId));

    /// <inheritdoc/>
    public ValueTask<int> DeleteOlderThanAsync(DateTimeOffset cutoff, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            var deleted = 0;
            foreach (var (id, turns) in _conversations.Where(conversation => LastFinishedAt(conversation.Value) < cutoff).ToArray())
            {
                _conversations.Remove(id);
                deleted += turns.Count;
            }
            return ValueTask.FromResult(deleted);
        }
    }

    /// <inheritdoc/>
    public ValueTask<int> DeleteAllAsync(CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            var deleted = _conversations.Values.Sum(turns => turns.Count);
            _conversations.Clear();
            return ValueTask.FromResult(deleted);
        }
    }

    /// <summary>Removes a conversation; false when there was none.</summary>
    public bool Remove(string conversationId)
    {
        lock (_gate)
        {
            return _conversations.Remove(conversationId);
        }
    }

    private static DateTimeOffset LastFinishedAt(List<ChatTurn> turns) => turns.Max(turn => turn.FinishedAt).ToUniversalTime();
}
