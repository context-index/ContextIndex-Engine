// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Events;
using ContextIndex.Engine.Searching;
using ContextIndex.Engine.Storage;
using ContextIndex.Engine.Testing;

namespace ContextIndex.Engine.Embeddings.Onnx.Tests;

/// <summary>Pooling and normalisation.</summary>
public sealed class PoolingTests
{
    // Two texts of padded length 3 with 2 dimensions; the second one has 2 real tokens.
    private static readonly float[] States = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 100, 100];

    [Theory]
    [InlineData(EmbeddingPooling.Cls, 0, 3, 1, 2)]
    [InlineData(EmbeddingPooling.LastToken, 0, 3, 5, 6)]
    [InlineData(EmbeddingPooling.LastToken, 1, 2, 9, 10)]
    [InlineData(EmbeddingPooling.Mean, 0, 3, 3, 4)]
    [InlineData(EmbeddingPooling.Mean, 1, 2, 8, 9)]
    public void Padding_never_reaches_the_vector(EmbeddingPooling pooling, int row, int tokens, float x, float y) =>
        Assert.Equal([x, y], PoolingMath.Pool(pooling, States, row, 3, tokens, 2));

    [Fact]
    public void Vectors_are_cut_before_they_are_normalised()
    {
        var vector = PoolingMath.Finish([3, 4, 12], 2, EmbeddingNormalization.L2)!;
        Assert.Equal(0.6f, vector[0], 5);
        Assert.Equal(0.8f, vector[1], 5);
        Assert.Equal([3f, 4f], PoolingMath.Finish([3, 4, 12], 2, EmbeddingNormalization.None)!);
        Assert.Null(PoolingMath.Finish([0, 0], 2, EmbeddingNormalization.L2));
        Assert.Null(PoolingMath.Finish([1, float.NaN], 2, EmbeddingNormalization.None));
        Assert.Null(PoolingMath.Finish([1, float.PositiveInfinity], 2, EmbeddingNormalization.L2));
    }

    [Fact]
    public void The_output_must_fit_the_pooling()
    {
        Assert.Equal("last_hidden_state", ModelSession.SelectOutput(EmbeddingPooling.Mean, ["sentence_embedding", "last_hidden_state"]));
        Assert.Equal("token_embeddings", ModelSession.SelectOutput(EmbeddingPooling.Cls, ["token_embeddings"]));
        Assert.Equal("sentence_embedding", ModelSession.SelectOutput(EmbeddingPooling.Model, ["last_hidden_state", "sentence_embedding"]));
        Assert.Throws<InvalidDataException>(() => ModelSession.SelectOutput(EmbeddingPooling.Model, ["last_hidden_state"]));
        Assert.Throws<InvalidDataException>(() => ModelSession.SelectOutput(EmbeddingPooling.Mean, ["logits"]));
    }
}

/// <summary>The memory budget of the inferences.</summary>
public sealed class MemoryGateTests
{
    [Fact]
    public async Task Waiting_inferences_start_in_order_when_memory_is_returned()
    {
        var gate = new MemoryGate(10);
        var first = await gate.EnterAsync(6, default);
        var large = gate.EnterAsync(50, default).AsTask();
        var small = gate.EnterAsync(1, default).AsTask();
        // The small one would fit, but it does not overtake the large one.
        Assert.False(large.IsCompleted);
        Assert.False(small.IsCompleted);
        first.Dispose();
        first.Dispose();
        using (await large)
        {
            Assert.False(small.IsCompleted);
        }
        (await small).Dispose();
        Assert.Equal(10, gate.Peak);
    }

    [Fact]
    public async Task A_cancelled_wait_takes_no_memory_and_does_not_block_the_next_one()
    {
        var gate = new MemoryGate(10);
        var first = await gate.EnterAsync(5, default);
        using var cancel = new CancellationTokenSource();
        var cancelled = gate.EnterAsync(10, cancel.Token).AsTask();
        var next = gate.EnterAsync(5, default).AsTask();
        Assert.False(next.IsCompleted);
        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled);
        (await next).Dispose();
        first.Dispose();
        (await gate.EnterAsync(10, default)).Dispose();
    }
}

/// <summary>The JSON files with speeds and hardware profiles.</summary>
public sealed class JsonStoreTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("ci-engine-json-").FullName;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static SpeedSample Sample(int chunks, double seconds, string device = "cpu") =>
        new("m", device, 4, chunks, chunks * 10, TimeSpan.FromSeconds(seconds));

    [Fact]
    public async Task Samples_add_up_per_device_and_survive_a_new_instance()
    {
        var path = Path.Combine(_folder, "new", "speeds.json");
        var store = new JsonSpeedSampleStore(path);
        Assert.Empty(await store.ReadAsync(Ct));
        await store.RecordAsync(Sample(100, 2), Ct);
        await store.RecordAsync(Sample(100, 3), Ct);
        await store.RecordAsync(Sample(50, 1, "cuda:0"), Ct);
        var read = await new JsonSpeedSampleStore(path).ReadAsync(Ct);
        Assert.Equal(2, read.Count);
        Assert.Equal(40, read.Single(m => m.DeviceId == "cpu").ChunksPerSecond, 6);
    }

    [Fact]
    public async Task Old_samples_lose_weight()
    {
        var store = new JsonSpeedSampleStore(Path.Combine(_folder, "speeds.json"));
        await store.RecordAsync(Sample(20_000, 2_000), Ct);
        await store.RecordAsync(Sample(10_000, 100), Ct);
        var measurement = Assert.Single(await store.ReadAsync(Ct));
        Assert.Equal(20_000, measurement.Chunks, 3);
        Assert.Equal(1_100, measurement.Seconds, 3);
        await store.RecordAsync(Sample(30_000, 300), Ct);
        Assert.Equal(100, Assert.Single(await store.ReadAsync(Ct)).ChunksPerSecond, 3);
    }

    [Theory]
    [InlineData("")]
    [InlineData("{ damaged")]
    [InlineData("{}")]
    [InlineData("[null]")]
    public async Task A_damaged_file_counts_as_empty_and_is_replaced(string content)
    {
        var path = Path.Combine(_folder, "hardware.json");
        await File.WriteAllTextAsync(path, content, Ct);
        var store = new JsonHardwareProfileStore(path);
        Assert.Empty(await store.ReadAsync(Ct));
        var profile = new HardwareProfile("m")
        {
            LogicalProcessors = 8, Devices = [new EmbeddingDeviceStatus("cuda:0", EmbeddingDeviceState.Failed) { Error = "DllNotFoundException" }],
        };
        await store.SaveAsync(profile with { LogicalProcessors = 4 }, Ct);
        await store.SaveAsync(profile, Ct);
        var read = Assert.Single(await store.ReadAsync(Ct));
        Assert.Equal(8, read.LogicalProcessors);
        Assert.Equal(profile.Devices, read.Devices);
        Assert.Equal([path], Directory.GetFiles(_folder));
    }

    [Fact]
    public async Task Writes_at_the_same_time_lose_nothing()
    {
        var store = new JsonSpeedSampleStore(Path.Combine(_folder, "speeds.json"));
        await Task.WhenAll(Enumerable.Range(0, 50).Select(_ => store.RecordAsync(Sample(1, 1), Ct).AsTask()));
        Assert.Equal(50, Assert.Single(await store.ReadAsync(Ct)).Chunks);
    }
}

/// <summary>Passages in a store, embedded by the real provider and found by meaning.</summary>
public sealed class SemanticSearchTests : StoreTestBase<InMemoryStoreFactory>
{
    /// <summary>Stands in for the model installer, which implements the same port.</summary>
    private sealed class FakeModelSource(string? folder) : IEmbeddingModelSource
    {
        public List<string> Asked { get; } = [];

        public ValueTask<string?> FindModelFolderAsync(string modelId, CancellationToken cancellationToken = default)
        {
            Asked.Add(modelId);
            return ValueTask.FromResult(folder);
        }
    }

    private sealed class Device(string id) : IExecutionProviderModule
    {
        public string DeviceId => id;

        public bool UsesBatches => false;

        public void Configure(Microsoft.ML.OnnxRuntime.SessionOptions options)
        {
        }
    }

    /// <summary>The devices named "other" run a model with other vectors, like a GPU with a faulty driver.</summary>
    private static OnnxEmbeddingProvider WithProbes(TestModel files, IProbeVectorStore probes, params string[] devices) =>
        new(TestModel.Definition, files.Source, new OnnxEmbeddingOptions
        {
            ProbeVectors = probes,
            Devices = [.. devices.Select(id => new Device(id))],
            OpenSession = (module, path) => OnnxEmbeddingProvider.OpenSession(
                module, module.DeviceId == "other" ? Path.Combine(Path.GetDirectoryName(path)!, "other.onnx") : path),
        });

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task The_folder_of_a_model_comes_from_the_model_source()
    {
        using var files = new TestModel();
        var source = new FakeModelSource(files.Folder);
        await using var provider = new OnnxEmbeddingProvider(TestModel.Definition, source);
        await provider.LoadAsync(Ct);
        Assert.Equal([TestModel.Id], source.Asked);

        await using var missing = new OnnxEmbeddingProvider(TestModel.Definition, new FakeModelSource(null));
        Assert.Equal(EngineMessageCodes.EmbeddingModelMissing, (await Assert.ThrowsAsync<EmbeddingException>(() => missing.LoadAsync(Ct))).ErrorCode);
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_device_that_does_not_fit_the_stored_vectors_is_refused()
    {
        using var files = new TestModel();
        files.WriteGraph("other.onnx", TestGraph.Plain, seed: 2);
        var store = await OpenStoreAsync();
        var probes = new StoreProbeVectors(store);
        await using (var first = WithProbes(files, probes, "good"))
        {
            Assert.Null(await probes.ReadAsync(first.ProbeKey, Ct));
            await first.LoadAsync(Ct);
            Assert.Equal([4, 4, 4], (await probes.ReadAsync(first.ProbeKey, Ct))!.Select(vector => vector.Length));
        }

        // The next device takes over; without one the load fails with the code.
        await using var fallback = WithProbes(files, probes, "other", "good");
        await fallback.LoadAsync(Ct);
        Assert.Equal([EmbeddingDeviceState.Inconsistent, EmbeddingDeviceState.Active], fallback.Devices.Select(device => device.State));
        Assert.Equal(EngineMessageCodes.EmbeddingDeviceMismatch, fallback.Devices[0].Error);

        await using var refused = WithProbes(files, probes, "other");
        var exception = await Assert.ThrowsAsync<EmbeddingException>(() => refused.LoadAsync(Ct));
        Assert.Equal(EngineMessageCodes.EmbeddingDeviceMismatch, exception.ErrorCode);
        Assert.Equal("other", exception.EngineMessage.Args["Device"]);

        // The host gives up the old vectors on purpose.
        await probes.RemoveAsync(refused.ProbeKey, Ct);
        await refused.LoadAsync(Ct);
        Assert.NotNull(await probes.ReadAsync(refused.ProbeKey, Ct));
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_small_difference_of_a_device_is_accepted()
    {
        using var files = new TestModel();
        var probes = new StoreProbeVectors(await OpenStoreAsync());
        await using var first = WithProbes(files, probes, "good");
        await first.LoadAsync(Ct);
        var stored = (await probes.ReadAsync(first.ProbeKey, Ct))!;
        await probes.SaveAsync(first.ProbeKey, [.. stored.Select(vector => (ReadOnlyMemory<float>)vector.ToArray().Select(value => value + 0.01f).ToArray())], Ct);
        await using var second = WithProbes(files, probes, "good");
        await second.LoadAsync(Ct);
        Assert.Equal(EmbeddingDeviceState.Active, Assert.Single(second.Devices).State);
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_read_only_store_is_compared_but_not_written()
    {
        using var files = new TestModel();
        await (await OpenStoreAsync()).DisposeAsync();
        var store = await OpenStoreAsync(mode: StoreOpenMode.ReadOnly);
        var probes = new StoreProbeVectors(store);
        await using var provider = WithProbes(files, probes, "good");
        await provider.LoadAsync(Ct);
        Assert.Null(await probes.ReadAsync(provider.ProbeKey, Ct));
    }

    [Theory]
    [InlineData("not base64")]
    [InlineData("AAA=")]
    [InlineData("AACAPw==;")]
    public async Task Damaged_probe_vectors_count_as_missing(string value)
    {
        var store = await OpenStoreAsync();
        await store.SetMetaAsync("engine.probe-vectors.k", value, Ct);
        Assert.Null(await new StoreProbeVectors(store).ReadAsync("k", Ct));
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task Embedded_passages_are_found_by_their_vector()
    {
        using var files = new TestModel();
        await using var provider = new OnnxEmbeddingProvider(TestModel.Definition, files.Source);
        var store = await OpenStoreAsync();
        await WriteAsync(store, Doc("red", "red red"), Doc("green", "green green"), Doc("bad", TestModel.FailingWord));
        var events = new RecordingEventSink();
        var runId = Guid.NewGuid();

        var run = await new CollectionEmbedder(store, provider, new CollectionEmbedderOptions { Events = events }).RunAsync(CollectionA, runId, Ct);

        Assert.Equal((2L, 1L), (run.Embedded, run.Failed));
        Assert.Equal(EngineMessageCodes.EmbeddingTextFailed, run.FirstError!.Code);
        var measured = Assert.Single(events.OfType<StageMeasured>());
        Assert.Equal((EngineStage.Embed, 2L, MeasuredUnit.Chunks, (Guid?)runId), (measured.Stage, measured.Count, measured.Unit, measured.RunId));
        Assert.True(measured.Duration > TimeSpan.Zero);

        using var searcher = new HybridSearcher(store, new HybridSearchOptions { EmbedderFor = _ => provider.ToQueryEmbedder() });
        var result = await searcher.SearchAsync(new SearchQuery("green", [CollectionA], SearchMode.Semantic), Ct);
        Assert.Equal("green", result.Hits[0].Citation.Passage.DocumentKey);
        Assert.Equal(2, result.Hits.Count);
        Assert.Empty(result.Warnings);
    }
}
