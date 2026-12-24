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
