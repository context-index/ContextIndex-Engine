// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine;

/// <summary>
/// What a local chat model needs beside its weights, as an estimate that is rather too high. Compiled into the package that knows a model before its
/// download and into the one that loads it, so that both say the same. The numbers were measured: docs/MEASUREMENTS.md, "Share of a GPU".
/// </summary>
internal static class ChatMemoryRules
{
    /// <summary>The prompt is read in parts of this size.</summary>
    public const int BatchTokens = 512;

    /// <summary>For the driver and what llama.cpp needs beside its large buffers: up to 260 MiB with CUDA, 50 MiB with Vulkan.</summary>
    public const long RuntimeBytes = 300L << 20;

    /// <summary>For a model whose catalog entry does not name its vocabulary: the size of the largest usual ones (Gemma 3).</summary>
    public const long AssumedVocabularyTokens = 262_144;

    /// <summary>For a model whose catalog entry does not name its attention heads: those of the usual models up to 8 billion parameters, or more.</summary>
    public const long AssumedAttentionHeads = 40;

    /// <summary>For a model whose catalog entry does not name its embedding length.</summary>
    public const long AssumedEmbeddingLength = 8192;

    /// <summary>
    /// The keys and values of one token for a model whose layers or heads are not known: 160 KiB, more than the usual models up to 14 billion
    /// parameters take, and for a larger file a 65,536th of its weights (a context of 8,192 tokens then takes an eighth of the weights).
    /// </summary>
    public static long AssumedCacheBytesPerToken(long weightsBytes) => Math.Max(160L << 10, weightsBytes >> 16);

    /// <summary>The tokens a context has room for: llama.cpp makes it a multiple of 256.</summary>
    public static long Cells(long contextTokens) => (contextTokens + 255) / 256 * 256;

    /// <summary>
    /// The buffers to compute in: the largest results of a batch in 32-bit numbers. That is a number per token of the vocabulary, or the attention where
    /// it is not computed in parts. llama.cpp decides that when it makes the context (flash attention), so the larger one counts.
    /// </summary>
    public static Int128 ComputeBytes(long cells, long vocabulary, long heads, long width, int answers) =>
        (Int128)(BatchTokens * sizeof(float)) * (Int128.Max(vocabulary, (Int128)cells * heads) + ((Int128)8 * width)) * answers;

    /// <summary>All the memory a graphics processor has, or can use when it works in that of the computer; 0: not known.</summary>
    public static long MemoryOf(GpuAdapter? gpu) =>
        gpu is null ? 0 : gpu.Kind == GpuKind.Integrated && gpu.SharedMemoryBytes > 0 ? gpu.SharedMemoryBytes : gpu.MemoryBytes;

    /// <summary>The part of that memory a limit in percent leaves.</summary>
    public static long ShareOf(GpuAdapter? gpu, int percent) => MemoryOf(gpu) / 100 * percent;
}
