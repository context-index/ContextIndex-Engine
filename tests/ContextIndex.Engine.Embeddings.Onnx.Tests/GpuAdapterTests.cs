// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Hardware;
using ContextIndex.Engine.Testing;

namespace ContextIndex.Engine.Embeddings.Onnx.Tests;

/// <summary>The ids of graphics adapters, with made-up adapter lists, and choosing a DirectML device by such an id.</summary>
public sealed class GpuAdapterTests
{
    private static readonly GpuAdapter Nvidia = Card("NVIDIA card", 0x10DE, 0x2C59, "0000:64:00.0");
    private static readonly GpuAdapter Amd = Card("AMD card", 0x1002, 0x150E, "0000:65:00.0");

    /// <summary>The made-up adapters do not use them, and real ones need the native library, which not every platform has.</summary>
    private const Microsoft.ML.OnnxRuntime.SessionOptions NoOptions = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void An_id_does_not_change_with_the_order_the_driver_or_the_name()
    {
        var before = Ids(Nvidia, Amd);
        var after = Ids(
            Amd with { DriverVersion = "33.0.0.1", Name = "Renamed by the driver" },
            Nvidia with { DriverVersion = "33.0.0.2", MemoryBytes = 1 });
        Assert.Equal([before[1], before[0]], after);
        Assert.Equal(2, before.Distinct().Count());
    }

    /// <summary>Applications store the ids: a change of this value makes every stored id unknown.</summary>
    [Fact]
    public void The_way_an_id_is_made_never_changes()
    {
        Assert.Equal("gpu-717e946651b7263b32d7", Ids(Nvidia)[0]);
        Assert.Equal("gpu-537406055feeea1eb13b", Ids(Nvidia with { PciAddress = null })[0]);
    }

    [Fact]
    public void Identical_cards_are_told_apart_by_their_slot()
    {
        var first = Nvidia with { PciAddress = "0000:01:00.0" };
        var second = Nvidia with { PciAddress = "0000:02:00.0" };
        var ids = Ids(first, second);
        Assert.NotEqual(ids[0], ids[1]);
        Assert.Equal([ids[1], ids[0]], Ids(second, first));
        // The one that stays keeps its id and does not take the id of the removed one.
        Assert.Equal([ids[1]], Ids(second));
        Assert.DoesNotContain(ids[0], Ids(second));
    }

    [Fact]
    public void Identical_cards_without_a_slot_are_numbered_in_their_order()
    {
        var card = Nvidia with { PciAddress = null };
        var ids = Ids(card, Amd, card);
        Assert.Equal(3, ids.Distinct().Count());
        Assert.Equal(ids, Ids(card, Amd, card));
        // Another card between them or in front of them changes nothing.
        Assert.Equal([ids[1], ids[0], ids[2]], Ids(Amd, card, card));
    }

    [Fact]
    public void Another_board_or_another_model_in_the_same_slot_is_another_adapter()
    {
        var ids = Ids(Nvidia)
            .Concat(Ids(Nvidia with { SubsystemId = 1 }))
            .Concat(Ids(Nvidia with { DeviceId = 1 }))
            .Concat(Ids(Nvidia with { VendorId = 1 }));
        Assert.Equal(4, ids.Distinct().Count());
    }

    [Fact]
    public void An_adapter_without_any_number_is_known_by_its_name()
    {
        var ids = Ids(new GpuAdapter("", "Apple M4"), new GpuAdapter("", "Apple M5"), new GpuAdapter("", "Apple M4"));
        Assert.Equal(3, ids.Distinct().Count());
    }

    [Theory]
    [InlineData("0000:64:00.0", "0000:64:00.0")]
    [InlineData("00000000:C1:00.1", "0000:c1:00.1")]
    [InlineData("0001:00:00.0", "0001:00:00.0")]
    [InlineData("0000:00:00.0", null)]
    [InlineData("ffffffff:ffff.ffff", null)]
    [InlineData("0000:64:20.0", null)]
    [InlineData("0000:64:00.8", null)]
    [InlineData("0000:64:00", null)]
    [InlineData("not an address", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void A_pci_address_has_one_form(string? reported, string? expected) => Assert.Equal(expected, GpuIdentity.PciAddress(reported));

    [Fact]
    public void An_id_leads_to_the_adapter_at_its_current_place()
    {
        var id = Ids(Nvidia)[0];
        var adapters = new[] { Nvidia, Amd };
        var used = new List<int>();
        var module = ExecutionProviders.DirectMlAdapter(id, () => Detected(adapters), (_, index) => used.Add(index));
        Assert.Equal("directml:" + id, module.DeviceId);
        Assert.True(module.UsesBatches);

        module.Configure(NoOptions);
        adapters = [Amd, Nvidia];
        module.Configure(NoOptions);
        Assert.Equal([0, 1], used);
    }

    [Fact]
    public void Compute_devices_are_the_processor_and_the_directml_adapters_under_their_ids()
    {
        var listed = ExecutionProviders.ListComputeDevices(() => Detected([Nvidia, Amd]));
        Assert.Equal([.. Ids(Nvidia, Amd), "cpu"], listed.Select(device => device.Id));
        Assert.Equal(["directml", "directml", "cpu"], listed.SelectMany(device => device.Backends));
    }

    /// <summary>R15f: the CoreML execution provider is part of <c>Microsoft.ML.OnnxRuntime</c> itself, so a GPU found through Metal also
    /// carries it, beside the Metal backend itself; elsewhere the same adapters are Vulkan only.</summary>
    [Fact]
    public void A_macOS_gpu_also_carries_the_coreml_backend()
    {
        var macOS = ExecutionProviders.VulkanOrMetalComputeDevices(() => Detected(Nvidia, Amd), isMacOS: true);
        Assert.Equal(["metal", "coreml"], Assert.Single(macOS, device => device.Id == Ids(Nvidia)[0]).Backends);

        var notMacOS = ExecutionProviders.VulkanOrMetalComputeDevices(() => Detected(Nvidia, Amd), isMacOS: false);
        Assert.All(notMacOS, device => Assert.Equal(["vulkan"], device.Backends));
    }

    /// <summary>F7: Windows already has this without a library, through DirectML.</summary>
    [Fact]
    public void Vulkan_and_Metal_adapters_are_not_listed_on_Windows()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }
        Assert.Empty(ExecutionProviders.VulkanOrMetalAdapters());
    }

    /// <summary>A software adapter is not listed but has a place in DXGI, so the places of the others have a gap.</summary>
    [Fact]
    public void A_place_has_the_dxgi_index_that_the_device_of_its_id_opens()
    {
        var detected = GpuIdentity.WithIds([new DetectedGpu(Nvidia, 0), new DetectedGpu(Amd, 2)]);
        var places = ExecutionProviders.DirectMlAdapterPlaces(() => detected);
        Assert.Equal([0, 2], places.Select(place => place.DxgiIndex));
        Assert.Equal(detected.Select(gpu => gpu.Adapter), places.Select(place => place.Adapter));

        var used = new List<int>();
        ExecutionProviders.DirectMlAdapter(places[1].Adapter.Id, () => detected, (_, index) => used.Add(index)).Configure(NoOptions);
        Assert.Equal([places[1].DxgiIndex], used);
    }

    /// <summary>The adapters of the machine that runs the tests, as DXGI numbers them; a build server may have none.</summary>
    [Fact]
    public void The_places_of_this_machine_are_those_of_dxgi()
    {
        var places = ExecutionProviders.DirectMlAdapterPlaces();
        Assert.Equal(DxgiAdapters.List().Select(gpu => (gpu.Adapter.Id, gpu.Index)), places.Select(place => (place.Adapter.Id, place.DxgiIndex)));
        Assert.Equal(ExecutionProviders.DirectMlAdapters().Select(adapter => adapter.Id), places.Select(place => place.Adapter.Id));
    }

    [Fact]
    public void An_id_without_an_adapter_is_reported_as_missing_and_no_other_adapter_is_used()
    {
        var module = ExecutionProviders.DirectMlAdapter(Ids(Nvidia)[0], () => Detected(Amd), (_, _) => Assert.Fail("Another adapter was used."));
        Assert.Equal(EngineMessageCodes.GpuAdapterMissing, Assert.Throws<EmbeddingException>(() => module.Configure(NoOptions)).ErrorCode);
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_missing_adapter_falls_back_to_the_next_device_or_fails_with_its_code()
    {
        using var files = new TestModel();
        var missing = ExecutionProviders.DirectMlAdapter(Ids(Nvidia)[0], () => Detected(Amd), (_, _) => { });
        await using var fallback = new OnnxEmbeddingProvider(
            TestModel.Definition, new Folder(files.Folder), new OnnxEmbeddingOptions { Devices = [missing, ExecutionProviders.Cpu] });
        await fallback.LoadAsync(Ct);
        Assert.Equal([EmbeddingDeviceState.Failed, EmbeddingDeviceState.Active], fallback.Devices.Select(device => device.State));
        Assert.Equal(missing.DeviceId, fallback.Devices[0].DeviceId);
        Assert.Equal(EngineMessageCodes.GpuAdapterMissing, fallback.Devices[0].Error);

        await using var alone = new OnnxEmbeddingProvider(
            TestModel.Definition, new Folder(files.Folder), new OnnxEmbeddingOptions { Devices = [missing] });
        Assert.Equal(EngineMessageCodes.GpuAdapterMissing, (await Assert.ThrowsAsync<EmbeddingException>(() => alone.LoadAsync(Ct))).ErrorCode);
    }

    /// <summary>The adapters of the machine that runs the tests; a build server may have none.</summary>
    [Fact]
    public void The_adapters_of_this_machine_have_different_ids_that_stay()
    {
        var adapters = ExecutionProviders.DirectMlAdapters();
        if (!OperatingSystem.IsWindows())
        {
            Assert.Empty(adapters);
        }
        Assert.Equal(adapters.Count, adapters.Select(adapter => adapter.Id).Distinct().Count());
        Assert.All(adapters, adapter =>
        {
            Assert.Matches("^gpu-[0-9a-f]{20}$", adapter.Id);
            Assert.NotEmpty(adapter.Name);
            Assert.NotEqual(0u, adapter.VendorId);
        });
        Assert.Equal(adapters.Select(adapter => adapter.Id), ExecutionProviders.DirectMlAdapters().Select(adapter => adapter.Id));
    }

    private sealed class Folder(string path) : IEmbeddingModelSource
    {
        public ValueTask<string?> FindModelFolderAsync(string modelId, CancellationToken cancellationToken = default) => new(path);
    }

    private static GpuAdapter Card(string name, uint vendor, uint device, string? pci) => new("", name)
    {
        VendorId = vendor, DeviceId = device, SubsystemId = 0x39C81043, PciAddress = pci, DriverVersion = "32.0.0.1", MemoryBytes = 16L << 30,
    };

    private static IReadOnlyList<DetectedGpu> Detected(params GpuAdapter[] adapters) =>
        GpuIdentity.WithIds(adapters.Select((adapter, index) => new DetectedGpu(adapter, index)));

    private static List<string> Ids(params GpuAdapter[] adapters) => [.. Detected(adapters).Select(gpu => gpu.Adapter.Id)];
}
