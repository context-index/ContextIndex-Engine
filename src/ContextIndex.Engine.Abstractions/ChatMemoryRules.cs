// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine;

/// <summary>What the engine counts as the memory of a graphics processor, the same in every package.</summary>
public static class ChatMemoryRules
{
    /// <summary>
    /// All the memory a graphics processor can use, in bytes: a discrete one its own (<see cref="GpuAdapter.MemoryBytes"/>), an integrated one
    /// its own part and the part of the computer's memory it may use (<see cref="GpuAdapter.SharedMemoryBytes"/>) together. It is not what is
    /// free now (<see cref="GpuAdapter.FreeMemoryBytes"/>). 0: not known, or <paramref name="gpu"/> is null.
    /// </summary>
    /// <param name="gpu">The graphics processor.</param>
    public static long MemoryOf(GpuAdapter? gpu)
    {
        if (gpu is null)
        {
            return 0;
        }
        var own = Math.Max(0, gpu.MemoryBytes);
        if (gpu.Kind != GpuKind.Integrated)
        {
            return own;
        }
        var shared = Math.Max(0, gpu.SharedMemoryBytes);
        return own > long.MaxValue - shared ? long.MaxValue : own + shared;
    }
}
