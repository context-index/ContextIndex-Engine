// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Chat.OpenAICompatible;

/// <summary>Where <see cref="ChatServerModel"/> knows from whether a model can think.</summary>
public enum ReasoningSource
{
    /// <summary>From nowhere: the server does not say it, and the name is of no known family. The model counts as one that does not reason.</summary>
    Unknown,

    /// <summary>From the name: the server does not say it, but the family is known. A model that was renamed or changed can be different.</summary>
    ModelName,

    /// <summary>From the server: it names the capability, or shows the chat template of the model.</summary>
    Server,
}

/// <summary>A model of a server, from <see cref="ChatServerModels"/>. The properties about reasoning mean the same as in <see cref="ChatModelInfo"/>.</summary>
/// <param name="Name">The name for <see cref="ChatServerOptions.Model"/>, as the server writes it.</param>
public sealed record ChatServerModel(string Name)
{
    /// <summary>The model can reason ("think") before it answers.</summary>
    public bool SupportsReasoning { get; init; }

    /// <summary>The model reasons before every answer; there is no choice to offer.</summary>
    public bool AlwaysReasons { get; init; }

    /// <summary>The reasoning can be turned on and off for each answer: whether an application shows a "Think" button.</summary>
    public bool CanSwitchReasoning => SupportsReasoning && !AlwaysReasons;

    /// <summary>How sure that is.</summary>
    public ReasoningSource ReasoningSource { get; init; }

    /// <summary>
    /// How this server is told to reason or not (<see cref="OpenAICompatibleChatOptions.ReasoningSwitch"/>); null: the server was not recognized, or
    /// is Ollama, which has a field of its own.
    /// </summary>
    public ReasoningSwitchFormat? ReasoningSwitch { get; init; }

    internal ChatServerModel With(ReasoningKind kind, ReasoningSource source) => this with
    {
        SupportsReasoning = kind != ReasoningKind.None, AlwaysReasons = kind == ReasoningKind.Always, ReasoningSource = source,
    };

    /// <summary>Whether this counts more than what the application says: always from the server, from the name only when the application is silent.</summary>
    internal bool Replaces(ChatServerOptions options) => ReasoningSource switch
    {
        ReasoningSource.Server => true,
        ReasoningSource.ModelName => !options.SupportsReasoning && !options.AlwaysReasons,
        _ => false,
    };
}
