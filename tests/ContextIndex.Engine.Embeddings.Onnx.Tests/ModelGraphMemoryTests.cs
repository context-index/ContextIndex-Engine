// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Testing;
using Microsoft.ML.OnnxRuntime;

namespace ContextIndex.Engine.Embeddings.Onnx.Tests;

/// <summary>A graph in memory whose weights stay in the files of the model.</summary>
public sealed class ModelGraphMemoryTests : IDisposable
{
    private readonly TestModel _files = new();
    private int _released;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _files.Dispose();

    /// <summary>Computes on the processor and counts its sessions.</summary>
    private sealed class Device(string id, bool batches = false) : IExecutionProviderModule
    {
        public int Sessions { get; private set; }

        public string DeviceId => id;

        public bool UsesBatches => batches;

        public bool AllowsConcurrentRuns => false;

        public EmbeddingDeviceTuning? Tuning => batches ? null : new EmbeddingDeviceTuning { ParallelBatches = 1 };

        public void Configure(SessionOptions options) => Sessions++;
    }

    private sealed class Release(Action release) : IDisposable
    {
        public void Dispose() => release();
    }

    private sealed class Graphs(Func<string, ModelFolderLease, ModelGraphLease?> open) : IModelGraphSource
    {
        public ValueTask<ModelGraphLease?> OpenGraphAsync(
            OnnxEmbeddingModel model, ModelFolderLease folder, string deviceId, CancellationToken cancellationToken = default) => new(open(deviceId, folder));
    }

    private sealed class Probes(IReadOnlyList<ReadOnlyMemory<float>> stored) : IProbeVectorStore
    {
        public ValueTask<IReadOnlyList<ReadOnlyMemory<float>>?> ReadAsync(string key, CancellationToken cancellationToken = default) => new(stored);

        public ValueTask SaveAsync(string key, IReadOnlyList<ReadOnlyMemory<float>> vectors, CancellationToken cancellationToken = default) => default;
    }

    private ModelGraphLease Lease(ReadOnlyMemory<byte> graph, string folder) => new(graph, folder, new Release(() => _released++));

    private OnnxEmbeddingProvider Provider(OnnxEmbeddingOptions options) => new(TestModel.Definition, _files.Source, options);

    private static async Task<bool> GivesExpectedVectorsAsync(OnnxEmbeddingProvider provider)
    {
        string[] texts = ["red", "blue green red blue", "green blue"];
        var results = await provider.EmbedAsync(texts, EmbeddingPurpose.Query, Ct);
        Assert.All(results, result => Assert.Null(result.Error));
        return texts.Zip(results).All(pair =>
            TestModel.Expected(pair.First).Zip(pair.Second.Vector.ToArray()).All(value => Math.Abs(value.First - value.Second) < 1e-5));
    }

    private Task<OnnxEmbeddingSession> OpenAsync(IModelGraphSource? graphs) => OnnxEmbeddingSession.OpenAsync(
        TestModel.Definition, new ModelFolderLease(_files.Folder), new Device("gpu"),
        EmbeddingTokenizer.Load(Path.Combine(_files.Folder, "tokenizer.json")), graphs, Ct);

    /// <summary>Every session of the device loads it, and the folder of the model stays as it was.</summary>
    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task The_graph_reads_its_weights_from_the_file_of_the_model()
    {
        var before = Directory.GetFiles(_files.Folder);
        var graph = _files.GraphWithoutWeights();
        var device = new Device("gpu", batches: true);
        await using var provider = Provider(new OnnxEmbeddingOptions
        {
            Devices = [device], BatchesPerDevice = 3, Graphs = new Graphs((_, folder) => Lease(graph, folder.Folder)),
        });
        Assert.True(await GivesExpectedVectorsAsync(provider));
        Assert.Equal((3, 1), (device.Sessions, _released));
        Assert.Equal(before, Directory.GetFiles(_files.Folder));

        await using var plain = Provider(new OnnxEmbeddingOptions());
        Assert.Equal(plain.Space.Id, provider.Space.Id);
        Assert.Equal(plain.ProbeKey, provider.ProbeKey);
    }

    /// <summary>The bytes have no weights: with those of another folder the vectors are others.</summary>
    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task The_folder_of_the_lease_decides_about_the_weights()
    {
        using var other = new TestModel(seed: 2);
        var graph = _files.GraphWithoutWeights();
        Assert.Equal(graph, other.GraphWithoutWeights(seed: 2));
        await using var provider = Provider(new OnnxEmbeddingOptions { Graphs = new Graphs((_, _) => Lease(graph, other.Folder)) });
        Assert.False(await GivesExpectedVectorsAsync(provider));
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_part_of_an_array_and_a_graph_with_its_weights_work_too()
    {
        var graph = _files.GraphWithoutWeights();
        byte[] larger = [1, 2, 3, .. graph, 4, 5];
        foreach (var bytes in new[] { larger.AsMemory(3, graph.Length), File.ReadAllBytes(Path.Combine(_files.Folder, "model.onnx")) })
        {
            await using var provider = Provider(new OnnxEmbeddingOptions { Graphs = new Graphs((_, folder) => Lease(bytes, folder.Folder)) });
            Assert.True(await GivesExpectedVectorsAsync(provider));
        }
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_session_of_the_application_loads_it_too()
    {
        using var plain = await OpenAsync(null);
        using var session = await OpenAsync(new Graphs((_, folder) => Lease(_files.GraphWithoutWeights(), folder.Folder)));
        Assert.Equal(1, _released);
        Assert.Equal(1, EmbeddingProbes.Compare(plain.ComputeProbes(Ct)!, session.ComputeProbes(Ct)!), 6);
    }

    public enum Failure
    {
        Damaged,
        NoWeights,
        NoFolder,
    }

    [Theory]
    [InlineData(Failure.Damaged, nameof(OnnxRuntimeException))]
    [InlineData(Failure.NoWeights, nameof(OnnxRuntimeException))]
    [InlineData(Failure.NoFolder, nameof(DirectoryNotFoundException))]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_graph_that_cannot_be_loaded_fails_the_device_and_the_next_one_is_tried(Failure failure, string error)
    {
        var graph = failure == Failure.Damaged ? "no graph"u8.ToArray() : _files.GraphWithoutWeights();
        var weights = failure == Failure.NoFolder
            ? Path.Combine(_files.Root, "missing")
            : failure == Failure.NoWeights ? Directory.CreateDirectory(Path.Combine(_files.Root, "empty")).FullName : _files.Folder;
        await using var provider = Provider(new OnnxEmbeddingOptions
        {
            Devices = [new Device("gpu"), ExecutionProviders.Cpu], Graphs = new Graphs((device, _) => device == "gpu" ? Lease(graph, weights) : null),
        });
        Assert.True(await GivesExpectedVectorsAsync(provider));
        Assert.Equal((EmbeddingDeviceState.Failed, error), (provider.Devices[0].State, provider.Devices[0].Error));
        Assert.Equal(EmbeddingDeviceState.Active, provider.Devices[1].State);
        Assert.Equal(1, _released);
    }

    /// <summary>A device that is opened a second time gets the graph that was compared, not the file of the model.</summary>
    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_deviating_device_is_opened_again_with_the_same_bytes()
    {
        IReadOnlyList<ReadOnlyMemory<float>> stored;
        using (var maker = await OpenAsync(null))
        {
            stored = maker.ComputeProbes(Ct)!;
        }
        using var other = new TestModel(seed: 2);
        var graph = _files.GraphWithoutWeights();
        var device = new Device("a");
        await using var provider = Provider(new OnnxEmbeddingOptions
        {
            Devices = [device, new Device("b")], ProbeVectors = new Probes(stored), DeviceVectors = DeviceVectorPolicies.UseAndMarkBelow(0.99),
            Graphs = new Graphs((_, _) => Lease(graph, other.Folder)),
        });
        Assert.False(await GivesExpectedVectorsAsync(provider));
        Assert.Equal((2, 2), (device.Sessions, _released));
        Assert.Equal(EmbeddingDeviceState.Active, provider.Devices[0].State);
    }

    [Fact]
    public void A_lease_needs_bytes_and_a_full_path()
    {
        var graph = new byte[] { 1 };
        Assert.Throws<ArgumentException>("graph", () => new ModelGraphLease(ReadOnlyMemory<byte>.Empty, _files.Folder));
        Assert.Throws<ArgumentNullException>("weightsFolder", () => new ModelGraphLease(graph, null!));
        Assert.Throws<ArgumentException>("weightsFolder", () => new ModelGraphLease(graph, "models"));
        var lease = Lease(graph, _files.Folder);
        Assert.Equal(_files.Folder, lease.Path);
        lease.Dispose();
        lease.Dispose();
        Assert.Equal(1, _released);
    }
}
