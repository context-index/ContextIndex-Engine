// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Chat.LlamaCpp;

/// <summary>
/// Whether a GGUF architecture (its header's <c>general.architecture</c>, also read before the download as
/// <c>HuggingFaceModelHit.Architecture</c> of <c>ContextIndex.Engine.Models</c> or <see cref="PartialGgufFacts.Architecture"/>) is one the pinned
/// llama.cpp build of this package is known to load. There is no way to ask llama.cpp itself without loading a file with it, and a file it does
/// not understand ends the whole process (<see cref="GgufHeader"/>); this is a list kept by hand instead, meant to warn before a long download, not
/// to gate it: <see cref="IsKnownSupported"/> false does not mean the model fails, only that it was not checked.
/// </summary>
public static class LlamaCppArchitectures
{
    /// <summary>
    /// The architecture strings known to load with the pinned build (<c>LLamaSharp</c>, see this package's own version), lower case. Update it
    /// together with that version, from its own list of architectures (llama.cpp's <c>LLM_ARCH_NAMES</c>), not by guessing from a model's name.
    /// </summary>
    public static IReadOnlySet<string> KnownSupported { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "llama", "qwen2", "qwen3", "gemma", "gemma2", "gemma3", "phi3", "mistral", "granite",
    };

    /// <summary>Whether <paramref name="architecture"/> is in <see cref="KnownSupported"/>. False: not known, not necessarily unsupported.</summary>
    public static bool IsKnownSupported(string? architecture) => architecture is { Length: > 0 } && KnownSupported.Contains(architecture);
}
