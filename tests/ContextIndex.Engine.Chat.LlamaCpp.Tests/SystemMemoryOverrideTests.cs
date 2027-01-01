// Copyright (c) 2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Hardware;
using ContextIndex.Engine.Testing;

namespace ContextIndex.Engine.Chat.LlamaCpp.Tests;

/// <summary>
/// <see cref="SystemMemory.Override"/> is a test-only seam read by the chat model's out-of-memory checks. xUnit runs different test classes in
/// parallel by default, so a plain shared static would let one test's override leak into another test's concurrently running call chain -
/// exactly what made unrelated CPU-load tests (<c>TestRuntimeTests</c>, <c>GpuGuardTests</c>, <c>PoolFollowUpTests</c>) throw
/// <see cref="EngineMessageCodes.ChatModelOutOfMemory"/> while <see cref="GpuFallbackTests"/> had the override set to a tiny value on another
/// thread.
/// </summary>
public sealed class SystemMemoryOverrideTests
{
    [Fact]
    public async Task An_override_set_by_one_call_chain_is_invisible_to_a_concurrent_one()
    {
        using var overrideSet = new SemaphoreSlim(0);
        using var checkedIt = new SemaphoreSlim(0);

        var withOverride = Task.Run(async () =>
        {
            SystemMemory.Override = 1;
            overrideSet.Release();
            await checkedIt.WaitAsync();
            SystemMemory.Override = null;
        });

        var withoutOverride = Task.Run(async () =>
        {
            await overrideSet.WaitAsync();
            var free = SystemMemory.FreeBytes();
            checkedIt.Release();
            return free;
        });

        await Task.WhenAll(withOverride, withoutOverride);
        Assert.NotEqual(1, await withoutOverride);
    }

    /// <summary>
    /// The out-of-memory check the test runtime's own load used to trip was never about a leaked override: the test runtime's estimate of a
    /// model's size is real (it is not zero), and on a crowded CI runner the computer's own real free memory can genuinely dip below it for a
    /// moment, even with no override anywhere. A real, absurdly low override proves the same thing, deterministically: the test runtime's own
    /// load (a CPU-only target, no graphics processor, no pool) must not hold its made-up estimate against the computer's real free memory at
    /// all, leaked or not.
    /// </summary>
    [Fact]
    public async Task A_made_up_backends_load_ignores_the_computers_real_free_memory()
    {
        SystemMemory.Override = 1;
        try
        {
            await using var model = await new LlamaCppTestRuntime().OpenAsync(new LlamaCppModelOptions("none.gguf"));
            await model.AskAsync();
        }
        finally
        {
            SystemMemory.Override = null;
        }
    }
}
