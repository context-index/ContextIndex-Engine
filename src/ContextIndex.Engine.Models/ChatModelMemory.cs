// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Resources;

namespace ContextIndex.Engine.Models;

/// <summary>
/// What a chat model needs in memory, from <see cref="ModelManifest.EstimateChatMemory"/>. An estimate that is rather too high, for advice before a
/// download; the installer never refuses a model because of it. It follows the same rules as the loader of
/// <c>ContextIndex.Engine.Chat.LlamaCpp</c>, which has the file and can be more exact. The numbers can improve in any version.
/// </summary>
/// <param name="WeightsBytes">The weights: all files but the projector.</param>
/// <param name="CacheBytes">
/// The keys and values of all answers at once, each with its whole context window: of as many sequences as
/// <see cref="ModelManifest.EstimateChatMemory"/> was asked for, by default one.
/// </param>
/// <param name="OverheadBytes">The buffers to compute in, and what the driver takes.</param>
/// <param name="ProjectorBytes">The image projector; 0: none. It is loaded by the first image.</param>
public sealed record ChatModelMemory(long WeightsBytes, long CacheBytes, long OverheadBytes, long ProjectorBytes)
{
    /// <summary>
    /// The catalog did not say everything about the model, so assumed values stand for the missing facts
    /// (<see cref="ModelManifest.EstimateChatMemory"/>). The estimate is then much rougher, and usually higher.
    /// </summary>
    public bool UsesAssumedValues { get; init; }

    /// <summary>Everything together. For a model on the processor, compare it with the free memory of the computer.</summary>
    public long TotalBytes => Limited((Int128)WeightsBytes + CacheBytes + OverheadBytes + ProjectorBytes);

    /// <summary>
    /// Whether the whole model fits on a graphics processor. False does not mean that it cannot run: with a limit in percent, the loader puts as many
    /// layers there as fit and the others on the processor.
    /// </summary>
    /// <param name="gpu">
    /// The graphics processor, for example from <c>LlamaCppGpus.List</c>. All its memory counts (<see cref="ChatMemoryRules.MemoryOf"/>), not what is free
    /// now; to ask about <see cref="GpuAdapter.FreeMemoryBytes"/>, pass a copy with that number.
    /// </param>
    /// <param name="limits">The limits the model will run with (<see cref="WorkKind.Chat"/>); null: none.</param>
    /// <returns>Null: the memory of the graphics processor is not known.</returns>
    public bool? FitsOn(GpuAdapter gpu, ResourceLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(gpu);
        limits ??= ResourceLimits.None;
        var percent = limits.GetMaxGpuMemoryPercent(gpu.Id);
        if (!limits.AllowGpu || percent == 0 || (limits.GpuId is { } only && only != gpu.Id))
        {
            return false;
        }
        return ChatMemoryRules.MemoryOf(gpu) > 0 ? TotalBytes <= ChatMemoryEstimate.ShareOf(gpu, percent) : null;
    }

    internal static long Limited(Int128 bytes) => (long)Int128.Min(long.MaxValue, bytes);
}
