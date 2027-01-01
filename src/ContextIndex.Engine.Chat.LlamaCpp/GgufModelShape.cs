// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Chat.LlamaCpp;

/// <summary>
/// What a GGUF file's header states about its shape, read from the header alone: the file is not loaded, and none of its weights are read.
/// A value is null when the header does not state it.
/// </summary>
/// <param name="Architecture">The first part of the names of its own metadata values, for example <c>qwen3</c> or <c>clip</c>.</param>
/// <param name="Layers">The transformer layers (<c>{Architecture}.block_count</c>).</param>
/// <param name="Heads">The attention heads (<c>{Architecture}.attention.head_count</c>).</param>
/// <param name="ContextTokens">The context window it was trained with (<c>{Architecture}.context_length</c>).</param>
public sealed record GgufModelShape(string Architecture, long? Layers, long? Heads, long? ContextTokens)
{
    /// <summary>Reads the shape from the header of a GGUF file, without opening it as a model.</summary>
    /// <param name="path">The file.</param>
    /// <exception cref="ChatFailureException">The content is no GGUF file.</exception>
    public static GgufModelShape Read(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 64 * 1024);
        return Read(stream);
    }

    internal static GgufModelShape Read(Stream stream)
    {
        var sizes = GgufHeader.ReadSizes(stream);
        return new GgufModelShape(sizes.Architecture, Number("block_count"), Number("attention.head_count"), Number("context_length"));

        long? Number(string name) => sizes.Numbers.TryGetValue(sizes.Architecture + "." + name, out var number) ? number : null;
    }
}
