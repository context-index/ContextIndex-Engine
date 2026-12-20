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
}

/// <summary>One generation.</summary>
/// <param name="Messages">The prompt, oldest message first.</param>
public sealed record ChatModelRequest(IReadOnlyList<ChatMessage> Messages)
{
    /// <summary>The tools the model may call; empty: none.</summary>
    public IReadOnlyList<ChatToolDefinition> Tools { get; init; } = [];

    /// <summary>The most tokens the model may generate.</summary>
    public int MaxOutputTokens { get; init; } = 1024;

    /// <summary>The sampling temperature.</summary>
    public double Temperature { get; init; } = 0.2;
}

/// <summary>A part of the output of a model.</summary>
public abstract record ChatModelUpdate;

/// <summary>The next piece of the answer.</summary>
/// <param name="Text">The piece of text.</param>
public sealed record ChatModelText(string Text) : ChatModelUpdate;

/// <summary>A complete tool call.</summary>
/// <param name="Call">The tool call the model asks for.</param>
public sealed record ChatModelToolCall(ChatToolCall Call) : ChatModelUpdate;

/// <summary>Exact token counts of the generation. Without it the engine counts with <see cref="IChatModel.CountTokens"/>.</summary>
/// <param name="PromptTokens">Tokens of the prompt.</param>
/// <param name="OutputTokens">Tokens the model generated.</param>
public sealed record ChatModelUsage(int PromptTokens, int OutputTokens) : ChatModelUpdate;

/// <summary>
/// A chat model. An implementation applies the model's chat template, turns the model's own tool-call format into
/// <see cref="ChatModelToolCall"/> and leaves reasoning out of the text. It must be safe to use from several turns at once.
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
