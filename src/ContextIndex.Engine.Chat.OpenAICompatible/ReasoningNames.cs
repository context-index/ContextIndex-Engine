// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Chat.OpenAICompatible;

/// <summary>
/// Whether a model can think, by its name, for servers that do not say it. Only families whose names are clear are known; for any other name the
/// answer is null, because a button that does nothing is worse than none.
/// </summary>
internal static class ReasoningNames
{
    private static readonly string[] Always = ["deepseek-r1", "r1-distill", "qwq", "gpt-oss", "magistral"];

    private static readonly string[] Switchable = ["qwen3", "glm-4.5", "glm-4.6", "glm-4.7", "smollm3"];

    // Relatives of these families that answer at once or are no chat models. The hybrid models of Qwen 3 have no "instruct" in their names.
    private static readonly string[] Never = ["instruct", "coder", "embed", "rerank", "guard", "asr", "tts"];

    public static ReasoningKind? Read(string name)
    {
        var value = name.Replace('_', '-');
        if (Has(value, Always))
        {
            return ReasoningKind.Always;
        }
        if (!Has(value, Switchable))
        {
            return null;
        }
        return Has(value, "thinking") ? ReasoningKind.Always : Has(value, Never) ? ReasoningKind.None : ReasoningKind.Switchable;
    }

    private static bool Has(string value, params string[] parts) => parts.Any(part => value.Contains(part, StringComparison.OrdinalIgnoreCase));
}
