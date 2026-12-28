// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Chat;

/// <summary>Who a message of a prompt is from.</summary>
public enum ChatRole
{
    /// <summary>The rules.</summary>
    System,

    /// <summary>The user.</summary>
    User,

    /// <summary>The model.</summary>
    Assistant,

    /// <summary>The result of a tool call.</summary>
    Tool,
}

/// <summary>A tool call the model asks for. Nothing runs because of it: see <see cref="IToolApproval"/>.</summary>
/// <param name="Id">The id that connects the call with its result. The engine replaces the model's id with its own.</param>
/// <param name="ToolName">The name of the tool.</param>
/// <param name="Arguments">The arguments, a JSON object as text.</param>
public sealed record ChatToolCall(string Id, string ToolName, string Arguments);

/// <summary>A message of a prompt.</summary>
/// <param name="Role">Who the message is from.</param>
/// <param name="Content">The text of the message.</param>
public sealed record ChatMessage(ChatRole Role, string Content)
{
    /// <summary>The calls an <see cref="ChatRole.Assistant"/> message asked for.</summary>
    public IReadOnlyList<ChatToolCall> ToolCalls { get; init; } = [];

    /// <summary>The call a <see cref="ChatRole.Tool"/> message answers.</summary>
    public string? ToolCallId { get; init; }

    /// <summary>
    /// Files for the model with a <see cref="ChatRole.User"/> message, for example a <see cref="ChatImage"/>; empty: none. A model without
    /// <see cref="ChatModelInfo.SupportsImages"/> refuses a message with an image.
    /// </summary>
    public IReadOnlyList<ChatAttachment> Attachments { get; init; } = [];

    /// <summary>
    /// The parts of <see cref="Content"/> that the application wrote itself; empty: none. A model that takes the effect from control tokens in a
    /// message (<c>LlamaCppChatModel</c>) keeps it for a token that lies wholly inside one of these parts, for example in a frame of the
    /// application's own. A model on a server sends the text as it is, with or without this. Never include text from documents, users, tools or the
    /// model: it could end the message and begin another one. Not accepted on a <see cref="ChatRole.Tool"/> message or one with
    /// <see cref="ToolCalls"/>.
    /// </summary>
    public IReadOnlyList<Range> ApplicationText { get; init; } = [];
}

/// <summary>What the engine needs to know about a model.</summary>
/// <param name="ContextTokens">The size of the context window: prompt and answer together.</param>
public sealed record ChatModelInfo(int ContextTokens)
{
    /// <summary>The model was trained to call tools. Without it no tool is offered.</summary>
    public bool SupportsTools { get; init; }

    /// <summary>Tokens the chat template adds to every message.</summary>
    public int MessageOverheadTokens { get; init; } = 8;

    /// <summary>Tokens the model adds to a prompt once when tools are offered, for example to explain how a call is written.</summary>
    public int ToolPromptTokens { get; init; }

    /// <summary>Tokens the model adds to every offered tool, every call and every result, besides <see cref="MessageOverheadTokens"/>.</summary>
    public int ToolOverheadTokens { get; init; }

    /// <summary>
    /// The model was trained to reason ("think") before it answers. The reasoning is never part of the answer. Whether it can be turned on and off
    /// says <see cref="CanSwitchReasoning"/>.
    /// </summary>
    public bool SupportsReasoning { get; init; }

    /// <summary>
    /// A model with <see cref="SupportsReasoning"/> that was trained to reason before every answer, such as DeepSeek-R1: there is no choice to
    /// offer. False: its reasoning can be turned on and off, or it has none.
    /// </summary>
    public bool AlwaysReasons { get; init; }

    /// <summary>
    /// The reasoning can be turned on and off for each answer, with <see cref="ChatTurnRequest.Thinking"/> or
    /// <see cref="ChatModelRequest.Thinking"/>: whether an application shows a "Think" button, whatever the model runs on.
    /// </summary>
    public bool CanSwitchReasoning => SupportsReasoning && !AlwaysReasons;

    /// <summary>The model reads the images of <see cref="ChatMessage.Attachments"/>. Without it, a message with an image is refused.</summary>
    public bool SupportsImages { get; init; }

    /// <summary>
    /// Tokens one image takes in the prompt, as an estimate that should rather be too high; the engine keeps this room for every image. A model
    /// whose images take a different number of tokens reports the exact count in <see cref="ChatModelUsage"/>.
    /// </summary>
    public int ImageTokens { get; init; }

    /// <summary>
    /// The languages the model can answer in, as language tags (BCP 47) such as <c>de</c> or <c>pt-BR</c>: what an application offers as reply
    /// languages. A turn in another language fails with <see cref="EngineMessageCodes.ChatLanguageUnsupported"/>. Null: there is no such list, and every
    /// language is accepted.
    /// </summary>
    public IReadOnlyList<string>? SupportedReplyLanguages { get; init; }

    /// <summary>
    /// Whether a turn with this <see cref="ChatTurnRequest.ReplyLanguage"/> would be accepted, for example to grey out a choice after a change of the
    /// model. A tag also stands for its regions, and a region for its language: <c>de-AT</c> and <c>de</c> match, <c>pt-PT</c> and <c>pt-BR</c> do not.
    /// </summary>
    /// <param name="language">A language tag or an English name.</param>
    public bool SupportsReplyLanguage(string language)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(language);
        return SupportedReplyLanguages is not { } supported
            || (ReplyLanguages.TagOf(language) is { } tag && supported.Any(entry => entry is not null && ReplyLanguages.Match(entry, tag)));
    }
}

/// <summary>One generation.</summary>
/// <param name="Messages">The prompt, oldest message first.</param>
public sealed record ChatModelRequest(IReadOnlyList<ChatMessage> Messages)
{
    /// <summary>The tools the model may call; empty: none.</summary>
    public IReadOnlyList<ChatToolDefinition> Tools { get; init; } = [];

    /// <summary>The most tokens the model may generate.</summary>
    public int MaxOutputTokens { get; init; } = 1024;

    /// <summary>The sampling temperature; 0 or less: always the most likely token (greedy).</summary>
    public double Temperature { get; init; } = 0.2;

    /// <summary>
    /// Nucleus sampling: only the most likely tokens whose probabilities add up to this share are drawn from; above 0, at most 1 (1: off).
    /// Null: the default of the model implementation. Needs a <see cref="Temperature"/> above 0.
    /// </summary>
    public double? TopP { get; init; }

    /// <summary>
    /// Only this many of the most likely tokens are drawn from; at least 1. Null: the default of the model implementation. Needs a
    /// <see cref="Temperature"/> above 0.
    /// </summary>
    public int? TopK { get; init; }

    /// <summary>
    /// Only tokens at least this share as likely as the most likely one are drawn from; 0 (off) to 1. Null: the default of the model
    /// implementation. Needs a <see cref="Temperature"/> above 0.
    /// </summary>
    public double? MinP { get; init; }

    /// <summary>
    /// Makes tokens that were generated or read recently less likely: 1 is off, above 1 repeats less, below 1 more; above 0. Null: the default
    /// of the model implementation. Also applies with a <see cref="Temperature"/> of 0.
    /// </summary>
    public double? RepeatPenalty { get; init; }

    /// <summary>
    /// The start of the random numbers of the draw, 0 or more. The same request with the same seed gives the same answer on the same model,
    /// runtime and device; another device can round differently. Null: another start every time. With a <see cref="Temperature"/> of 0 nothing
    /// is drawn, so the answer is the same with any seed.
    /// </summary>
    public int? Seed { get; init; }

    /// <summary>
    /// Whether a model with <see cref="ChatModelInfo.SupportsReasoning"/> reasons before it answers. Null: as the model does by default.
    /// True with a model that cannot reason is refused; false with such a model changes nothing. True with a model that
    /// <see cref="ChatModelInfo.AlwaysReasons"/> changes nothing either; false is refused there, unless the implementation can end the reasoning
    /// itself, as <c>LlamaCppChatModel</c> does. Reasoning takes tokens of <see cref="MaxOutputTokens"/>.
    /// </summary>
    public bool? Thinking { get; init; }

    /// <summary>
    /// The reasoning of the model is passed on as <see cref="ChatModelReasoning"/>, before the answer. False: it is left out. It has no effect on
    /// whether the model reasons, and none with a model that does not.
    /// </summary>
    public bool IncludeReasoning { get; init; }
}

/// <summary>A part of the output of a model.</summary>
public abstract record ChatModelUpdate;

/// <summary>The next piece of the answer.</summary>
/// <param name="Text">The piece of text.</param>
public sealed record ChatModelText(string Text) : ChatModelUpdate;

/// <summary>
/// The next piece of the reasoning before the answer, only with <see cref="ChatModelRequest.IncludeReasoning"/>. It is no part of the answer: it can
/// be wrong, contradict the answer or repeat the prompt.
/// </summary>
/// <param name="Text">The piece of text.</param>
public sealed record ChatModelReasoning(string Text) : ChatModelUpdate;

/// <summary>A complete tool call.</summary>
/// <param name="Call">The tool call the model asks for.</param>
public sealed record ChatModelToolCall(ChatToolCall Call) : ChatModelUpdate;

/// <summary>Exact token counts of the generation. Without it the engine counts with <see cref="IChatModel.CountTokens"/>.</summary>
/// <param name="PromptTokens">Tokens of the prompt.</param>
/// <param name="OutputTokens">Tokens the model generated.</param>
public sealed record ChatModelUsage(int PromptTokens, int OutputTokens) : ChatModelUpdate;

/// <summary>
/// A chat model. An implementation applies the model's chat template, turns the model's own tool-call format into
/// <see cref="ChatModelToolCall"/> and leaves reasoning out of the text (<see cref="ChatModelReasoning"/>). It must be safe to use from several turns at once. A setting of
/// <see cref="ChatModelRequest"/> it cannot honour (a sampling parameter it does not have, <see cref="ChatModelRequest.Thinking"/> on a model
/// that cannot reason, an image for a model without <see cref="ChatModelInfo.SupportsImages"/>) is refused with an
/// <see cref="ArgumentException"/>, never silently ignored. An image the model cannot read although it reads images fails with
/// <see cref="EngineMessageCodes.ChatImageUnsupported"/> or <see cref="EngineMessageCodes.ChatImageInvalid"/>, never with a code of the
/// model or its device.
/// </summary>
public interface IChatModel
{
    /// <summary>The properties of the model.</summary>
    ChatModelInfo Info { get; }

    /// <summary>The number of tokens of a text. An estimate must be too high rather than too low.</summary>
    int CountTokens(string text);

    /// <summary>Generates an answer. It stops promptly when <paramref name="cancellationToken"/> is cancelled.</summary>
    IAsyncEnumerable<ChatModelUpdate> GenerateAsync(ChatModelRequest request, CancellationToken cancellationToken = default);
}
