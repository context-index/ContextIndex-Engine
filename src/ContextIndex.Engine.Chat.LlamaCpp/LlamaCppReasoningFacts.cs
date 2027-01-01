// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Chat.LlamaCpp;

/// <summary>
/// Whether a GGUF file's model reasons before it answers (<see cref="ChatModelInfo.SupportsReasoning"/>, <see cref="ChatModelInfo.AlwaysReasons"/>),
/// read from its chat template alone: no native runtime is loaded and no weights are read.
/// </summary>
/// <param name="SupportsReasoning">The model was trained to reason ("think") before it answers.</param>
/// <param name="AlwaysReasons">A model with <see cref="SupportsReasoning"/> true that was trained to reason before every answer.</param>
public sealed record LlamaCppReasoningFacts(bool SupportsReasoning, bool AlwaysReasons)
{
    /// <summary>Reads the facts from the file at <paramref name="path"/>. Null: the file could not be read as a GGUF file.</summary>
    public static LlamaCppReasoningFacts? Read(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 64 * 1024);
            var reasoning = ReasoningTemplate.Read(GgufHeader.ReadChatTemplate(stream));
            return new LlamaCppReasoningFacts(reasoning != ReasoningKind.None, reasoning == ReasoningKind.Always);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ChatFailureException)
        {
            return null;
        }
    }
}
