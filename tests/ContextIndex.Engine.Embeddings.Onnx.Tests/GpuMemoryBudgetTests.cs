// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Events;
using ContextIndex.Engine.Resources;
using ContextIndex.Engine.Testing;
using Microsoft.ML.OnnxRuntime;

namespace ContextIndex.Engine.Embeddings.Onnx.Tests;

/// <summary>The embedding model in a shared GPU memory budget, with made-up devices that compute on the processor.</summary>
public sealed class GpuMemoryBudgetTests : IDisposable
{
    private const long Memory = 1L << 20;

    private static readonly GpuAdapter Gpu = new("gpu-a", "A") { MemoryBytes = 8L << 30 };

    private readonly TestModel _files = new();
    private readonly GpuMemoryBudget _budget = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _files.Dispose();

    private sealed class Card(EmbeddingDeviceKind kind = EmbeddingDeviceKind.Gpu) : IExecutionProviderModule
    {
        public string DeviceId => "a";

        public bool UsesBatches => false;

        public EmbeddingDeviceInfo Info { get; } = new(kind) { GpuId = kind == EmbeddingDeviceKind.Gpu ? "gpu-a" : null, MemoryBytes = 8L << 30 };

        public void Configure(SessionOptions options)
        {
        }
    }

    private OnnxEmbeddingProvider Provider(IExecutionProviderModule device) => new(TestModel.Definition, _files.Source, new OnnxEmbeddingOptions
    {
        Devices = [device], GpuMemory = _budget, MemoryBudgetBytes = Memory,
    });

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_loaded_model_is_counted_until_it_leaves_and_the_check_before_the_load_says_the_same()
    {
        await using var provider = Provider(new Card());
        _budget.SetMaxBytes(Gpu.Id, 1);

        var before = Assert.Single(await provider.CheckGpuMemoryAsync(Ct));
        Assert.Equal((Gpu.Id, false), (before.GpuId, before.Fits));
        Assert.Empty(_budget.GetUsage(Gpu).Models);
        await provider.LoadAsync(Ct);

        var usage = _budget.GetUsage(Gpu);
        Assert.Equal(before.RequiredBytes, usage.EstimatedBytes);
        Assert.All(usage.Models, model => Assert.Equal((ModelKind.Embedding, TestModel.Definition.Id), (model.Kind, model.Model)));
        Assert.Equal(0, Assert.Single(await provider.CheckGpuMemoryAsync(Ct)).RequiredBytes);

        Assert.True(provider.Unload());
        Assert.Empty(_budget.GetUsage(Gpu).Models);
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task The_processor_is_not_counted()
    {
        await using var provider = Provider(new Card(EmbeddingDeviceKind.Cpu));

        Assert.Empty(await provider.CheckGpuMemoryAsync(Ct));
        await provider.LoadAsync(Ct);

        Assert.Empty(_budget.GetUsage(Gpu).Models);
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_single_session_is_counted_until_it_is_disposed()
    {
        var source = _files.Source;
        using var folder = await source.OpenModelAsync(TestModel.Definition.Id, Ct);
        var tokenizer = EmbeddingTokenizer.Load(Path.Combine(folder!.Folder, TestModel.Definition.TokenizerFile), TestModel.Definition.TokenizerIds);

        var session = await OnnxEmbeddingSession.OpenCountedAsync(TestModel.Definition, folder, new Card(), tokenizer, null, _budget, Ct);
        Assert.True(_budget.GetUsage(Gpu).EstimatedBytes > 0);
        session.Dispose();

        Assert.Empty(_budget.GetUsage(Gpu).Models);
    }
}
