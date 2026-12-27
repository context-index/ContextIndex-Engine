// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Events;
using ContextIndex.Engine.Resources;

namespace ContextIndex.Engine.Tests;

/// <summary>One list of compute devices and the choice of one for a model, with made-up adapters.</summary>
public sealed class ComputePlacementTests
{
    private static readonly GpuAdapter Discrete = new("gpu-discrete", "Card") { Kind = GpuKind.Discrete, MemoryBytes = 1000 };
    private static readonly GpuAdapter Integrated = new("gpu-integrated", "Part of the processor")
    {
        Kind = GpuKind.Integrated, MemoryBytes = 10, SharedMemoryBytes = 2000,
    };

    private static readonly ComputeDevice[] Machine = [Device(Integrated), Device(Discrete)];

    [Fact]
    public void Lists_of_several_packages_become_one_with_every_card_once()
    {
        var merged = ComputePlacements.Merge(
            [Device(Integrated, "directml"), Device(Discrete with { MemoryBytes = 0 }, "directml")],
            [Device(Discrete, "vulkan"), new ComputeDevice(null, ["cpu"])]);
        Assert.Equal(["gpu-discrete", "gpu-integrated", "cpu"], merged.Select(device => device.Id));
        Assert.Equal(["directml", "vulkan"], merged[0].Backends);
        // What the first list did not know comes from the second.
        Assert.Equal(1000, merged[0].MemoryBytes);
        Assert.Equal(2010, merged[1].MemoryBytes);
        Assert.Equal(("cpu", "CPU", null), (merged[2].Id, merged[2].Name, merged[2].MemoryBytes));
    }

    [Fact]
    public void A_machine_without_a_card_has_the_processor()
    {
        Assert.Equal("cpu", Assert.Single(ComputePlacements.Merge()).Id);
        Assert.Equal("cpu", ComputePlacements.Place([], 1).Device.Id);
    }

    [Theory]
    [InlineData(1000, "gpu-discrete")]
    [InlineData(1001, "gpu-integrated")]
    [InlineData(2010, "gpu-integrated")]
    [InlineData(2011, "cpu")]
    public void The_best_card_the_model_fits_on_is_chosen(long bytes, string expected) =>
        Assert.Equal(expected, ComputePlacements.Place(Machine, bytes).Device.Id);

    [Fact]
    public void The_limits_of_the_application_count()
    {
        Assert.Equal("cpu", Chosen(new ResourceLimits { AllowGpu = false }));
        Assert.Equal("gpu-integrated", Chosen(new ResourceLimits { GpuId = "gpu-integrated" }));
        Assert.Equal("gpu-integrated", Chosen(new ResourceLimits { GpuLimits = [new GpuLimit("gpu-discrete", 40)] }));
        Assert.Equal("gpu-discrete", Chosen(new ResourceLimits { MaxGpuMemoryPercent = 50 }));
        Assert.Equal("cpu", Chosen(new ResourceLimits { MaxGpuMemoryPercent = 0 }));

        static string Chosen(ResourceLimits limits) => ComputePlacements.Place(Machine, 500, limits).Device.Id;
    }

    [Fact]
    public void What_resident_models_take_is_not_free_also_without_a_budget()
    {
        var budget = new GpuMemoryBudget();
        using var reservation = budget.Reserve(Discrete, ModelKind.Chat, "model", 600);
        var placement = ComputePlacements.Place(Machine, 500, budget: budget);
        Assert.Equal("gpu-integrated", placement.Device.Id);
        Assert.Equal((false, 400L), (placement.Devices[0].Fits, placement.Devices[0].AvailableBytes));
        budget.SetMaxBytes("gpu-integrated", 499);
        Assert.Equal("cpu", ComputePlacements.Place(Machine, 500, budget: budget).Device.Id);
    }

    [Fact]
    public void A_card_of_unknown_memory_is_not_chosen()
    {
        ComputeDevice[] unknown = [Device(new GpuAdapter("gpu-unknown", "Card"))];
        var placement = ComputePlacements.Place(unknown, 1);
        Assert.Equal("cpu", placement.Device.Id);
        Assert.Equal(((bool?)null, (long?)null), (placement.Devices[0].Fits, placement.Devices[0].AvailableBytes));
        // A budget can still rule it out.
        var budget = new GpuMemoryBudget();
        budget.SetMaxBytes("gpu-unknown", 5);
        Assert.False(ComputePlacements.Place(unknown, 6, budget: budget).Devices[0].Fits);
        Assert.Null(ComputePlacements.Place(unknown, 5, budget: budget).Devices[0].Fits);
    }

    private static ComputeDevice Device(GpuAdapter gpu, string backend = "vulkan") => new(gpu, [backend]);
}
