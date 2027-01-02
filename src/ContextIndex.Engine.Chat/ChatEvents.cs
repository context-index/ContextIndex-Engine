// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Events;

namespace ContextIndex.Engine.Chat;

/// <summary>A question to answer.</summary>
/// <param name="Question">The question to answer.</param>
public sealed record ChatTurnRequest(string Question)
{
    /// <summary>The id of the turn in events, approvals and audit records.</summary>
    public Guid TurnId { get; init; } = Guid.NewGuid();

    /// <summary>The conversation in <see cref="ChatOptions.Conversations"/>; null: the turn stands alone.</summary>
    public string? ConversationId { get; init; }

    /// <summary>Where to search for passages; null: answer without a search.</summary>
    public ChatSearchScope? Search { get; init; }

    /// <summary>The text to search for instead of the question, for example a follow-up question completed by the host.</summary>
    public string? SearchText { get; init; }

    /// <summary>
    /// The language to answer in, whatever the language of the question: a language tag (BCP 47) such as <c>de</c> or <c>pt-BR</c>, or an English name
    /// such as <c>German</c>. Null: <see cref="ChatOptions.ReplyLanguage"/>, and without that the language of the question. When
    /// <see cref="ChatModelInfo.SupportedReplyLanguages"/> does not have the language, the turn fails with
    /// <see cref="EngineMessageCodes.ChatLanguageUnsupported"/>.
    /// </summary>
    public string? ReplyLanguage { get; init; }

    /// <summary>
    /// Whether the model reasons before it answers this question, for a model with <see cref="ChatModelInfo.CanSwitchReasoning"/>. Null:
    /// <see cref="ChatOptions.Thinking"/>. Any other model answers as it always does, so a choice of the user can stay when the model changes.
    /// What the model reasons arrives only with <see cref="ChatOptions.IncludeReasoning"/>.
    /// </summary>
    public bool? Thinking { get; init; }

    /// <summary>The model may ask for the registered tools.</summary>
    public bool AllowTools { get; init; } = true;

    /// <summary>
    /// Images for the question, for a model with <see cref="ChatModelInfo.SupportsImages"/>; empty: none. Only the question of this turn carries
    /// them: earlier turns of a conversation are text. A model that cannot read images fails the turn with
    /// <see cref="EngineMessageCodes.ChatImageUnsupported"/>, more than <see cref="ChatLimits.MaxImages"/> with
    /// <see cref="EngineMessageCodes.ChatTooManyImages"/>.
    /// </summary>
    public IReadOnlyList<ChatAttachment> Attachments { get; init; } = [];
}

/// <summary>What happens during a turn, in order. The last event of a finished turn is <see cref="ChatTurnCompleted"/>.</summary>
public abstract record ChatEvent;

/// <summary>The search is done (only for turns with a search).</summary>
/// <param name="Sources">The passages the model gets.</param>
/// <param name="Warnings">Why passages may be missing.</param>
public sealed record ChatSourcesFound(IReadOnlyList<ChatSource> Sources, IReadOnlyList<EngineMessage> Warnings) : ChatEvent
{
    /// <summary>The application's sources the model gets; a turn with such sources has this event also without a search.</summary>
    public IReadOnlyList<ChatApplicationSource> ApplicationSources { get; init; } = [];
}

/// <summary>The next piece of the answer. All pieces together are <see cref="ChatAnswer.Text"/>.</summary>
/// <param name="Text">The piece of text.</param>
public sealed record ChatTextDelta(string Text) : ChatEvent;

/// <summary>
/// The next piece of what the model reasons before it answers, only with <see cref="ChatOptions.IncludeReasoning"/>. It is no part of the answer, is not
/// stored, and its citations are not checked. A turn with tool calls can have reasoning before each generation. All of it together is
/// <see cref="ChatAnswer.Reasoning"/>.
/// </summary>
/// <param name="Text">The piece of text. Like the answer it is foreign text.</param>
public sealed record ChatReasoningDelta(string Text) : ChatEvent;

/// <summary>A tool call ended.</summary>
/// <param name="Result">How the call ended and what the model got.</param>
public sealed record ChatToolCallFinished(ChatToolResult Result) : ChatEvent;

/// <summary>The turn is finished and stored.</summary>
/// <param name="Answer">The finished answer.</param>
public sealed record ChatTurnCompleted(ChatAnswer Answer) : ChatEvent;

/// <summary>A tool call of a turn.</summary>
/// <param name="CallId">The call within the turn.</param>
/// <param name="ToolName">The name the model used.</param>
/// <param name="Outcome">How it ended.</param>
public sealed record ChatToolResult(string CallId, string ToolName, ToolCallOutcome Outcome)
{
    /// <summary>The id the answer cites the result by, for example <c>D1</c>; null when the model got no result.</summary>
    public string? SourceId { get; init; }

    /// <summary>The text the model got, filtered and cut; null when it got no result.</summary>
    public string? Text { get; init; }
}

/// <summary>A finished answer. The text is output of a model: a host shows it as untrusted text.</summary>
/// <param name="TurnId">The id of the turn (<see cref="ChatTurnRequest.TurnId"/>).</param>
/// <param name="Text">The text of the answer, all <see cref="ChatTextDelta"/> pieces together.</param>
public sealed record ChatAnswer(Guid TurnId, string Text)
{
    /// <summary>
    /// What the model reasoned before the answer, all <see cref="ChatReasoningDelta"/> pieces together, with an empty line between those of
    /// different generations. It is no part of <see cref="Text"/>, and is kept in the stored conversation as <see cref="ChatTurn.Reasoning"/>.
    /// Null: the model did not reason, or <see cref="ChatOptions.IncludeReasoning"/> is off.
    /// </summary>
    public string? Reasoning { get; init; }

    /// <summary>
    /// How long the model reasoned, from the first piece of <see cref="Reasoning"/> to the first output after it, over all generations. Null
    /// without <see cref="Reasoning"/>.
    /// </summary>
    public TimeSpan? ReasoningTime { get; init; }

    /// <summary>The passages the model got.</summary>
    public IReadOnlyList<ChatSource> Sources { get; init; } = [];

    /// <summary>The passages the answer cites, in the order of their first citation.</summary>
    public IReadOnlyList<ChatSource> Citations { get; init; } = [];

    /// <summary>The tool results the answer cites, in the order of their first citation.</summary>
    public IReadOnlyList<ChatToolResult> CitedToolResults { get; init; } = [];

    /// <summary>Ids the answer cites although the model got no such source. A host must not show them as sources.</summary>
    public IReadOnlyList<string> UnknownCitations { get; init; } = [];

    /// <summary>The tool calls, in order.</summary>
    public IReadOnlyList<ChatToolResult> ToolCalls { get; init; } = [];

    /// <summary>The application's sources the model got (<see cref="ChatOptions.Sources"/>). The stored conversation does not keep them.</summary>
    public IReadOnlyList<ChatApplicationSource> ApplicationSources { get; init; } = [];

    /// <summary>The application's sources the answer cites, in the order of their first citation.</summary>
    public IReadOnlyList<ChatApplicationSource> CitedApplicationSources { get; init; } = [];

    /// <summary>The application's sources that did not fit into the prompt.</summary>
    public int OmittedApplicationSources { get; init; }

    /// <summary>Found passages that did not fit into the prompt.</summary>
    public int OmittedSources { get; init; }

    /// <summary>Loaded earlier turns that did not fit into the prompt.</summary>
    public int OmittedTurns { get; init; }

    /// <summary>What went wrong without ending the turn.</summary>
    public IReadOnlyList<EngineMessage> Warnings { get; init; } = [];
}

/// <summary>How a turn ended.</summary>
public enum ChatTurnOutcome
{
    /// <summary>The answer is complete.</summary>
    Completed,

    /// <summary>The turn was cancelled, or the host stopped reading.</summary>
    Cancelled,

    /// <summary>The turn failed.</summary>
    Failed,
}

/// <summary>The measurements of one turn, published once when it ends. Carries no question, answer, key or tool name.</summary>
/// <param name="TurnId">The id of the turn.</param>
/// <param name="Outcome">How the turn ended.</param>
public sealed record ChatTurnMeasured(Guid TurnId, ChatTurnOutcome Outcome) : EngineEvent
{
    /// <summary>From the start to the end of the turn. It includes the time the host took to read the events.</summary>
    public TimeSpan Total { get; init; }

    /// <summary>The time of the search.</summary>
    public TimeSpan Retrieval { get; init; }

    /// <summary>From the start of the turn to the first text of the answer; null without text.</summary>
    public TimeSpan? FirstToken { get; init; }

    /// <summary>The time the model took until its first output, over all rounds.</summary>
    public TimeSpan PromptProcessing { get; init; }

    /// <summary>The time the model took after its first output, over all rounds, without the time of the host.</summary>
    public TimeSpan Generation { get; init; }

    /// <summary>The time the host took to approve tool calls.</summary>
    public TimeSpan Approval { get; init; }

    /// <summary>The time of the tools and the result filter.</summary>
    public TimeSpan Tools { get; init; }

    /// <summary>Tokens of all prompts of the turn.</summary>
    public int PromptTokens { get; init; }

    /// <summary>Generated tokens.</summary>
    public int OutputTokens { get; init; }

    /// <summary>Tool calls, also those that did not run.</summary>
    public int ToolCalls { get; init; }

    /// <summary>Generated tokens per second of <see cref="Generation"/>; null when nothing was measured.</summary>
    public double? TokensPerSecond => OutputTokens > 0 && Generation > TimeSpan.Zero ? OutputTokens / Generation.TotalSeconds : null;
}
