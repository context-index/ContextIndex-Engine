// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Events;
using ContextIndex.Engine.Testing;

namespace ContextIndex.Engine.Embeddings.Onnx.Tests;

/// <summary>Every load and unload of the embedding model is reported, with why, and never with a path, a file name or a text.</summary>
public sealed class OnnxEventTests : IDisposable
{
    /// <summary>In the texts and in the name of a missing model file. Not a hexadecimal digit, so no Guid contains it.</summary>
    private const string Marker = "QX7Z";

    private readonly TestModel _files = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _files.Dispose();

    [Fact]
    public void The_package_has_no_event_types_of_its_own()
    {
        Assert.Empty(EngineEventContract.EventTypes(typeof(OnnxEmbeddingProvider).Assembly));
        Assert.Empty(EngineEventContract.FindViolations(typeof(OnnxEmbeddingProvider).Assembly));
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task Loads_and_unloads_are_reported_with_their_reason_and_without_content()
    {
        var sink = new ContentScanningEventSink(Marker, _files.Root);
        var time = new ManualTime();
        var provider = new OnnxEmbeddingProvider(
            TestModel.Definition, _files.Source, new OnnxEmbeddingOptions { Events = sink, UnloadAfter = TimeSpan.FromMinutes(5), TimeProvider = time });
        await provider.EmbedAsync([$"red {Marker}", $"{Marker} blue"], EmbeddingPurpose.Passage, Ct);
        await provider.EmbedAsync([$"green {Marker}"], EmbeddingPurpose.Query, Ct);
        time.Advance(TimeSpan.FromMinutes(5));
        await provider.LoadAsync(Ct);
        Assert.True(provider.Unload());
        await provider.LoadAsync(Ct);
        await provider.DisposeAsync();

        var events = sink.Events;
        Assert.Equal(
            ["Loaded", "Idle", "Loaded", "Requested", "Loaded", "Disposed"],
            events.Select(e => e switch
            {
                ModelLoadMeasured load => load.Outcome.ToString(),
                ModelUnloaded unload => unload.Reason.ToString(),
                _ => e.GetType().Name,
            }));
        var loaded = Assert.IsType<ModelLoadMeasured>(events[0]);
        Assert.Equal((ModelKind.Embedding, 1, false, null), (loaded.Kind, loaded.Devices, loaded.UsesGpu, loaded.ErrorCode));
        Assert.All(events.OfType<ModelUnloaded>(), unloaded => Assert.Equal(ModelKind.Embedding, unloaded.Kind));
        Assert.Empty(sink.Findings);
    }

    [Fact]
    public async Task A_failed_load_is_reported_with_its_code_only()
    {
        var sink = new ContentScanningEventSink(Marker, _files.Root);
        await using var provider = new OnnxEmbeddingProvider(
            TestModel.Definition with { ModelFile = $"{Marker}-missing.onnx" }, _files.Source, new OnnxEmbeddingOptions { Events = sink });
        await Assert.ThrowsAsync<EmbeddingException>(() => provider.LoadAsync(Ct));
        var failed = Assert.IsType<ModelLoadMeasured>(Assert.Single(sink.Events));
        Assert.Equal(
            (ModelKind.Embedding, ModelLoadOutcome.Failed, 0, EngineMessageCodes.EmbeddingModelMissing),
            (failed.Kind, failed.Outcome, failed.Devices, failed.ErrorCode));
        Assert.Empty(sink.Findings);
    }
}
