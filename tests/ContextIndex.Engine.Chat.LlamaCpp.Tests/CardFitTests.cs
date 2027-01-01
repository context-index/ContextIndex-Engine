// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Hardware;

namespace ContextIndex.Engine.Chat.LlamaCpp.Tests;

/// <summary>Which card holds something of a given size, with made-up device lists.</summary>
public sealed class CardFitTests : IDisposable
{
    private const long GiB = 1L << 30;

    private static readonly LlamaDevice Cpu = new("CPU", "Some processor", LlamaDeviceKind.Processor, null, 0);
    private static readonly LlamaDevice Inside = new("Vulkan0", "Chip", LlamaDeviceKind.IntegratedGpu, "0000:65:00.0", 17 * GiB) { FreeMemoryBytes = 12 * GiB };
    private static readonly LlamaDevice Card = new("Vulkan1", "Card", LlamaDeviceKind.Gpu, "0000:64:00.0", 8 * GiB) { FreeMemoryBytes = 7 * GiB };

    /// <summary>The integrated one reports more memory than the card: 2 GiB of its own and 16 GiB of the computer.</summary>
    private static readonly GpuAdapter[] Hardware =
    [
        new("", "Chip") { VendorId = 0x1002, DeviceId = 0x150E, PciAddress = "0000:65:00.0", MemoryBytes = 2 * GiB, SharedMemoryBytes = 16 * GiB },
        new("", "Card") { VendorId = 0x10DE, DeviceId = 0x2C59, PciAddress = "0000:64:00.0" },
    ];

    private readonly string _folder = Directory.CreateTempSubdirectory("ci-engine-fit-").FullName;

    public void Dispose() => Directory.Delete(_folder, true);

    private static LlamaCppGpuChoice? Choose(long bytes, LlamaCppGpuGuard? guard = null, params LlamaDevice[] devices) =>
        LlamaCppGpus.Choose(bytes, devices.Length == 0 ? [Inside, Card, Cpu] : devices, Hardware, guard: guard);

    [Fact]
    public void A_discrete_card_is_taken_before_an_integrated_one_that_reports_more_memory()
    {
        var choice = Assert.IsType<LlamaCppGpuChoice>(Choose(4 * GiB));
        Assert.Equal(("Card", GpuKind.Discrete, "Vulkan1", 7 * GiB), (choice.Gpu.Name, choice.Gpu.Kind, choice.DeviceName, choice.FreeMemoryBytes));
        Assert.Equal(choice.FreeMemoryBytes, choice.Gpu.FreeMemoryBytes);
    }

    [Fact]
    public void An_integrated_card_holds_its_own_part_and_its_shared_part_together()
    {
        try
        {
            // Enough that it does not itself cap what the integrated card's free memory below is asserted to be.
            SystemMemory.Override = 64 * GiB;
            // More than the shared part alone, and more than the discrete card has.
            var choice = Assert.IsType<LlamaCppGpuChoice>(Choose(18 * GiB));
            Assert.Equal(("Chip", "Vulkan0", 12 * GiB), (choice.Gpu.Name, choice.DeviceName, choice.FreeMemoryBytes));
            Assert.Null(Choose((18 * GiB) + 1));
        }
        finally
        {
            SystemMemory.Override = null;
        }
    }

    /// <summary>
    /// A consumer that asks <see cref="LlamaCppGpus.Choose"/> what is free, to decide before a load of its own, sees the same cap an actual
    /// load would hit (<see cref="LlamaCppGpus.UsableFreeMemory"/>): an integrated card's free memory is already kept within what is free of
    /// the computer, not only inside the model-load path.
    /// </summary>
    [Fact]
    public void An_integrated_cards_free_memory_in_the_choice_is_kept_within_the_computers_own()
    {
        try
        {
            SystemMemory.Override = 5 * GiB;
            var choice = Assert.IsType<LlamaCppGpuChoice>(Choose(18 * GiB));
            Assert.Equal(("Chip", 5 * GiB), (choice.Gpu.Name, choice.FreeMemoryBytes));
            // The raw, uncapped value llama.cpp reported stays on the adapter itself.
            Assert.Equal(12 * GiB, choice.Gpu.FreeMemoryBytes);
        }
        finally
        {
            SystemMemory.Override = null;
        }
    }

    /// <summary>A discrete card has memory of its own: the choice is not capped by what is free of the computer.</summary>
    [Fact]
    public void A_discrete_cards_free_memory_in_the_choice_is_not_capped_by_the_computers_memory()
    {
        try
        {
            SystemMemory.Override = 1;
            var choice = Assert.IsType<LlamaCppGpuChoice>(Choose(4 * GiB));
            Assert.Equal(("Card", 7 * GiB), (choice.Gpu.Name, choice.FreeMemoryBytes));
        }
        finally
        {
            SystemMemory.Override = null;
        }
    }

    [Fact]
    public void What_is_free_now_does_not_change_the_card_and_is_null_when_not_known()
    {
        var full = Choose(4 * GiB, null, Inside, Card with { FreeMemoryBytes = 1 });
        Assert.Equal(("Card", 1L), (full?.Gpu.Name, full?.FreeMemoryBytes));
        var silent = Choose(4 * GiB, null, Card with { FreeMemoryBytes = 0 });
        Assert.Equal(("Card", null), (silent?.Gpu.Name, silent?.FreeMemoryBytes));
    }

    [Fact]
    public void Without_a_graphics_processor_or_with_unknown_memory_there_is_none()
    {
        Assert.Null(Choose(1, null, Cpu));
        Assert.Null(Choose(1, null, Card with { MemoryBytes = 0 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => LlamaCppGpus.Choose(0));
    }

    /// <summary>The scenario of the request: two parts of an application that do not know of each other take the same card.</summary>
    [Fact]
    public async Task A_reader_and_a_tutor_take_the_same_card_without_a_choice_of_their_own()
    {
        var tutor = Assert.IsType<LlamaCppGpuChoice>(Choose(5 * GiB, new LlamaCppGpuGuard(_folder)));
        // The tutor's model is loaded: most of the card is taken when the reader asks, for another size.
        var reader = Assert.IsType<LlamaCppGpuChoice>(
            Choose(3 * GiB, new LlamaCppGpuGuard(_folder), Inside, Card with { FreeMemoryBytes = 2 * GiB }, Cpu));
        Assert.Equal((tutor.Gpu.Id, tutor.DeviceName), (reader.Gpu.Id, reader.DeviceName));

        // The tutor opens its model on it; the model takes no other one.
        var backend = new FakeBackend { Layers = 25, Gpus = [.. LlamaCppGpus.List([Inside, Card, Cpu], Hardware).Select(gpu => gpu.Adapter)] };
        await using var model = await backend.OpenAsync(Model.Options with { GpuLayers = LlamaCppModelOptions.AllGpuLayers, GpuId = tutor.Gpu.Id });
        await model.AskAsync();
        Assert.Equal([reader.Gpu.Id], backend.Targets);

        // After a start that failed on it, both take the other one.
        new LlamaCppGpuGuard(_folder).Begin(tutor.Gpu.Id).Aborted();
        Assert.Equal("Chip", Choose(5 * GiB, new LlamaCppGpuGuard(_folder))?.Gpu.Name);
        Assert.Equal("Chip", Choose(3 * GiB, new LlamaCppGpuGuard(_folder))?.Gpu.Name);
    }

    [Theory]
    [InlineData(GpuKind.Discrete, 8, 16, 8)]
    [InlineData(GpuKind.Unknown, 8, 16, 8)]
    [InlineData(GpuKind.Integrated, 2, 16, 18)]
    [InlineData(GpuKind.Integrated, 0, 16, 16)]
    [InlineData(GpuKind.Integrated, 2, 0, 2)]
    public void The_memory_of_a_card(GpuKind kind, long own, long shared, long expected) =>
        Assert.Equal(expected, ChatMemoryRules.MemoryOf(new GpuAdapter("gpu-1", "A") { Kind = kind, MemoryBytes = own, SharedMemoryBytes = shared }));

    [Fact]
    public void The_memory_of_no_card_is_0_and_a_huge_one_does_not_overflow()
    {
        Assert.Equal(0, ChatMemoryRules.MemoryOf(null));
        var huge = new GpuAdapter("gpu-1", "A") { Kind = GpuKind.Integrated, MemoryBytes = long.MaxValue, SharedMemoryBytes = 1 };
        Assert.Equal(long.MaxValue, ChatMemoryRules.MemoryOf(huge));
    }
}
