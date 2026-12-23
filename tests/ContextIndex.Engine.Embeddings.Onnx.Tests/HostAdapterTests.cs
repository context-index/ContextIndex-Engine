// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Runtime.InteropServices;
using ContextIndex.Engine.Hardware;
using ContextIndex.Engine.Testing;
using Microsoft.ML.OnnxRuntime;

namespace ContextIndex.Engine.Embeddings.Onnx.Tests;

/// <summary>A DirectML device under an id of the application, which picks the adapter itself, and the values it can use for that.</summary>
public sealed class HostAdapterTests
{
    private static readonly GpuAdapter Nvidia = Card("NVIDIA card", 0x10DE, 0x2C59, "0000:64:00.0");
    private static readonly GpuAdapter Amd = Card("AMD card", 0x1002, 0x150E, "0000:65:00.0");

    /// <summary>The made-up adapters do not use them, and real ones need the native library, which not every platform has.</summary>
    private const SessionOptions NoOptions = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>An application that stored ids in a format the engine does not know keeps them.</summary>
    [Fact]
    public void A_host_id_leads_to_the_adapter_the_host_picks()
    {
        const string stored = "10DE/2C59 @ bus 100";
        var adapters = new[] { Nvidia, Amd };
        var used = new List<int>();
        var module = ExecutionProviders.DirectMlAdapter(
            stored, current => current.SingleOrDefault(gpu => HostId(gpu) == stored), () => Detected(adapters), (_, index) => used.Add(index));
        Assert.Equal("directml:" + stored, module.DeviceId);
        Assert.True(module.UsesBatches);

        module.Configure(NoOptions);
        adapters = [Amd, Nvidia with { DriverVersion = "33.0.0.1", Name = "Renamed by the driver", AdapterLuid = 7 }];
        module.Configure(NoOptions);
        Assert.Equal([0, 1], used);

        static string HostId(GpuAdapter gpu) => $"{gpu.VendorId:X4}/{gpu.DeviceId:X4} @ bus {Convert.ToInt32(gpu.PciAddress![5..7], 16)}";
    }

    [Fact]
    public void A_host_id_that_looks_like_an_id_of_the_engine_is_not_read_either()
    {
        var amd = Detected(Amd)[0].Adapter.Id;
        var used = new List<int>();
        ExecutionProviders.DirectMlAdapter(amd, current => current.Single(gpu => gpu.Name == Nvidia.Name), () => Detected(Amd, Nvidia), (_, index) => used.Add(index))
            .Configure(NoOptions);
        Assert.Equal([1], used);
    }

    [Fact]
    public void Without_a_pick_or_with_an_adapter_that_is_gone_the_card_is_missing_and_no_other_one_is_used()
    {
        var removed = Detected(Nvidia)[0].Adapter;
        AssertMissing(_ => null);
        AssertMissing(_ => removed);
        AssertMissing(_ => new GpuAdapter("", "made up by the application"));

        static void AssertMissing(Func<IReadOnlyList<GpuAdapter>, GpuAdapter?> pick)
        {
            var module = ExecutionProviders.DirectMlAdapter("mine", pick, () => Detected(Amd), (_, _) => Assert.Fail("Another adapter was used."));
            Assert.Equal(EngineMessageCodes.GpuAdapterMissing, Assert.Throws<EmbeddingException>(() => module.Configure(NoOptions)).ErrorCode);
        }
    }

    [Fact]
    public void The_host_gets_the_adapters_of_this_machine()
    {
        IReadOnlyList<GpuAdapter>? offered = null;
        var module = ExecutionProviders.DirectMlAdapter("mine", current =>
        {
            offered = current;
            return null;
        });
        Assert.Null(offered);
        Assert.Throws<EmbeddingException>(() => module.Configure(NoOptions));
        Assert.Equal(ExecutionProviders.DirectMlAdapters(), offered);
    }

    [Fact]
    public void The_arguments_are_checked()
    {
        Assert.Throws<ArgumentNullException>("hostId", () => ExecutionProviders.DirectMlAdapter(null!, _ => null));
        Assert.Throws<ArgumentException>("hostId", () => ExecutionProviders.DirectMlAdapter(" ", _ => null));
        Assert.Throws<ArgumentNullException>("pick", () => ExecutionProviders.DirectMlAdapter("mine", null!));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_pick_that_throws_fails_the_device_and_the_next_one_is_tried(bool cancelled)
    {
        using var files = new TestModel();
        var broken = ExecutionProviders.DirectMlAdapter(
            "mine", _ => throw (cancelled ? new OperationCanceledException() : (Exception)new FormatException()), () => Detected(Nvidia), (_, _) => { });
        await using var fallback = new OnnxEmbeddingProvider(
            TestModel.Definition, files.Source, new OnnxEmbeddingOptions { Devices = [broken, ExecutionProviders.Cpu] });
        await fallback.LoadAsync(Ct);
        Assert.Equal([EmbeddingDeviceState.Failed, EmbeddingDeviceState.Active], fallback.Devices.Select(device => device.State));
        Assert.Equal("directml:mine", fallback.Devices[0].DeviceId);
        Assert.Equal(cancelled ? nameof(InvalidOperationException) : nameof(FormatException), fallback.Devices[0].Error);

        await using var alone = new OnnxEmbeddingProvider(TestModel.Definition, files.Source, new OnnxEmbeddingOptions { Devices = [broken] });
        Assert.Equal(
            EngineMessageCodes.EmbeddingDeviceUnavailable, (await Assert.ThrowsAsync<EmbeddingException>(() => alone.LoadAsync(Ct))).ErrorCode);
    }

    /// <summary>Stored vectors stay valid: the id of the application is a name of the device, not a part of the vector space.</summary>
    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_host_id_changes_neither_the_vector_space_nor_the_vectors()
    {
        using var files = new TestModel();
        // The device is a stand-in: nothing is added to the options, so the processor computes.
        var mine = ExecutionProviders.DirectMlAdapter("mine", current => current[0], () => Detected(Nvidia), (_, _) => { });
        await using var expected = new OnnxEmbeddingProvider(TestModel.Definition, files.Source);
        await using var actual = new OnnxEmbeddingProvider(TestModel.Definition, files.Source, new OnnxEmbeddingOptions { Devices = [mine] });
        Assert.Equal(expected.Space.Id, actual.Space.Id);
        Assert.Equal(expected.ProbeKey, actual.ProbeKey);

        string[] texts = ["red", "blue green red blue", "green blue"];
        var before = await expected.EmbedAsync(texts, EmbeddingPurpose.Passage, Ct);
        var after = await actual.EmbedAsync(texts, EmbeddingPurpose.Passage, Ct);
        Assert.Equal("directml:mine", Assert.Single(actual.Devices).DeviceId);
        for (var i = 0; i < texts.Length; i++)
        {
            Assert.Null(after[i].Error);
            Assert.Equal(before[i].Vector.Length, after[i].Vector.Length);
            for (var n = 0; n < before[i].Vector.Length; n++)
            {
                Assert.Equal(before[i].Vector.Span[n], after[i].Vector.Span[n], tolerance: 1e-6f);
            }
        }
    }

    [Fact]
    public void The_luid_and_the_shared_memory_are_no_part_of_the_id()
    {
        var plain = Detected(Nvidia)[0].Adapter;
        var filled = Detected(Nvidia with { AdapterLuid = 0x1_0000_0002, SharedMemoryBytes = 32L << 30 })[0].Adapter;
        Assert.Equal(plain.Id, filled.Id);
        Assert.Equal((0x1_0000_0002L, 32L << 30), (filled.AdapterLuid, filled.SharedMemoryBytes));
    }

    /// <summary>The graphics kernel of Windows, which is asked directly here, knows every adapter by its LUID. A build server may have none.</summary>
    [Fact]
    public void The_adapters_of_this_machine_have_a_luid_that_windows_knows()
    {
        var adapters = ExecutionProviders.DirectMlAdapters();
        Assert.Equal(adapters.Count, adapters.Select(adapter => adapter.AdapterLuid).Distinct().Count());
        Assert.All(adapters, adapter =>
        {
            Assert.True(adapter.SharedMemoryBytes > 0);
            var open = new OpenAdapter { Luid = Assert.NotNull(adapter.AdapterLuid) };
            Assert.Equal(0, D3DKMTOpenAdapterFromLuid(ref open));
            Assert.Equal(0, D3DKMTCloseAdapter(ref open.Adapter));
        });
    }

    [DllImport("gdi32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int D3DKMTOpenAdapterFromLuid(ref OpenAdapter open);

    [DllImport("gdi32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int D3DKMTCloseAdapter(ref uint adapter);

    /// <summary>D3DKMT_OPENADAPTERFROMLUID. A LUID is two parts of 32 bits, aligned to 4 bytes.</summary>
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct OpenAdapter
    {
        public long Luid;
        public uint Adapter;
    }

    private static GpuAdapter Card(string name, uint vendor, uint device, string pci) => new("", name)
    {
        VendorId = vendor, DeviceId = device, SubsystemId = 0x39C81043, PciAddress = pci, DriverVersion = "32.0.0.1", MemoryBytes = 16L << 30,
    };

    private static IReadOnlyList<DetectedGpu> Detected(params GpuAdapter[] adapters) =>
        GpuIdentity.WithIds(adapters.Select((adapter, index) => new DetectedGpu(adapter, index)));
}
