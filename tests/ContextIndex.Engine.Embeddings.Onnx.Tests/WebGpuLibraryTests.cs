// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Testing;
using Microsoft.ML.OnnxRuntime;

namespace ContextIndex.Engine.Embeddings.Onnx.Tests;

/// <summary>
/// The real WebGPU library on the GPU of this computer. It is no part of the tests: <see cref="Variable"/> has the full path of the file from the
/// package <c>Microsoft.ML.OnnxRuntime.EP.WebGpu</c>. Without it these tests are skipped.
/// </summary>
public sealed class WebGpuLibraryTests : IDisposable
{
    public const string Variable = "CONTEXTINDEX_TEST_WEBGPU_LIBRARY";

    private readonly TestModel _files = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _files.Dispose();

    private static string Library()
    {
        var path = Environment.GetEnvironmentVariable(Variable);
        Assert.SkipWhen(string.IsNullOrEmpty(path), $"{Variable} is not set.");
        return path!;
    }

    /// <summary>The device, and a session fails when the provider leaves an operator to the processor.</summary>
    private sealed class OnlyGpu(IExecutionProviderModule device) : IExecutionProviderModule, IProviderLibraryDevice
    {
        public string DeviceId => device.DeviceId;

        public bool UsesBatches => device.UsesBatches;

        public bool AllowsConcurrentRuns => device.AllowsConcurrentRuns;

        public EmbeddingDeviceTuning? Tuning => device.Tuning;

        public EmbeddingDeviceInfo Info => device.Info;

        public SemaphoreSlim? Turn => ModelSession.TurnOf(device);

        public EmbeddingLibraryTelemetry? CheckLibrary() => null;

        public void Configure(SessionOptions options)
        {
            device.Configure(options);
            options.AddSessionConfigEntry("session.disable_cpu_ep_fallback", "1");
        }
    }

    private sealed class MemoryGraph(byte[] graph) : IModelGraphSource
    {
        public ValueTask<ModelGraphLease?> OpenGraphAsync(
            OnnxEmbeddingModel model, ModelFolderLease folder, string deviceId, CancellationToken cancellationToken = default) =>
            new(new ModelGraphLease(graph, folder.Folder));
    }

    private static async Task AssertVectorsAsync(OnnxEmbeddingProvider provider)
    {
        string[] texts = [.. Enumerable.Range(0, 60).Select(i => string.Join(' ', Enumerable.Repeat(i % 2 == 0 ? "red blue" : "green", 1 + i % 7)))];
        var results = await provider.EmbedAsync(texts, EmbeddingPurpose.Passage, Ct);
        Assert.Equal(EmbeddingDeviceState.Active, Assert.Single(provider.Devices).State);
        foreach (var (text, result) in texts.Zip(results))
        {
            Assert.Null(result.Error);
            Assert.All(TestModel.Expected(text).Zip(result.Vector.ToArray()), pair => Assert.Equal(pair.First, pair.Second, tolerance: 1e-4f));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task The_gpu_computes_the_vectors_of_the_processor(bool inMemory)
    {
        var device = new OnlyGpu(ExecutionProviders.WebGpu(Library()));
        await using var provider = new OnnxEmbeddingProvider(TestModel.Definition, _files.Source, new OnnxEmbeddingOptions
        {
            Devices = [device], Graphs = inMemory ? new MemoryGraph(_files.GraphWithoutWeights()) : null,
        });
        await AssertVectorsAsync(provider);
    }

    /// <summary>Several models in one process, as in an application with two indexes.</summary>
    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task Several_providers_work_at_the_same_time()
    {
        var library = Library();
        await Task.WhenAll(Enumerable.Range(0, 4).Select(i => Task.Run(async () =>
        {
            for (var round = 0; round < 3; round++)
            {
                await using var provider = new OnnxEmbeddingProvider(TestModel.Definition, _files.Source, new OnnxEmbeddingOptions
                {
                    Devices = [ExecutionProviders.WebGpu(library, new WebGpuOptions { Power = (WebGpuPower)(i % 2) })], MaxBatchTokens = 64,
                });
                await AssertVectorsAsync(provider);
            }
        }, Ct)));
    }

    /// <summary>
    /// The provider has one device per process. With <c>adapterIndex</c> it refuses a session for another class instead of computing on the card of the
    /// first one; the module relies on that. Only a computer with one GPU can ask for both classes here.
    /// </summary>
    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_session_for_another_card_is_refused_while_the_first_one_is_open()
    {
        var library = Library();
        OnnxProviderLibraries.Register(WebGpuModule.ProviderName, library);
        Assert.SkipUnless(OnnxProviderLibraries.Devices().Count(device => device.ProviderName == WebGpuModule.ProviderName) == 1, "More than one GPU.");
        var other = ExecutionProviders.Provider(new OnnxProviderTarget("other", WebGpuModule.ProviderName)
        {
            LibraryPath = library, ProviderOptions = new Dictionary<string, string> { ["powerPreference"] = "low-power", ["adapterIndex"] = "0" },
        });
        await using var first = new OnnxEmbeddingProvider(
            TestModel.Definition, _files.Source, new OnnxEmbeddingOptions { Devices = [ExecutionProviders.WebGpu(library)] });
        await first.LoadAsync(Ct);
        await using var second = new OnnxEmbeddingProvider(TestModel.Definition, _files.Source, new OnnxEmbeddingOptions { Devices = [other] });
        var failure = await Assert.ThrowsAsync<EmbeddingException>(() => second.LoadAsync(Ct));
        Assert.Equal(EngineMessageCodes.EmbeddingDeviceUnavailable, failure.ErrorCode);
        await AssertVectorsAsync(first);
    }
}
