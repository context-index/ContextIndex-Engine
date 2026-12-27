// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Chat;

/// <summary>Whether and how a model reasons.</summary>
internal enum ReasoningKind
{
    /// <summary>It answers at once.</summary>
    None,

    /// <summary>It can do both, as the request says.</summary>
    Switchable,

    /// <summary>It always reasons.</summary>
    Always,
}

/// <summary>
/// Reads from a chat template whether its model reasons in a block between <c>&lt;think&gt;</c> and <c>&lt;/think&gt;</c>. This file is compiled
/// into every package with a chat model.
/// </summary>
internal static class ReasoningTemplate
{
    /// <summary>
    /// The variable with which the templates of Qwen 3, GLM 4.5, SmolLM 3, Nemotron 3 and other hybrid models are told whether to reason. The
    /// templates of models that always reason (DeepSeek-R1, QwQ, Qwen3 Thinking) do not know it.
    /// </summary>
    public const string SwitchVariable = "enable_thinking";

    private const string ReasoningEnd = "</think>";

    // Granite 3.3 reasons only when its system prompt asks for it, and then puts the answer into a block too: here it answers at once.
    private const string AnswerBlock = "<response></response>";

    public static ReasoningKind Read(string? template) =>
        template is null || !template.Contains(ReasoningEnd, StringComparison.Ordinal) || template.Contains(AnswerBlock, StringComparison.Ordinal)
            ? ReasoningKind.None
            : template.Contains(SwitchVariable, StringComparison.Ordinal) ? ReasoningKind.Switchable : ReasoningKind.Always;
}
