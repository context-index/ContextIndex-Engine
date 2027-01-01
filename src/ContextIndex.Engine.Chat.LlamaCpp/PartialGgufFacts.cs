// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Chat.LlamaCpp;

/// <summary>
/// What a GGUF file's header says about its architecture, read from its first bytes alone, before the file is downloaded (for example with a
/// byte-range request). The fields are those of the engine's own estimate of memory (<c>ChatModelFacts</c> of <c>ContextIndex.Engine.Models</c>);
/// null: the header does not say.
/// </summary>
/// <param name="Architecture">The first part of the names of the model's own header values, for example <c>qwen3</c>. Never null, but can be empty.</param>
/// <param name="ContextTokens">The largest context window the model was trained for.</param>
/// <param name="Layers">The layers without the output, which llama.cpp counts as one more.</param>
/// <param name="KeyValueHeads">The heads for keys and values of one layer.</param>
/// <param name="HeadSize">The size of one head.</param>
/// <param name="AttentionHeads">The attention heads of one layer.</param>
/// <param name="EmbeddingLength">The numbers that stand for one token between the layers.</param>
/// <param name="VocabularyTokens">The tokens of the vocabulary.</param>
public sealed record PartialGgufFacts(
    string Architecture, int? ContextTokens, int? Layers, int? KeyValueHeads, int? HeadSize, int? AttentionHeads, int? EmbeddingLength,
    int? VocabularyTokens)
{
    /// <summary>
    /// Reads the facts from the first <paramref name="head"/> bytes of a GGUF file alone. The tensors, which can lie anywhere after the header
    /// and are themselves the bulk of the file, are never read: nothing here needs them.
    /// </summary>
    /// <param name="head">The first bytes of the file, from a byte-range request or a local read.</param>
    /// <param name="length">The whole file's length, read separately (for example with a HEAD request), so that a header which reaches beyond
    /// <paramref name="head"/> is told apart from one that is simply short.</param>
    /// <returns>
    /// The facts, or null when <paramref name="head"/> does not reach far enough into the file to have read every value: a longer
    /// <paramref name="head"/> may still succeed.
    /// </returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="length"/> is negative, or shorter than <paramref name="head"/>.</exception>
    /// <exception cref="ChatFailureException"><paramref name="head"/> is the whole file (<paramref name="head"/>.Length equals
    /// <paramref name="length"/>) and it is no GGUF file.</exception>
    public static PartialGgufFacts? Read(ReadOnlyMemory<byte> head, long length)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        ArgumentOutOfRangeException.ThrowIfGreaterThan((long)head.Length, length);
        using var stream = new HeadStream(head, length);
        try
        {
            var sizes = GgufHeader.ReadSizes(stream);
            return new PartialGgufFacts(
                sizes.Architecture,
                Number(sizes, "context_length"),
                Number(sizes, "block_count"),
                Number(sizes, "attention.head_count_kv") ?? Number(sizes, "attention.head_count"),
                Number(sizes, "attention.key_length"),
                Number(sizes, "attention.head_count"),
                Number(sizes, "embedding_length"),
                sizes.Tokens is > 0 and <= int.MaxValue ? (int)sizes.Tokens : null);
        }
        catch (ChatFailureException) when (head.Length < length)
        {
            // The header reaches beyond what was read; a longer head could still succeed.
            return null;
        }
    }

    private static int? Number(GgufSizes sizes, string name) =>
        sizes.Numbers.TryGetValue(sizes.Architecture + "." + name, out var number) && number is > 0 and <= int.MaxValue ? (int)number : null;

    /// <summary>A read-only stream over <paramref name="bytes"/> that reports <paramref name="length"/> as its length, even when it is longer.</summary>
    private sealed class HeadStream(ReadOnlyMemory<byte> bytes, long length) : MemoryStream(bytes.ToArray(), writable: false)
    {
        public override long Length => length;
    }
}
