// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Runtime.InteropServices;
using ContextIndex.Engine.Hardware;

namespace ContextIndex.Engine.Chat.LlamaCpp.Tests;

/// <summary>The graphics processors of llama.cpp and their ids, with made-up device lists.</summary>
public sealed class GpuTests
{
    private static readonly GpuAdapter[] Hardware =
    [
        new("", "NVIDIA card") { VendorId = 0x10DE, DeviceId = 0x2C59, SubsystemId = 0x39C81043, PciAddress = "0000:64:00.0", DriverVersion = "32.0.0.1" },
        new("", "AMD card") { VendorId = 0x1002, DeviceId = 0x150E, SubsystemId = 0x39C81043, PciAddress = "0000:65:00.0" },
    ];

    private static readonly LlamaDevice Cpu = new("CPU", "Some processor", LlamaDeviceKind.Processor, null, 0);
    private static readonly LlamaDevice Nvidia = new("Vulkan0", "NVIDIA card (Vulkan)", LlamaDeviceKind.Gpu, "0000:64:00.0", 16);
    private static readonly LlamaDevice Amd = new("Vulkan1", "AMD card (Vulkan)", LlamaDeviceKind.IntegratedGpu, "0000:65:00.0", 32);

    [Fact]
    public void A_card_has_the_id_it_has_for_other_packages()
    {
        var expected = GpuIdentity.WithIds(Hardware.Select((adapter, index) => new DetectedGpu(adapter, index))).Select(gpu => gpu.Adapter.Id);
        var adapters = LlamaCppGpus.List([Nvidia, Amd, Cpu], Hardware).Select(gpu => gpu.Adapter).ToList();
        Assert.Equal(expected, adapters.Select(adapter => adapter.Id));
        Assert.Equal((0x10DEu, "32.0.0.1", 16L), (adapters[0].VendorId, adapters[0].DriverVersion, adapters[0].MemoryBytes));
    }

    [Fact]
    public void The_values_only_the_system_knows_are_passed_on()
    {
        GpuAdapter[] hardware = [Hardware[0] with { AdapterLuid = 0x1_0000_0002, SharedMemoryBytes = 8 }, Hardware[1]];
        var adapters = LlamaCppGpus.List([Nvidia, Amd, Cpu], hardware).Select(gpu => gpu.Adapter).ToList();
        Assert.Equal((0x1_0000_0002L, 8L), (adapters[0].AdapterLuid, adapters[0].SharedMemoryBytes));
        Assert.Null(adapters[1].AdapterLuid);
        Assert.Equal(LlamaCppGpus.List([Nvidia], Hardware)[0].Adapter.Id, adapters[0].Id);
    }

    /// <summary>llama.cpp reports the memory of the computer as if it belonged to an integrated GPU.</summary>
    [Fact]
    public void An_integrated_card_does_not_claim_the_memory_of_the_computer_as_its_own()
    {
        GpuAdapter[] hardware = [Hardware[0] with { SharedMemoryBytes = 8 }, Hardware[1] with { MemoryBytes = 2, SharedMemoryBytes = 8 }];
        var known = LlamaCppGpus.List([Nvidia, Amd, Cpu], hardware).Select(gpu => gpu.Adapter).ToList();
        Assert.Equal((GpuKind.Discrete, 16L, 8L), (known[0].Kind, known[0].MemoryBytes, known[0].SharedMemoryBytes));
        Assert.Equal((GpuKind.Integrated, 2L, 8L), (known[1].Kind, known[1].MemoryBytes, known[1].SharedMemoryBytes));
        // When the system says nothing, what llama.cpp can use is shared memory and the own part is not known.
        var unknown = LlamaCppGpus.List([Amd], [])[0].Adapter;
        Assert.Equal((GpuKind.Integrated, 0L, 32L), (unknown.Kind, unknown.MemoryBytes, unknown.SharedMemoryBytes));
    }

    /// <summary>Metal says "GPU" for the chips of Apple and for the card of an Intel Mac; only the computer tells them apart.</summary>
    [Fact]
    public void A_chip_of_Apple_shares_the_memory_of_the_computer_and_keeps_its_id()
    {
        LlamaDevice metal = new("MTL0", "Apple M4", LlamaDeviceKind.Gpu, null, 16);
        var chip = LlamaCppGpus.List([metal, Cpu], [], appleSilicon: true)[0].Adapter;
        Assert.Equal((GpuKind.Integrated, 0L, 16L), (chip.Kind, chip.MemoryBytes, chip.SharedMemoryBytes));
        var card = LlamaCppGpus.List([metal, Cpu], [], appleSilicon: false)[0].Adapter;
        Assert.Equal((GpuKind.Discrete, 16L, 0L), (card.Kind, card.MemoryBytes, card.SharedMemoryBytes));
        Assert.Equal(card.Id, chip.Id);
    }

    [Fact]
    public void Compute_devices_say_their_backend_and_have_the_ids_of_the_adapters()
    {
        var listed = LlamaCppGpus.ComputeDevices([Cpu, Amd with { Name = "MTL1" }, Nvidia], Hardware);
        var discrete = LlamaCppGpus.List([Nvidia], Hardware)[0].Adapter.Id;
        var integrated = LlamaCppGpus.List([Amd], Hardware)[0].Adapter.Id;
        // The discrete card first, the processor last.
        Assert.Equal([discrete, integrated, "cpu"], listed.Select(device => device.Id));
        Assert.Equal(["vulkan", "metal", "cpu"], listed.SelectMany(device => device.Backends));
    }

    [Theory]
    [InlineData("load_tensors:      Vulkan0 model buffer size =   373.50 MiB\n", 391643136L)]
    [InlineData("load_tensors: Vulkan0_Mapped model buffer size =     1.00 MiB", 1048576L)]
    [InlineData("load_tensors:  Vulkan_Host model buffer size =   373.50 MiB", null)]
    [InlineData("load_tensors:     Vulkan01 model buffer size =   373.50 MiB", null)]
    [InlineData("load_tensors:   CPU_Mapped model buffer size =   373.50 MiB", null)]
    [InlineData("load_tensors:      Vulkan0 model buffer size =   many MiB", null)]
    [InlineData("llama_context:      Vulkan0 compute buffer size =   373.50 MiB", null)]
    [InlineData("", null)]
    public void The_memory_of_the_weights_is_read_from_the_native_log(string line, long? expected) =>
        Assert.Equal(expected, LlamaNative.ModelBufferBytes(line, "Vulkan0"));

    [Fact]
    public void An_id_leads_to_the_device_at_its_current_place()
    {
        var id = LlamaCppGpus.List([Nvidia, Amd, Cpu], Hardware)[0].Adapter.Id;
        LlamaDevice[] reordered = [Cpu, Amd with { Name = "Vulkan0" }, Nvidia with { Name = "Vulkan1" }];
        Assert.Equal("Vulkan1", LlamaCppGpus.DeviceName(reordered, Hardware, id));
        Assert.Null(LlamaCppGpus.DeviceName([Cpu, Amd], Hardware, id));
    }

    /// <summary>Measured: the Vulkan driver of an integrated AMD card does not report its address.</summary>
    [Fact]
    public void A_card_without_an_address_is_found_by_its_name_when_the_name_is_clear()
    {
        var expected = LlamaCppGpus.List([Nvidia, Amd], Hardware)[1].Adapter;
        var silent = Amd with { PciAddress = null, Description = "AMD card" };
        Assert.Equal(expected with { Name = "AMD card" }, LlamaCppGpus.List([Nvidia, silent], Hardware)[1].Adapter);

        // Two cards of that name: which one it is would be a guess.
        GpuAdapter[] twins = [.. Hardware, Hardware[1] with { PciAddress = "0000:66:00.0" }];
        Assert.Null(LlamaCppGpus.List([Nvidia, silent], twins)[1].Adapter.PciAddress);
        // The address of the other one is known, so only one is left.
        Assert.Equal(expected.Id, LlamaCppGpus.List([Amd with { PciAddress = "0000:66:00.0" }, silent], twins)[1].Adapter.Id);
    }

    [Fact]
    public void A_card_that_two_backends_offer_is_listed_once() =>
        Assert.Single(LlamaCppGpus.List([Nvidia with { Name = "CUDA0" }, Nvidia], Hardware));

    [Fact]
    public void Devices_the_system_says_nothing_about_still_get_different_ids()
    {
        LlamaDevice metal = new("MTL0", "Apple M4", LlamaDeviceKind.Gpu, null, 16);
        var ids = LlamaCppGpus.List([metal, metal with { Name = "MTL1" }, Nvidia], []).Select(gpu => gpu.Adapter.Id).ToList();
        Assert.Equal(3, ids.Distinct().Count());
    }

    /// <summary>The properties are read from the native library by the layout of the pinned llama.cpp version.</summary>
    [Fact]
    public void The_devices_of_the_native_library_can_be_read()
    {
        LlamaNative.EnsureLoaded(gpu: true, configure: true);
        var devices = LlamaNative.Devices();
        Assert.Contains(devices, device => device is { Name: "CPU", Kind: LlamaDeviceKind.Processor, MemoryBytes: > 0 });
        Assert.All(devices, device => Assert.True(Enum.IsDefined(device.Kind)));
        Assert.All(LlamaCppGpus.List(), adapter => Assert.Matches("^gpu-[0-9a-f]{20}$", adapter.Id));
        if (OperatingSystem.IsMacOS() && RuntimeInformation.ProcessArchitecture == Architecture.Arm64)
        {
            Assert.All(LlamaCppGpus.List(), adapter => Assert.Equal((GpuKind.Integrated, 0L), (adapter.Kind, adapter.MemoryBytes)));
        }
    }

    [Fact]
    public void The_installed_cards_have_the_ids_they_have_after_the_library_is_loaded()
    {
        var installed = LlamaCppGpus.ListInstalled();
        Assert.All(installed, adapter => Assert.Matches("^gpu-[0-9a-f]{20}$", adapter.Id));
        Assert.Equal(installed.Count, installed.Select(adapter => adapter.Id).Distinct().Count());
        // A card without a PCI address and with two names can have two ids; none of the test machines has one.
        Assert.All(LlamaCppGpus.List().Where(adapter => adapter.PciAddress is not null), adapter => Assert.Contains(installed, other => other.Id == adapter.Id));
    }

    [Fact]
    public void The_cards_of_a_PCI_bus_are_listed_without_the_native_library()
    {
        var bus = Directory.CreateTempSubdirectory("ci-engine-pci-");
        try
        {
            // Windows has no colons in the names of folders, so the addresses are only read there.
            Assert.SkipWhen(OperatingSystem.IsWindows(), "The names of the folders have colons.");
            Add("0000:00:02.0", "0x030000", 0x8086, 0x46A6);
            Add("0000:64:00.0", "0x030200", 0x10DE, 0x2C59);
            Add("0000:65:00.0", "0x038000", 0x1002, 0x150E);
            Add("0000:03:00.0", "0x010802", 0x144D, 0xA80A);
            Add("pci-bridge", "0x030000", 0x10DE, 0x2C59);
            var gpus = LlamaCppGpus.FromPciBus(bus.FullName).Select(gpu => gpu.Adapter).ToList();
            Assert.Equal(
                [("8086:46a6", GpuKind.Integrated), ("10de:2c59", GpuKind.Discrete), ("1002:150e", GpuKind.Unknown)],
                gpus.Select(gpu => (gpu.Name, gpu.Kind)));
            // The same id as the native library leads to: the name and the kind are no part of it.
            var listed = LlamaCppGpus.List([Nvidia], [gpus[1]])[0].Adapter;
            Assert.Equal((gpus[1].Id, "NVIDIA card (Vulkan)"), (listed.Id, listed.Name));
        }
        finally
        {
            bus.Delete(true);
        }

        void Add(string address, string kind, int vendor, int device)
        {
            var folder = bus.CreateSubdirectory(address).FullName;
            File.WriteAllText(Path.Combine(folder, "class"), kind + "\n");
            File.WriteAllText(Path.Combine(folder, "vendor"), $"0x{vendor:x4}\n");
            File.WriteAllText(Path.Combine(folder, "device"), $"0x{device:x4}\n");
        }
    }

    [Fact]
    public void A_bus_that_cannot_be_read_has_no_cards() => Assert.Empty(LlamaCppGpus.FromPciBus(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString())));

    [Fact]
    public async Task A_missing_chosen_card_is_reported_and_the_model_runs_on_the_processor()
    {
        var backend = new FakeBackend();
        await using var model = await backend.OpenAsync(
            Model.Options with { GpuLayers = LlamaCppModelOptions.AllGpuLayers, GpuId = "gpu-00000000000000000000" });
        await model.AskAsync();
        Assert.False(model.Status.UsesGpu);
        Assert.Equal(EngineMessageCodes.GpuAdapterMissing, model.Status.Warning?.Code);
    }
}
