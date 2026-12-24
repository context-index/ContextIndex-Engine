// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Testing;

namespace ContextIndex.Engine.Embeddings.Onnx.Tests;

/// <summary>
/// The comparison of devices over real providers, one per device, as the documentation shows it. Which one is faster depends on the computer, so no test
/// expects a winner.
/// </summary>
public sealed class DeviceComparisonTests : IDisposable
{
    private readonly TestModel _files = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _files.Dispose();

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task Providers_are_compared_with_the_texts_of_the_application()
    {
        await using var one = new ProviderExecutor(_files.Source, new Device("one"));
        await using var two = new ProviderExecutor(_files.Source, new Device("two"));
        string[] texts = [.. Enumerable.Range(0, 40).Select(i => string.Join(' ', Enumerable.Repeat("red", 1 + i % 20)))];
        var result = await EmbeddingCalibrator.CompareAsync(
            [one, two], texts, new EmbeddingCalibrationOptions { MinRoundTime = TimeSpan.FromMilliseconds(20) }, Ct);

        Assert.Equal((3, 0), (result.Rounds, result.Failures.Count));
        Assert.Equal(["one", "two"], result.Devices.Select(device => device.DeviceId));
        Assert.All(result.Devices, device =>
        {
            Assert.Equal(0, device.Texts % texts.Length);
            Assert.True(device.Duration >= TimeSpan.FromMilliseconds(20) && device.Tokens > device.Texts, device.ToString());
        });
        Assert.True(result.Fastest is null or "one" or "two");
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_device_that_cannot_be_opened_is_reported_and_the_other_one_measured()
    {
        await using var broken = new ProviderExecutor(_files.Source, new Device("broken", fails: true));
        await using var working = new ProviderExecutor(_files.Source, new Device("working"));
        var result = await EmbeddingCalibrator.CompareAsync(
            [broken, working], ["red", "green"], new EmbeddingCalibrationOptions { MinRoundTime = TimeSpan.Zero }, Ct);
        Assert.Null(result.Fastest);
        Assert.Equal("working", Assert.Single(result.Devices).DeviceId);
        Assert.Equal(
            new EmbeddingDeviceStatus("broken", EmbeddingDeviceState.Failed) { Error = EngineMessageCodes.EmbeddingDeviceUnavailable },
            Assert.Single(result.Failures));
    }

    private sealed class Device(string id, bool fails = false) : IExecutionProviderModule
    {
        public string DeviceId => id;

        public bool UsesBatches => true;

        public void Configure(Microsoft.ML.OnnxRuntime.SessionOptions options)
        {
            if (fails)
            {
                throw new NotSupportedException();
            }
        }
    }

    /// <summary>One device as an executor: a provider that has only this device.</summary>
    private sealed class ProviderExecutor(IEmbeddingModelSource source, IExecutionProviderModule device) : IEmbeddingExecutor, IAsyncDisposable
    {
        private readonly OnnxEmbeddingProvider _provider = new(TestModel.Definition, source, new OnnxEmbeddingOptions { Devices = [device] });

        public string DeviceId => device.DeviceId;

        public EmbeddingDeviceInfo Info => device.Info;

        public int MaxConcurrentBatches => 1;

        public ValueTask<IReadOnlyList<EmbeddingResult>> EmbedPassagesAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken = default) =>
            _provider.EmbedAsync(texts, EmbeddingPurpose.Passage, cancellationToken);

        public ValueTask DisposeAsync() => _provider.DisposeAsync();
    }
}
