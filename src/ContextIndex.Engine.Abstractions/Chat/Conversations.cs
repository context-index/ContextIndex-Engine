// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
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

    /// <summary>What the model reasoned before the answer. Null: it did not reason, or reasoning was left out of this turn.</summary>
    public string? Reasoning { get; init; }

    /// <summary>How long the model reasoned. Null without <see cref="Reasoning"/>.</summary>
    public TimeSpan? ReasoningTime { get; init; }
}

/// <summary>A conversation of a <see cref="IManagedConversationStore"/>, without its turns.</summary>
/// <param name="Id">The id the application gave it.</param>
/// <param name="Turns">How many turns it has.</param>
/// <param name="LastFinishedAt">When its last answer was finished, in UTC.</param>
public sealed record ConversationSummary(string Id, int Turns, DateTimeOffset LastFinishedAt);

/// <summary>
/// A conversation store that can also list, count and delete what it keeps, for a history screen and for the application's rule about how long
/// conversations stay. A conversation exists when it has at least one turn.
/// </summary>
public interface IManagedConversationStore : IConversationStore
{
    /// <summary>
    /// A page of the conversations, the one with the newest answer first; equal times are ordered by the id, in an order of the store. The page is
    /// empty after the last conversation.
    /// </summary>
    /// <param name="limit">The most conversations to return, at least 1.</param>
    /// <param name="after">The last entry of the page before; null for the first page. It may be deleted or have new turns meanwhile.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    ValueTask<IReadOnlyList<ConversationSummary>> ListPageAsync(int limit, ConversationSummary? after = null, CancellationToken cancellationToken = default);

    /// <summary>How many conversations there are.</summary>
    ValueTask<int> CountAsync(CancellationToken cancellationToken = default);

    /// <summary>Whether the conversation has a turn.</summary>
    ValueTask<bool> ExistsAsync(string conversationId, CancellationToken cancellationToken = default);

    /// <summary>Deletes a conversation; false when there was none.</summary>
    ValueTask<bool> DeleteAsync(string conversationId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Deletes every conversation whose newest answer was finished before <paramref name="cutoff"/>, each as a whole; one with a newer answer keeps
    /// all its turns. A turn appended without <see cref="ChatTurn.FinishedAt"/> counts as older than any time.
    /// </summary>
    /// <param name="cutoff">Conversations last answered before this moment are deleted; one answered exactly then stays.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The number of deleted turns.</returns>
    ValueTask<int> DeleteOlderThanAsync(DateTimeOffset cutoff, CancellationToken cancellationToken = default);

    /// <summary>Deletes every conversation.</summary>
    /// <returns>The number of deleted turns.</returns>
    ValueTask<int> DeleteAllAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Host port that keeps conversations (optional; without one every turn stands alone). Only finished turns arrive: a cancelled or failed
/// one leaves nothing behind. The host runs one turn of a conversation at a time and checks that the user may read the conversation. A store
/// that writes to disk leaves out <see cref="ChatSource.DocumentId"/> and <see cref="ChatSource.ChunkId"/>: they are 0 in the turns it loads.
/// </summary>
public interface IConversationStore
{
    /// <summary>The newest turns of a conversation, oldest first; empty for an unknown one.</summary>
    ValueTask<IReadOnlyList<ChatTurn>> LoadAsync(string conversationId, int maxTurns, CancellationToken cancellationToken = default);

    /// <summary>Adds a finished turn.</summary>
    ValueTask AppendAsync(string conversationId, ChatTurn turn, CancellationToken cancellationToken = default);
}
