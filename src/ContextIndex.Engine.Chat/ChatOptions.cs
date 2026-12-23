// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Events;

namespace ContextIndex.Engine.Chat;

/// <summary>The limits of a turn.</summary>
public sealed record ChatLimits
{
    /// <summary>The most tokens of one generation; this part of the context window is kept free for the answer.</summary>
    public int MaxOutputTokens { get; init; } = 1024;

    /// <summary>The most earlier turns to load. The token budget can leave the oldest out.</summary>
    public int MaxHistoryTurns { get; init; } = 20;

    /// <summary>
    /// The share of the free prompt that earlier turns may take from the passages, 0 to 1. Room the passages do not need goes to earlier turns.
    /// </summary>
    public double HistoryShare { get; init; } = 0.3;

    /// <summary>How often the model may ask for tools in one turn; 0: never.</summary>
    public int MaxToolRounds { get; init; } = 3;

    /// <summary>The most tool calls of one round; the others do not run.</summary>
    public int MaxToolCallsPerRound { get; init; } = 3;

    /// <summary>The most tokens of one tool result; a longer one is cut and marked as cut.</summary>
    public int MaxToolResultTokens { get; init; } = 1500;

    /// <summary>The longest tool arguments in UTF-16 code units; longer ones are invalid.</summary>
    public int MaxToolArgumentLength { get; init; } = 4000;

    /// <summary>How long the host may take to approve a call; afterwards it counts as refused.</summary>
    public TimeSpan ApprovalTimeout { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>How long a tool, the result filter and the audit may take, each.</summary>
    public TimeSpan ToolTimeout { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>The most images of one question (<see cref="ChatTurnRequest.Attachments"/>); 0: none.</summary>
    public int MaxImages { get; init; } = 4;
}

/// <summary>
/// The texts of the prompt a host can change. The rules that protect against instructions in passages and tool results are always added.
/// </summary>
public sealed record ChatPromptProfile
{
    /// <summary>Who the assistant is. Trusted text: never put foreign text here.</summary>
    public string Role { get; init; } = "You are a helpful assistant that answers questions about the user's documents.";

    /// <summary>How to answer. Trusted text: never put foreign text here.</summary>
    public string AnswerRules { get; init; } =
        "- Start with the direct answer, then explain what matters.\n- Use Markdown.\n- If you are not sure, say so instead of guessing.";

    /// <summary>The prefix of the ids of passages: 1 to 4 upper-case letters.</summary>
    public string PassageIdPrefix { get; init; } = "P";

    /// <summary>The prefix of the ids of tool results: 1 to 4 upper-case letters, different from <see cref="PassageIdPrefix"/>.</summary>
    public string ToolResultIdPrefix { get; init; } = "D";
}

/// <summary>What a <see cref="ChatOrchestrator"/> works with, besides the model.</summary>
public sealed record ChatOptions
{
    /// <summary>Finds passages; null: turns with a search scope are refused.</summary>
    public IChatRetriever? Retriever { get; init; }

    /// <summary>The tools; null: none. They need <see cref="Approval"/>.</summary>
    public ChatToolRegistry? Tools { get; init; }

    /// <summary>Approves every tool call.</summary>
    public IToolApproval? Approval { get; init; }

    /// <summary>Masks tool results.</summary>
    public IToolResultFilter? ResultFilter { get; init; }

    /// <summary>Records tool calls.</summary>
    public IToolAudit? Audit { get; init; }

    /// <summary>Keeps conversations.</summary>
    public IConversationStore? Conversations { get; init; }

    /// <summary>Receives one <see cref="ChatTurnMeasured"/> per turn.</summary>
    public IEngineEventSink? Events { get; init; }

    /// <summary>The limits.</summary>
    public ChatLimits Limits { get; init; } = new();

    /// <summary>The texts of the prompt.</summary>
    public ChatPromptProfile Prompts { get; init; } = new();

    /// <summary>The host's sections of the system prompt, after the engine's rules; null: none.</summary>
    public IPromptSectionProvider? PromptSections { get; init; }

    /// <summary>
    /// The English name of the language of every answer, for example <c>German</c>, whatever the language of the question;
    /// <see cref="ChatTurnRequest.ReplyLanguage"/> overrides it. Null: the language of the question.
    /// </summary>
    public string? ReplyLanguage { get; init; }

    /// <summary>
    /// Passes on what a model with <see cref="ChatModelInfo.SupportsReasoning"/> reasons as <see cref="ChatReasoningDelta"/>. False: it is left out.
    /// </summary>
    public bool IncludeReasoning { get; init; }

    /// <summary>How passages appear as citations in the prompt and in <see cref="ChatOrchestrator.FormatAnswer"/>.</summary>
    public ChatCitationFormatter CitationFormatter { get; init; } = ChatCitationFormatter.Default;

    /// <summary>The clock of timeouts and measurements.</summary>
    public TimeProvider TimeProvider { get; init; } = TimeProvider.System;
}
