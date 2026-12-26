// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Events;
using ContextIndex.Engine.Resources;
using ContextIndex.Engine.Testing;
using Microsoft.ML.OnnxRuntime;

namespace ContextIndex.Engine.Embeddings.Onnx.Tests;

/// <summary>The resource budget in the embedding pool, with real inference over the tiny generated model.</summary>
public sealed class ResourceBudgetTests : IDisposable
{
    /// <summary>The estimated memory of one inference of a text of three words (five tokens).</summary>
    private static readonly long Cost = MemoryGate.Estimate(1, 5, TestModel.Dimensions);

    private readonly TestModel _files = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _files.Dispose();

    private OnnxEmbeddingProvider Provider(OnnxEmbeddingOptions options) => new(TestModel.Definition, _files.Source, options);

    private static string[] Texts(int count) =>
        [.. Enumerable.Range(0, count).Select(i => (i % 3) switch { 0 => "red green blue", 1 => "blue red green", _ => "green blue red" })];

    private static void AssertVectors(IReadOnlyList<string> texts, IReadOnlyList<EmbeddingResult> results)
    {
        Assert.Equal(texts.Count, results.Count);
        for (var i = 0; i < texts.Count; i++)
        {
            Assert.Null(results[i].Error);
            var expected = TestModel.Expected(texts[i]);
            for (var d = 0; d < expected.Length; d++)
            {
                Assert.Equal(expected[d], results[i].Vector.Span[d], tolerance: 1e-5f);
            }
        }
    }

    /// <summary>A device that runs on the processor but has another id than it, so the provider counts it as a GPU.</summary>
    private sealed class OtherDevice : IExecutionProviderModule
    {
        public string DeviceId => "batch:0";

        public bool UsesBatches => true;

        public void Configure(SessionOptions options)
        {
        }
    }

    /// <summary>Tells when a wait does not complete at once.</summary>
    private sealed class RecordingBudget(IResourceBudget inner) : IResourceBudget
    {
        private TaskCompletionSource _waiting = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Waiting => Volatile.Read(ref _waiting).Task;

        public void ResetWaiting() => Volatile.Write(ref _waiting, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));

        public ResourceLimits GetLimits(WorkKind kind) => inner.GetLimits(kind);

        public ValueTask WaitAsync(WorkKind kind, CancellationToken cancellationToken = default)
        {
            var wait = inner.WaitAsync(kind, cancellationToken);
            if (!wait.IsCompleted)
            {
                Volatile.Read(ref _waiting).TrySetResult();
            }
            return wait;
        }
    }

    /// <summary>Time that passes by itself at every look, and by every short wait; so a step takes time and a rest ends at once.</summary>
    private sealed class SteppingTime : TimeProvider
    {
        private long _now;
        private long _rested;

        public TimeSpan Rested => new(Interlocked.Read(ref _rested));

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => Interlocked.Add(ref _now, TimeSpan.FromSeconds(1).Ticks);

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            if (dueTime <= TimeSpan.Zero || dueTime > TimeSpan.FromSeconds(1))
            {
                return System.CreateTimer(callback, state, dueTime, period);
            }
            Interlocked.Add(ref _rested, dueTime.Ticks);
            Interlocked.Add(ref _now, dueTime.Ticks);
            return System.CreateTimer(callback, state, TimeSpan.Zero, period);
        }
    }

    [Theory]
    [InlineData(EmbeddingPurpose.Passage, true)]
    [InlineData(EmbeddingPurpose.Query, false)]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_limit_of_the_computing_time_rests_the_processor_for_passages_only(EmbeddingPurpose purpose, bool rests)
    {
        var budget = new ResourceBudget();
        budget.SetLimits(WorkKind.Embedding, new ResourceLimits { MaxCpuTimePercent = 5 });
        var time = new SteppingTime();
        await using var provider = Provider(new OnnxEmbeddingOptions { Budget = budget, TimeProvider = time, Devices = [ExecutionProviders.Cpu] });
        var texts = Texts(3);
        for (var call = 0; call < 3; call++)
        {
            AssertVectors(texts, await provider.EmbedAsync(texts, purpose, Ct).AsTask().WaitAsync(TimeSpan.FromSeconds(60), Ct));
        }
        Assert.Equal(rests, time.Rested > TimeSpan.Zero);
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task The_default_budget_gives_the_same_vectors_inferences_and_batch_size()
    {
        string[] texts = [.. Texts(300), "red", "blue green red blue"];

        async Task<(string Vectors, long Inferences, int BatchSize)> RunAsync(IResourceBudget? budget)
        {
            var options = new OnnxEmbeddingOptions { Parallelism = 4 };
            await using var provider = Provider(budget is null ? options : options with { Budget = budget });
            var passages = await provider.EmbedAsync(texts, EmbeddingPurpose.Passage, Ct);
            var query = await provider.EmbedAsync(["red green"], EmbeddingPurpose.Query, Ct);
            var vectors = string.Join(';', passages.Concat(query).Select(result => string.Join(',', result.Vector.ToArray()) + "/" + result.Tokens));
            return (vectors, provider.Memory.Entries, provider.PreferredBatchSize);
        }

        var without = await RunAsync(null);
        Assert.Equal(without, await RunAsync(new ResourceBudget()));
        Assert.Equal(without, await RunAsync(UnlimitedResourceBudget.Instance));
        // The processor gets one text per inference.
        Assert.Equal(texts.Length + 1, without.Inferences);
        Assert.Equal(64, without.BatchSize);
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_thread_limit_bounds_the_inferences_at_the_same_time()
    {
        var budget = new ResourceBudget();
        budget.SetLimits(WorkKind.Embedding, new ResourceLimits { MaxThreads = 2, Background = true });
        await using var provider = Provider(new OnnxEmbeddingOptions { Parallelism = 8, Budget = budget });
        var texts = Texts(400);

        AssertVectors(texts, await provider.EmbedAsync(texts, EmbeddingPurpose.Passage, Ct));
        Assert.InRange(provider.Memory.Peak, Cost, 2 * Cost);
        Assert.Equal(texts.Length, provider.Memory.Entries);
        // The size of the pages the engine asks for stays that of the options.
        Assert.Equal(128, provider.PreferredBatchSize);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_memory_limit_bounds_the_working_memory_and_a_larger_text_still_runs(bool batches)
    {
        var limit = 2 * MemoryGate.Estimate(1, 16, TestModel.Dimensions);
        var budget = new ResourceBudget();
        budget.SetLimits(WorkKind.Embedding, new ResourceLimits { MaxMemoryBytes = limit });
        await using var provider = Provider(new OnnxEmbeddingOptions
        {
            Parallelism = 8, Budget = budget, Devices = [batches ? new OtherDevice() : ExecutionProviders.Cpu],
        });
        string[] texts = [.. Enumerable.Repeat("red green", 300), string.Join(' ', Enumerable.Repeat("red", 30))];

        AssertVectors(texts, await provider.EmbedAsync(texts, EmbeddingPurpose.Passage, Ct));
        Assert.InRange(provider.Memory.Peak, 1, limit);
        Assert.Equal(1L << 30, provider.Memory.Budget);
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task Without_the_GPU_only_the_processor_works_until_the_GPU_is_allowed_again()
    {
        var budget = new ResourceBudget();
        budget.SetLimits(WorkKind.Embedding, new ResourceLimits { AllowGpu = false });
        await using var provider = Provider(new OnnxEmbeddingOptions { Devices = [new OtherDevice()], Budget = budget });
        var texts = Texts(20);

        AssertVectors(texts, await provider.EmbedAsync(texts, EmbeddingPurpose.Passage, Ct));
        Assert.Equal(["cpu"], provider.Devices.Select(device => device.DeviceId));
        var loaded = provider.Devices;
        AssertVectors(texts, await provider.EmbedAsync(texts, EmbeddingPurpose.Passage, Ct));
        Assert.Same(loaded, provider.Devices);

        budget.SetLimits(WorkKind.Embedding, ResourceLimits.None);
        AssertVectors(texts, await provider.EmbedAsync(texts, EmbeddingPurpose.Query, Ct));
        Assert.Equal(["batch:0"], provider.Devices.Select(device => device.DeviceId));
        Assert.Equal(EmbeddingDeviceState.Active, provider.Devices[0].State);

        // A provider with the processor only is not loaded again.
        await using var processor = Provider(new OnnxEmbeddingOptions { Budget = budget });
        await processor.LoadAsync(Ct);
        var first = processor.Devices;
        budget.SetLimits(WorkKind.Embedding, new ResourceLimits { AllowGpu = false });
        AssertVectors(texts, await processor.EmbedAsync(texts, EmbeddingPurpose.Passage, Ct));
        Assert.Same(first, processor.Devices);
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_model_the_budget_moves_to_other_devices_reports_its_unload()
    {
        var budget = new ResourceBudget();
        var sink = new ContentScanningEventSink(_files.Root);
        await using var provider = Provider(new OnnxEmbeddingOptions { Devices = [new OtherDevice()], Budget = budget, Events = sink });
        await provider.LoadAsync(Ct);
        budget.SetLimits(WorkKind.Embedding, new ResourceLimits { AllowGpu = false });
        await provider.LoadAsync(Ct);

        Assert.Equal(3, sink.Events.Count);
        Assert.True(Assert.IsType<ModelLoadMeasured>(sink.Events[0]).UsesGpu);
        Assert.Equal(ModelUnloadReason.Requested, Assert.IsType<ModelUnloaded>(sink.Events[1]).Reason);
        Assert.False(Assert.IsType<ModelLoadMeasured>(sink.Events[2]).UsesGpu);
        Assert.Empty(sink.Findings);
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_pause_holds_passages_before_their_next_inference_and_never_queries()
    {
        var budget = new ResourceBudget();
        var recording = new RecordingBudget(budget);
        await using var provider = Provider(new OnnxEmbeddingOptions { Parallelism = 2, Budget = recording });
        await provider.LoadAsync(Ct);
        var texts = Texts(50);
        budget.Pause(WorkKind.Embedding);

        AssertVectors(["red"], await provider.EmbedAsync(["red"], EmbeddingPurpose.Query, Ct));
        var passages = provider.EmbedAsync(texts, EmbeddingPurpose.Passage, Ct).AsTask();
        await recording.Waiting.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        Assert.False(passages.IsCompleted);
        Assert.Equal(1, provider.Memory.Entries);

        budget.Resume(WorkKind.Embedding);
        AssertVectors(texts, await passages.WaitAsync(TimeSpan.FromSeconds(30), Ct));
        Assert.Equal(1 + texts.Length, provider.Memory.Entries);
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task Cancelling_a_paused_call_ends_it_and_the_provider_stays_usable()
    {
        var budget = new ResourceBudget();
        var recording = new RecordingBudget(budget);
        await using var provider = Provider(new OnnxEmbeddingOptions { Parallelism = 2, Budget = recording });
        var texts = Texts(30);
        budget.Pause(WorkKind.Embedding);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);

        var call = provider.EmbedAsync(texts, EmbeddingPurpose.Passage, cancel.Token).AsTask();
        await recording.Waiting.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call.WaitAsync(TimeSpan.FromSeconds(30), Ct));
        Assert.Equal(0, provider.Memory.Entries);

        budget.Resume(WorkKind.Embedding);
        AssertVectors(texts, await provider.EmbedAsync(texts, EmbeddingPurpose.Passage, Ct));
    }
}
