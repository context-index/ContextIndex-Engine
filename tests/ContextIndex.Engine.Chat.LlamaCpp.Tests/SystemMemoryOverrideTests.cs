// Copyright (c) 2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Hardware;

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
}
