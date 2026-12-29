// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Resources;
using ContextIndex.Engine.Testing;
using Microsoft.ML.OnnxRuntime;

namespace ContextIndex.Engine.Embeddings.Onnx.Tests;

/// <summary>The kinds of devices, and which of them the limits of the host leave to work.</summary>
public sealed class DeviceKindTests : IDisposable
{
    private readonly TestModel _files = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _files.Dispose();

    /// <summary>Computes on the processor, whatever kind it says it has.</summary>
    private sealed class KindDevice(string id, EmbeddingDeviceKind kind) : IExecutionProviderModule
    {
        public string DeviceId => id;

        public bool UsesBatches => true;

        public EmbeddingDeviceInfo Info => new(kind) { Name = "for people" };

        public void Configure(SessionOptions options)
        {
        }
    }

    /// <summary>A device written before the member existed.</summary>
    private sealed class OldDevice(string id) : IExecutionProviderModule
    {
        public string DeviceId => id;

        public bool UsesBatches => false;

        public void Configure(SessionOptions options)
        {
        }
    }

    [Fact]
    public void The_devices_of_the_package_say_what_they_are()
    {
        Assert.Equal(new EmbeddingDeviceInfo(EmbeddingDeviceKind.Cpu), ExecutionProviders.Cpu.Info);
        Assert.Equal(EmbeddingDeviceKind.Gpu, ExecutionProviders.DirectMl(1).Info.Kind);
        Assert.Equal(EmbeddingDeviceKind.Gpu, ExecutionProviders.DirectMlAdapter("gpu-1").Info.Kind);
        Assert.Equal(EmbeddingDeviceKind.Gpu, ExecutionProviders.DirectMlAdapter("mine", _ => throw new InvalidOperationException("not asked")).Info.Kind);
        Assert.Equal(new EmbeddingDeviceInfo(EmbeddingDeviceKind.Gpu) { VendorId = 0x10DE }, ExecutionProviders.Cuda().Info);
        if (OperatingSystem.IsMacOS())
        {
            Assert.Equal(new EmbeddingDeviceInfo(EmbeddingDeviceKind.Gpu) { VendorId = 0x106B }, ExecutionProviders.CoreML().Info);
        }
        else
        {
            Assert.Throws<PlatformNotSupportedException>(() => ExecutionProviders.CoreML());
        }
        Assert.Equal(EmbeddingDeviceKind.Unknown, ((IExecutionProviderModule)new OldDevice("own:0")).Info.Kind);
        var npu = new KindDevice("npu:0", EmbeddingDeviceKind.Npu);
        Assert.Equal(npu.Info, ExecutionProviders.WithTuning(npu, new EmbeddingDeviceTuning()).Info);
    }

    [Theory]
    [InlineData(true, null, "gpu npu remote old cpu")]
    [InlineData(true, true, "gpu npu remote old cpu")]
    [InlineData(true, false, "gpu remote old cpu")]
    [InlineData(false, null, "cpu")]
    [InlineData(false, false, "cpu")]
    [InlineData(false, true, "npu cpu")]
    public void The_limits_leave_the_kinds_they_allow_in_the_order_of_the_application(bool allowGpu, bool? allowNpu, string expected)
    {
        var choice = new DeviceChoice(
        [
            new KindDevice("gpu", EmbeddingDeviceKind.Gpu), new KindDevice("npu", EmbeddingDeviceKind.Npu),
            new KindDevice("remote", EmbeddingDeviceKind.Remote), new OldDevice("old"), new OldDevice("cpu"),
        ]);
        var allowed = AllowedDevices.By(new ResourceLimits { AllowGpu = allowGpu, AllowNpu = allowNpu });
        Assert.Equal(expected.Split(' '), choice.For(allowed).Select(device => device.DeviceId));
        Assert.Equal(allowed, choice.Relevant(allowed));
    }

    [Fact]
    public void A_limit_for_a_kind_no_device_has_changes_nothing()
    {
        var everything = new AllowedDevices(true, true);
        AllowedDevices[] all = [everything, new(true, false), new(false, true), new(false, false)];
        var processor = new DeviceChoice([new KindDevice("numa:1", EmbeddingDeviceKind.Cpu)]);
        Assert.All(all, allowed => Assert.Equal(everything, processor.Relevant(allowed)));
        Assert.All(all, allowed => Assert.Equal("numa:1", Assert.Single(processor.For(allowed)).DeviceId));

        var npu = new DeviceChoice([new KindDevice("npu", EmbeddingDeviceKind.Npu)]);
        Assert.Equal(everything, npu.Relevant(new AllowedDevices(false, true)));
        Assert.Equal("cpu", Assert.Single(npu.For(new AllowedDevices(true, false))).DeviceId);
        var gpu = new DeviceChoice([new OldDevice("gpu")]);
        Assert.Equal(everything, gpu.Relevant(new AllowedDevices(true, false)));
        Assert.Equal("cpu", Assert.Single(gpu.For(new AllowedDevices(false, true))).DeviceId);
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task An_NPU_works_without_the_GPU_and_a_changed_limit_loads_only_when_it_matters()
    {
        var budget = new ResourceBudget();
        budget.SetLimits(WorkKind.Embedding, new ResourceLimits { AllowGpu = false, AllowNpu = true });
        await using var provider = new OnnxEmbeddingProvider(TestModel.Definition, _files.Source, new OnnxEmbeddingOptions
        {
            Devices = [new KindDevice("gpu:0", EmbeddingDeviceKind.Gpu), new KindDevice("npu:0", EmbeddingDeviceKind.Npu)], Budget = budget,
        });

        async Task<string> DeviceAsync() => Assert.Single(await provider.EmbedAsync(["red green"], EmbeddingPurpose.Passage, Ct)).DeviceId!;

        Assert.Equal("npu:0", await DeviceAsync());
        budget.SetLimits(WorkKind.Embedding, new ResourceLimits { AllowNpu = false });
        Assert.Equal("gpu:0", await DeviceAsync());
        budget.SetLimits(WorkKind.Embedding, new ResourceLimits { AllowGpu = false });
        Assert.Equal("cpu", await DeviceAsync());
        budget.SetLimits(WorkKind.Embedding, ResourceLimits.None);
        Assert.Equal("gpu:0", await DeviceAsync());

        var loaded = provider.Devices;
        budget.SetLimits(WorkKind.Embedding, new ResourceLimits { AllowNpu = true });
        Assert.Equal("gpu:0", await DeviceAsync());
        Assert.Same(loaded, provider.Devices);
    }

    [Fact]
    public void The_measurement_is_found_in_the_package_it_was_published_in()
    {
        const string name = "ContextIndex.Engine.Embeddings.Onnx.EmbeddingDeviceMeasurement";
        Assert.Same(typeof(EmbeddingDeviceMeasurement), Type.GetType($"{name}, ContextIndex.Engine.Embeddings.Onnx"));
        Assert.Equal(name, typeof(EmbeddingDeviceMeasurement).FullName);
        Assert.Same(typeof(EmbeddingDeviceInfo).Assembly, typeof(EmbeddingDeviceMeasurement).Assembly);
    }
}
