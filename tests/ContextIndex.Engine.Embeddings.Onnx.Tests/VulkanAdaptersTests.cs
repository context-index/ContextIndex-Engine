// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Hardware;

namespace ContextIndex.Engine.Embeddings.Onnx.Tests;

/// <summary>
/// <see cref="VulkanAdapters.List"/> against the real Vulkan loader of the machine the tests run on: it never throws, whatever it finds, and
/// what it finds is internally consistent (a name, a plausible memory size, a stable id).
/// </summary>
public sealed class VulkanAdaptersTests
{
    [Fact]
    public void It_never_throws_whether_or_not_a_usable_loader_is_there()
    {
        var found = VulkanAdapters.List();

        Assert.All(found, gpu =>
        {
            Assert.False(string.IsNullOrWhiteSpace(gpu.Adapter.Id));
            Assert.False(string.IsNullOrWhiteSpace(gpu.Adapter.Name));
            Assert.True(gpu.Adapter.Kind is GpuKind.Discrete or GpuKind.Integrated);
            Assert.True(gpu.Adapter.MemoryBytes >= 0);
            Assert.True(gpu.Adapter.SharedMemoryBytes >= 0);
        });
    }

    [Fact]
    public void Reading_it_twice_finds_the_same_cards_under_the_same_ids()
    {
        var first = VulkanAdapters.List();
        var second = VulkanAdapters.List();

        Assert.Equal(first.Select(gpu => gpu.Adapter.Id), second.Select(gpu => gpu.Adapter.Id));
    }
}
