// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Hardware;
using ContextIndex.Engine.Resources;
using ContextIndex.Engine.Testing;
using Microsoft.ML.OnnxRuntime;

namespace ContextIndex.Engine.Embeddings.Onnx.Tests;

/// <summary>The limits of the resource budget for single GPUs, with made-up devices that compute on the processor.</summary>
public sealed class GpuLimitTests : IDisposable
{
    private readonly TestModel _files = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _files.Dispose();

    private sealed class Card(string deviceId, string? gpuId, EmbeddingDeviceKind kind = EmbeddingDeviceKind.Gpu, long? memory = null) : IExecutionProviderModule
    {
        public string DeviceId => deviceId;

        public bool UsesBatches => false;

        public EmbeddingDeviceInfo Info { get; } = new(kind) { GpuId = gpuId, MemoryBytes = memory };

        public void Configure(SessionOptions options)
        {
        }
    }

    private static readonly DeviceChoice Choice = new(
        [new Card("a", "gpu-a"), new Card("b", "gpu-b"), new Card("unknown", null), new Card("npu", null, EmbeddingDeviceKind.Npu)]);

    private static string[] For(ResourceLimits limits)
    {
        var allowed = AllowedDevices.By(limits);
        string[] devices = [.. Choice.For(allowed).Select(device => device.DeviceId)];
        // What a load gets says the same as the limits themselves.
        Assert.Equal(devices, Choice.For(Choice.Relevant(allowed)).Select(device => device.DeviceId));
        return devices;
    }

    [Fact]
    public void A_GPU_without_any_share_is_left_out_and_the_choice_leaves_out_the_others()
    {
        Assert.Equal(["b", "unknown", "npu"], For(new ResourceLimits { GpuLimits = [new GpuLimit("gpu-a", 0)] }));
        Assert.Equal(["npu"], For(new ResourceLimits { MaxGpuMemoryPercent = 0 }));
        Assert.Equal(["a", "npu"], For(new ResourceLimits { MaxGpuMemoryPercent = 0, GpuLimits = [new GpuLimit("gpu-a", 70)] }));
        // The unknown one may be the chosen one.
        Assert.Equal(["b", "unknown", "npu"], For(new ResourceLimits { GpuId = "gpu-b" }));
        Assert.Equal(["cpu"], For(new ResourceLimits { AllowGpu = false, GpuId = "gpu-b" }));
    }

    [Fact]
    public void Only_a_limit_that_changes_the_devices_is_another_choice()
    {
        var everything = new AllowedDevices(true, true);
        AllowedDevices Relevant(ResourceLimits limits) => Choice.Relevant(AllowedDevices.By(limits));
        Assert.Equal(everything, Relevant(new ResourceLimits { MaxGpuMemoryPercent = 70 }));
        Assert.Equal(everything, Relevant(new ResourceLimits { GpuLimits = [new GpuLimit("gpu-other", 0)] }));
        Assert.NotEqual(everything, Relevant(new ResourceLimits { GpuLimits = [new GpuLimit("gpu-a", 0)] }));
        Assert.Equal(
            Relevant(new ResourceLimits { GpuLimits = [new GpuLimit("gpu-a", 0)] }),
            Relevant(new ResourceLimits { MaxGpuMemoryPercent = 50, GpuLimits = [new GpuLimit("gpu-other", 3), new GpuLimit("gpu-a", 0)] }));
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_changed_limit_moves_the_provider_to_another_GPU()
    {
        var budget = new ResourceBudget();
        await using var provider = new OnnxEmbeddingProvider(TestModel.Definition, _files.Source, new OnnxEmbeddingOptions
        {
            Devices = [new Card("a", "gpu-a"), new Card("b", "gpu-b")], Budget = budget,
        });

        async Task<string> DeviceAsync() => Assert.Single(await provider.EmbedAsync(["red green"], EmbeddingPurpose.Passage, Ct)).DeviceId!;

        Assert.Equal("a", await DeviceAsync());
        var loaded = provider.Devices;
        budget.SetLimits(WorkKind.Embedding, new ResourceLimits { MaxGpuMemoryPercent = 70 });
        Assert.Equal("a", await DeviceAsync());
        Assert.Same(loaded, provider.Devices);
        budget.SetLimits(WorkKind.Embedding, new ResourceLimits { GpuLimits = [new GpuLimit("gpu-a", 0)] });
        Assert.Equal("b", await DeviceAsync());
        budget.SetLimits(WorkKind.Embedding, new ResourceLimits { MaxGpuMemoryPercent = 0 });
        Assert.Equal("cpu", await DeviceAsync());
        budget.SetLimits(WorkKind.Embedding, new ResourceLimits { GpuId = "gpu-b" });
        Assert.Equal("b", await DeviceAsync());
        budget.SetLimits(WorkKind.Embedding, ResourceLimits.None);
        Assert.Equal("a", await DeviceAsync());
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task The_working_memory_stays_within_the_share_of_the_GPU()
    {
        string[] texts = [.. Enumerable.Repeat("red green blue", 40)];
        var one = MemoryGate.Estimate(1, 5, TestModel.Dimensions);

        async Task<long> PeakAsync(int percent)
        {
            var budget = new ResourceBudget();
            budget.SetLimits(WorkKind.Embedding, new ResourceLimits { MaxGpuMemoryPercent = percent });
            await using var provider = new OnnxEmbeddingProvider(TestModel.Definition, _files.Source, new OnnxEmbeddingOptions
            {
                Devices = [new Card("a", "gpu-a", memory: one * 200)], Budget = budget, Parallelism = 4,
            });
            Assert.All(await provider.EmbedAsync(texts, EmbeddingPurpose.Passage, Ct), result => Assert.Null(result.Error));
            return provider.Memory.Peak;
        }

        Assert.InRange(await PeakAsync(1), 1, one * 2);
    }

    [Fact]
    public void An_adapter_says_its_id_at_once_and_its_memory_when_it_was_found()
    {
        var adapter = new GpuAdapter("gpu-a", "A card") { Kind = GpuKind.Discrete, MemoryBytes = 1_000, SharedMemoryBytes = 5_000 };
        var card = ExecutionProviders.DirectMlAdapter("gpu-a", () => [new DetectedGpu(adapter, 1)], (_, _) => { });
        Assert.Equal(new EmbeddingDeviceInfo(EmbeddingDeviceKind.Gpu) { GpuId = "gpu-a" }, card.Info);
        card.Configure(null!);
        Assert.Equal(new EmbeddingDeviceInfo(EmbeddingDeviceKind.Gpu) { GpuId = "gpu-a", MemoryBytes = 1_000 }, card.Info);

        var inside = adapter with { Kind = GpuKind.Integrated };
        var picked = ExecutionProviders.DirectMlAdapter("mine", gpus => gpus[0], () => [new DetectedGpu(inside, 0)], (_, _) => { });
        picked.Configure(null!);
        Assert.Equal(new EmbeddingDeviceInfo(EmbeddingDeviceKind.Gpu) { MemoryBytes = 5_000, SharesSystemMemory = true }, picked.Info);
    }
}
