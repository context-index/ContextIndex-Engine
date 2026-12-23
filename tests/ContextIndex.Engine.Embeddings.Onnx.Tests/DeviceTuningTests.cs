// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Text.Json;
using ContextIndex.Engine.Hardware;
using ContextIndex.Engine.Testing;
using Microsoft.ML.OnnxRuntime;

namespace ContextIndex.Engine.Embeddings.Onnx.Tests;

/// <summary>Values of its own for one device: what the provider does with them, and what they do not change.</summary>
public sealed class DeviceTuningTests : IDisposable
{
    /// <summary>The probe texts one by one, and once as a batch where the device uses batches.</summary>
    private const int ProbeRuns = 5, BatchCheck = 1;

    private static readonly string[] Texts = [.. Enumerable.Range(0, 40).Select(i => string.Join(' ', Enumerable.Repeat("red blue", 1 + i % 10)))];

    private readonly TestModel _files = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _files.Dispose();

    private sealed class Speeds : ISpeedSampleStore
    {
        public List<SpeedSample> Samples { get; } = [];

        public ValueTask RecordAsync(SpeedSample sample, CancellationToken cancellationToken = default)
        {
            Samples.Add(sample);
            return ValueTask.CompletedTask;
        }

        public ValueTask<IReadOnlyList<SpeedMeasurement>> ReadAsync(CancellationToken cancellationToken = default) => new([]);
    }

    /// <summary>A module of an application, written before the members with a default existed.</summary>
    private sealed class OldModule : IExecutionProviderModule
    {
        public string DeviceId => "old";

        public bool UsesBatches => false;

        public void Configure(SessionOptions options)
        {
        }
    }

    private sealed class BrokenTuning : IExecutionProviderModule
    {
        public string DeviceId => "broken";

        public bool UsesBatches => true;

        public EmbeddingDeviceTuning? Tuning => throw new InvalidOperationException();

        public void Configure(SessionOptions options)
        {
        }
    }

    private async Task<(IReadOnlyList<EmbeddingResult> Results, SpeedSample Speed)> EmbedAsync(OnnxEmbeddingOptions options)
    {
        var speeds = new Speeds();
        await using var provider = new OnnxEmbeddingProvider(TestModel.Definition, _files.Source, options with { SpeedSamples = speeds });
        var results = await provider.EmbedAsync(Texts, EmbeddingPurpose.Passage, Ct);
        Assert.All(results, result => Assert.Null(result.Error));
        return (results, Assert.Single(speeds.Samples));
    }

    [Fact]
    public void A_device_has_no_tuning_of_its_own()
    {
        Assert.Null(ExecutionProviders.Cpu.Tuning);
        Assert.Null(ExecutionProviders.DirectMl().Tuning);
        Assert.Null(((IExecutionProviderModule)new OldModule()).Tuning);
    }

    [Fact]
    public void A_tuning_replaces_the_one_before_and_keeps_the_rest_of_the_device()
    {
        var small = new EmbeddingDeviceTuning { MaxBatchTokens = 512 };
        var parallel = new EmbeddingDeviceTuning { ParallelBatches = 2 };
        foreach (var device in new[] { ExecutionProviders.Cpu, ExecutionProviders.DirectMl(1), ExecutionProviders.Cuda(), new OldModule() })
        {
            var tuned = ExecutionProviders.WithTuning(ExecutionProviders.WithTuning(device, small), parallel);
            Assert.Same(parallel, tuned.Tuning);
            Assert.Equal(device.DeviceId, tuned.DeviceId);
            Assert.Equal(device.UsesBatches, tuned.UsesBatches);
            Assert.Equal(device.AllowsConcurrentRuns, tuned.AllowsConcurrentRuns);
        }
        Assert.Throws<ArgumentNullException>("device", () => ExecutionProviders.WithTuning(null!, small));
        Assert.Throws<ArgumentNullException>("tuning", () => ExecutionProviders.WithTuning(ExecutionProviders.Cpu, null!));
    }

    /// <summary>A member with a default that the tuned device does not pass on would silently get the default. This also sees members added later.</summary>
    [Fact]
    public void A_tuned_device_passes_every_member_on()
    {
        var type = ExecutionProviders.WithTuning(ExecutionProviders.Cpu, new EmbeddingDeviceTuning()).GetType();
        var map = type.GetInterfaceMap(typeof(IExecutionProviderModule));
        Assert.All(map.InterfaceMethods.Zip(map.TargetMethods), pair => Assert.True(pair.Second?.DeclaringType == type, pair.First.Name));
    }

    /// <summary>An id that an application has stored in its own format still leads to the adapter it picks.</summary>
    [Fact]
    public void A_tuned_device_keeps_the_id_and_the_pick_of_the_application()
    {
        const string stored = "10DE/2C59 @ bus 100";
        var gpus = GpuIdentity.WithIds(
            [new DetectedGpu(new GpuAdapter("", "other") { VendorId = 1 }, 0), new DetectedGpu(new GpuAdapter("", "wanted") { VendorId = 2 }, 1)]);
        var used = new List<int>();
        var tuned = ExecutionProviders.WithTuning(
            ExecutionProviders.DirectMlAdapter(stored, list => list.Single(gpu => gpu.Name == "wanted"), () => gpus, (_, index) => used.Add(index)),
            new EmbeddingDeviceTuning { MaxBatchTokens = 1_024 });
        Assert.Equal("directml:" + stored, tuned.DeviceId);
        tuned.Configure(null!);
        Assert.Equal([1], used);
    }

    [Fact]
    public void Values_below_one_are_refused()
    {
        foreach (var value in new[] { 0, -1, int.MinValue })
        {
            Assert.Throws<ArgumentOutOfRangeException>("MaxBatchTokens", () => new EmbeddingDeviceTuning { MaxBatchTokens = value });
            Assert.Throws<ArgumentOutOfRangeException>("ParallelBatches", () => new EmbeddingDeviceTuning { ParallelBatches = value });
        }
        Assert.Equal(1, new EmbeddingDeviceTuning { MaxBatchTokens = 1 }.MaxBatchTokens);
        Assert.Equal(new EmbeddingDeviceTuning(), new EmbeddingDeviceTuning { MaxBatchTokens = null, ParallelBatches = null });
    }

    /// <summary>An application keeps the values it measured in a store of its own.</summary>
    [Fact]
    public void A_tuning_can_be_stored_as_json()
    {
        foreach (var tuning in new[] { new EmbeddingDeviceTuning(), new() { MaxBatchTokens = 2_048 }, new() { MaxBatchTokens = 1, ParallelBatches = 3 } })
        {
            Assert.Equal(tuning, JsonSerializer.Deserialize<EmbeddingDeviceTuning>(JsonSerializer.Serialize(tuning)));
        }
    }

    /// <summary>The options say one slot and two texts per batch where the text is short; the tuning wins, and a null in it leaves the option.</summary>
    [Theory]
    [InlineData(null, null, 1)]
    [InlineData(null, 3, 3)]
    [InlineData(4_096, null, 1)]
    [InlineData(4_096, 2, 2)]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task The_provider_uses_the_values_of_the_device(int? maxBatchTokens, int? parallelBatches, int slots)
    {
        var device = new ProfiledDevice(_files.Root, concurrent: false);
        var tuned = ExecutionProviders.WithTuning(device, new EmbeddingDeviceTuning { MaxBatchTokens = maxBatchTokens, ParallelBatches = parallelBatches });
        var (_, speed) = await EmbedAsync(new OnnxEmbeddingOptions { Devices = [tuned], MaxBatchTokens = 32 });
        Assert.Equal((device.DeviceId, slots), (speed.DeviceId, speed.Threads));
        Assert.Equal(slots, device.Sessions);

        // 12 of the texts have more than 16 tokens: 12 batches of one and 14 of two, or a single batch.
        var batches = maxBatchTokens is null ? 26 : 1;
        Assert.Equal(ProbeRuns + BatchCheck + batches, device.FreedSessions().Sum(runs => runs.Count));
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task Without_batches_the_tuning_replaces_the_parallelism()
    {
        var device = new ProfiledDevice(_files.Root, concurrent: true, batches: false);
        var tuned = ExecutionProviders.WithTuning(device, new EmbeddingDeviceTuning { MaxBatchTokens = 4_096, ParallelBatches = 3 });
        var (_, speed) = await EmbedAsync(new OnnxEmbeddingOptions { Devices = [tuned], Parallelism = 1 });
        Assert.Equal(3, speed.Threads);
        Assert.Equal(ProbeRuns + Texts.Length, Assert.Single(device.FreedSessions()).Count);
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task Every_device_has_its_own_values()
    {
        var first = ExecutionProviders.WithTuning(new ProfiledDevice(_files.Root, concurrent: true), new EmbeddingDeviceTuning { ParallelBatches = 4 });
        var second = ExecutionProviders.WithTuning(ExecutionProviders.Cpu, new EmbeddingDeviceTuning { ParallelBatches = 2 });
        var (_, speed) = await EmbedAsync(new OnnxEmbeddingOptions { Devices = [first, second], DeviceUse = EmbeddingDeviceUse.All });
        Assert.Equal(6, speed.Threads);
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_device_whose_tuning_throws_fails_and_the_next_one_works()
    {
        await using var provider = new OnnxEmbeddingProvider(
            TestModel.Definition, _files.Source, new OnnxEmbeddingOptions { Devices = [new BrokenTuning(), ExecutionProviders.Cpu] });
        await provider.LoadAsync(Ct);
        Assert.Equal(
            [("broken", EmbeddingDeviceState.Failed, nameof(InvalidOperationException)), ("cpu", EmbeddingDeviceState.Active, null)],
            provider.Devices.Select(status => (status.DeviceId, status.State, status.Error)));
    }

    /// <summary>An index stays valid whatever an application measures later.</summary>
    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_tuning_changes_neither_the_space_nor_a_vector()
    {
        var device = new ProfiledDevice(_files.Root, concurrent: false);
        var tuned = ExecutionProviders.WithTuning(device, new EmbeddingDeviceTuning { MaxBatchTokens = 100, ParallelBatches = 2 });
        await using var before = new OnnxEmbeddingProvider(TestModel.Definition, _files.Source);
        await using var after = new OnnxEmbeddingProvider(TestModel.Definition, _files.Source, new OnnxEmbeddingOptions { Devices = [tuned] });
        Assert.Equal(before.Space.Id, after.Space.Id);
        Assert.Equal(before.ProbeKey, after.ProbeKey);
        var expected = await before.EmbedAsync(Texts, EmbeddingPurpose.Passage, Ct);
        var actual = await after.EmbedAsync(Texts, EmbeddingPurpose.Passage, Ct);
        Assert.Equal(expected.Select(result => result.Vector.ToArray()), actual.Select(result => result.Vector.ToArray()));
    }
}
