// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Chat;

/// <summary>
/// The size of a prompt: the first one of a turn (<see cref="ChatOrchestrator.MeasurePromptAsync"/>) or one of <see cref="ChatPromptBuilder"/>. The engine counts the parts of the prompt with
/// <see cref="IChatModel.CountTokens"/> and adds what <see cref="ChatModelInfo"/> states for messages, tools and images: this is the number the
/// token budget works with. The model can count a few tokens less for the whole; <see cref="ChatModelUsage"/> has its exact number.
/// </summary>
/// <param name="Tokens">The tokens of the prompt.</param>
/// <param name="MaxTokens">The room for the prompt: the context window without <see cref="ChatLimits.MaxOutputTokens"/>.</param>
public sealed record ChatPromptSize(int Tokens, int MaxTokens)
{
    /// <summary>The passages in the prompt.</summary>
    public IReadOnlyList<ChatSource> Sources { get; init; } = [];

    /// <summary>Found passages that do not fit into the prompt.</summary>
    public int OmittedSources { get; init; }

    /// <summary>The application's sources in the prompt.</summary>
    public IReadOnlyList<ChatApplicationSource> ApplicationSources { get; init; } = [];

    /// <summary>The application's sources that do not fit into the prompt.</summary>
    public int OmittedApplicationSources { get; init; }

    /// <summary>Loaded earlier turns that do not fit into the prompt.</summary>
    public int OmittedTurns { get; init; }
}
