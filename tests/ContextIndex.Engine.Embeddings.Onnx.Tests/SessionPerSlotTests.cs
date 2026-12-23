// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Testing;
using Microsoft.ML.OnnxRuntime;

namespace ContextIndex.Engine.Embeddings.Onnx.Tests;

/// <summary>The provider on a device whose sessions run one inference at a time, such as DirectML: every slot has its own session.</summary>
public sealed class SessionPerSlotTests : IDisposable
{
    private static readonly string[] Texts = [.. Enumerable.Range(0, 400).Select(i => i % 2 == 0 ? "red blue" : "green")];

    private readonly TestModel _files = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _files.Dispose();

    private async Task EmbedAsync(OnnxEmbeddingProvider provider)
    {
        var results = await provider.EmbedAsync(Texts, EmbeddingPurpose.Passage, Ct);
        foreach (var (text, result) in Texts.Zip(results))
        {
            Assert.Null(result.Error);
            Assert.All(TestModel.Expected(text).Zip(result.Vector.ToArray()), pair => Assert.Equal(pair.First, pair.Second, tolerance: 1e-5f));
        }
    }

    [Fact]
    public void Only_directml_runs_one_inference_at_a_time()
    {
        Assert.False(ExecutionProviders.DirectMl().AllowsConcurrentRuns);
        Assert.False(ExecutionProviders.DirectMl(1).AllowsConcurrentRuns);
        Assert.False(ExecutionProviders.DirectMlAdapter("gpu-1").AllowsConcurrentRuns);
        Assert.True(ExecutionProviders.Cpu.AllowsConcurrentRuns);
        Assert.True(ExecutionProviders.Cuda().AllowsConcurrentRuns);
        // A module written for an earlier version does not have the member.
        Assert.True(((IExecutionProviderModule)new OldModule()).AllowsConcurrentRuns);
    }

    private sealed class OldModule : IExecutionProviderModule
    {
        public string DeviceId => "old";

        public bool UsesBatches => false;

        public void Configure(SessionOptions options)
        {
        }
    }

    [Theory]
    [InlineData(false, true, 1, 1)]
    [InlineData(false, true, 3, 3)]
    [InlineData(true, true, 3, 1)]
    [InlineData(false, false, 1, 2)] // without batches, Parallelism is the number of slots
    [InlineData(true, false, 1, 1)]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task Every_slot_has_its_own_session_where_one_session_runs_one_inference(bool concurrent, bool batches, int slots, int sessions)
    {
        var speeds = new Speeds();
        var device = new ProfiledDevice(_files.Root, concurrent, batches);
        // Two texts per batch: enough inferences for all slots.
        var options = new OnnxEmbeddingOptions
        {
            Devices = [device], BatchesPerDevice = slots, Parallelism = 2, MaxBatchTokens = 32, SpeedSamples = speeds,
        };
        await using (var provider = new OnnxEmbeddingProvider(TestModel.Definition, _files.Source, options))
        {
            await EmbedAsync(provider);
            Assert.Equal(EmbeddingDeviceState.Active, Assert.Single(provider.Devices).State);
        }
        Assert.Equal(sessions, device.Sessions);
        Assert.Equal(batches ? slots : 2, Assert.Single(speeds.Samples).Threads);
        var freed = device.FreedSessions();
        Assert.Equal(sessions, freed.Count);
        if (!concurrent)
        {
            Assert.All(freed, runs => Assert.NotEmpty(runs));
            Assert.All(freed, runs => Assert.False(ProfiledDevice.Overlaps(runs)));
        }
    }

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

    /// <summary>As when the memory of a GPU has room for two copies of the weights only.</summary>
    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_further_session_that_cannot_be_opened_only_costs_its_slot()
    {
        var speeds = new Speeds();
        var device = new ProfiledDevice(_files.Root, concurrent: false);
        var options = new OnnxEmbeddingOptions
        {
            Devices = [device, ExecutionProviders.Cpu], BatchesPerDevice = 4, SpeedSamples = speeds,
            OpenSession = (module, path) => device.Sessions == 2 ? throw new InvalidOperationException() : OnnxEmbeddingProvider.OpenSession(module, path),
        };
        await using (var provider = new OnnxEmbeddingProvider(TestModel.Definition, _files.Source, options))
        {
            await EmbedAsync(provider);
            Assert.Equal((device.DeviceId, EmbeddingDeviceState.Active), Assert.Single(provider.Devices.Select(status => (status.DeviceId, status.State))));
        }
        Assert.Equal(2, Assert.Single(speeds.Samples).Threads);
        Assert.Equal(2, device.FreedSessions().Count);
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task Cancelling_between_the_sessions_frees_all_of_them()
    {
        using var cancelled = new CancellationTokenSource();
        var device = new ProfiledDevice(_files.Root, concurrent: false);
        await using var provider = new OnnxEmbeddingProvider(TestModel.Definition, _files.Source, new OnnxEmbeddingOptions
        {
            Devices = [device], BatchesPerDevice = 4,
            OpenSession = (module, path) =>
            {
                var session = OnnxEmbeddingProvider.OpenSession(module, path);
                if (device.Sessions == 3)
                {
                    cancelled.Cancel();
                }
                return session;
            },
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => provider.LoadAsync(cancelled.Token));
        Assert.Equal(3, device.Sessions);
        Assert.Equal(3, device.FreedSessions().Count);
        Assert.False(provider.IsLoaded);
        await EmbedAsync(provider);
    }
}
