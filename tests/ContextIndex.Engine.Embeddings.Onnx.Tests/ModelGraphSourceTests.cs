// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Hardware;
using ContextIndex.Engine.Testing;
using Microsoft.ML.OnnxRuntime;

namespace ContextIndex.Engine.Embeddings.Onnx.Tests;

/// <summary>A graph file of the application for one device: when it is asked for, how long it is held, and what a failure does.</summary>
public sealed class ModelGraphSourceTests : IDisposable
{
    private readonly TestModel _files = new();
    private readonly string _cache = Directory.CreateTempSubdirectory("ci-engine-graphs-").FullName;

    /// <summary>What happened, in order: "ask", "open" and "release", each with the device.</summary>
    private readonly List<string> _log = [];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Original => Path.Combine(_files.Folder, "model.onnx");

    public void Dispose()
    {
        _files.Dispose();
        Directory.Delete(_cache, recursive: true);
    }

    private sealed class Device(string id, bool batches = false, bool concurrent = true) : IExecutionProviderModule
    {
        public string DeviceId => id;

        public bool UsesBatches => batches;

        public bool AllowsConcurrentRuns => concurrent;

        public void Configure(SessionOptions options)
        {
        }
    }

    private sealed class Release(Action release) : IDisposable
    {
        public void Dispose() => release();
    }

    private sealed class Graphs(List<string> log, Func<string, CancellationToken, ModelGraphLease?> open) : IModelGraphSource
    {
        public async ValueTask<ModelGraphLease?> OpenGraphAsync(
            OnnxEmbeddingModel model, ModelFolderLease folder, string deviceId, CancellationToken cancellationToken = default)
        {
            log.Add("ask " + deviceId);
            Assert.Equal(TestModel.Definition, model);
            Assert.True(File.Exists(Path.Combine(folder.Folder, model.ModelFile)));
            await Task.Yield();
            return open(deviceId, cancellationToken);
        }
    }

    private sealed class MemoryProbes : IProbeVectorStore
    {
        public Dictionary<string, IReadOnlyList<ReadOnlyMemory<float>>> Vectors { get; } = [];

        public ValueTask<IReadOnlyList<ReadOnlyMemory<float>>?> ReadAsync(string key, CancellationToken cancellationToken = default) =>
            new(Vectors.GetValueOrDefault(key));

        public ValueTask SaveAsync(string key, IReadOnlyList<ReadOnlyMemory<float>> vectors, CancellationToken cancellationToken = default)
        {
            Vectors[key] = vectors;
            return ValueTask.CompletedTask;
        }
    }

    private Graphs Source(Func<string, CancellationToken, ModelGraphLease?> open) => new(_log, open);

    /// <summary>A graph file outside the folder of the model; with seed 1 it computes the same vectors as the original.</summary>
    private string Write(string name, int seed = 1)
    {
        var path = Path.Combine(_cache, name + ".onnx");
        _files.WriteGraph(path, TestGraph.Plain, seed);
        return path;
    }

    private ModelGraphLease Lease(string deviceId, string path) => new(path, new Release(() => _log.Add("release " + deviceId)));

    private OnnxEmbeddingProvider Provider(OnnxEmbeddingOptions options) => new(TestModel.Definition, _files.Source, options with
    {
        OpenSession = (module, path) =>
        {
            _log.Add($"open {module.DeviceId} {Path.GetFileNameWithoutExtension(path)}");
            return OnnxEmbeddingProvider.OpenSession(module, path);
        },
    });

    private static async Task AssertVectorsAsync(OnnxEmbeddingProvider provider)
    {
        string[] texts = ["red", "blue green red blue", "green blue"];
        var results = await provider.EmbedAsync(texts, EmbeddingPurpose.Query, Ct);
        foreach (var (text, result) in texts.Zip(results))
        {
            Assert.Null(result.Error);
            AssertVector(TestModel.Expected(text), result.Vector.ToArray());
        }
    }

    private static void AssertVector(float[] expected, float[] actual)
    {
        Assert.Equal(expected.Length, actual.Length);
        Assert.All(expected.Zip(actual), pair => Assert.Equal(pair.First, pair.Second, tolerance: 1e-5f));
    }

    /// <summary>Index and space stay valid: a graph file is no part of the space, and a graph that computes the same gives the same vectors.</summary>
    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task Each_device_loads_its_own_graph_and_the_space_stays_the_same()
    {
        var path = Write("rewritten");
        await using var plain = new OnnxEmbeddingProvider(TestModel.Definition, _files.Source);
        await using var provider = Provider(new OnnxEmbeddingOptions
        {
            Devices = [new Device("gpu"), new Device("other")], DeviceUse = EmbeddingDeviceUse.All,
            Graphs = Source((device, _) => device == "gpu" ? Lease(device, path) : null),
        });
        Assert.Equal(plain.Space.Id, provider.Space.Id);
        Assert.Equal(plain.ProbeKey, provider.ProbeKey);

        await provider.LoadAsync(Ct);
        // The lease of a device ends before the next device is asked for.
        Assert.Equal(["ask gpu", "open gpu rewritten", "release gpu", "ask other", "open other model"], _log);
        Assert.All(provider.Devices, device => Assert.Equal(EmbeddingDeviceState.Active, device.State));
        Assert.Equal(1, provider.Devices[1].MinCosine!.Value, 6);

        string[] texts = ["red", "blue green red blue", "green blue", TestModel.NanWord];
        var expected = await plain.EmbedAsync(texts, EmbeddingPurpose.Passage, Ct);
        var actual = await provider.EmbedAsync(texts, EmbeddingPurpose.Passage, Ct);
        Assert.Equal(expected.Select(result => result.Vector.ToArray()), actual.Select(result => result.Vector.ToArray()));
        Assert.Equal(5, _log.Count);
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task All_sessions_of_a_device_load_the_same_file_under_one_lease()
    {
        var path = Write("rewritten");
        await using var provider = Provider(new OnnxEmbeddingOptions
        {
            Devices = [new Device("gpu", batches: true, concurrent: false)], BatchesPerDevice = 3, Graphs = Source((device, _) => Lease(device, path)),
        });
        await provider.LoadAsync(Ct);
        Assert.Equal(["ask gpu", "open gpu rewritten", "open gpu rewritten", "open gpu rewritten", "release gpu"], _log);
        await AssertVectorsAsync(provider);
    }

    /// <summary>The file is held against changes while it is loaded, and is not needed afterwards. Every load asks again.</summary>
    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task The_file_can_be_held_open_and_deleted_after_the_load()
    {
        var loads = 0;
        await using var provider = Provider(new OnnxEmbeddingOptions
        {
            Graphs = Source((_, _) =>
            {
                var path = Write($"load-{++loads}");
                var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                return new ModelGraphLease(path, new Release(() =>
                {
                    file.Dispose();
                    File.Delete(path);
                }));
            }),
        });
        await AssertVectorsAsync(provider);
        Assert.Empty(Directory.GetFiles(_cache));
        Assert.True(provider.Unload());
        await AssertVectorsAsync(provider);
        Assert.Empty(Directory.GetFiles(_cache));
        Assert.Equal(["ask cpu", "open cpu load-1", "ask cpu", "open cpu load-2"], _log);
    }

    public enum Failure
    {
        Throws,
        ThrowsWithCode,
        CancelsItself,
        RelativePath,
        MissingFile,
        DamagedFile,
    }

    private ModelGraphLease Fail(Failure failure, string device)
    {
        switch (failure)
        {
            case Failure.Throws:
                throw new IOException();
            case Failure.ThrowsWithCode:
                throw new EmbeddingException(new EngineMessage(EngineMessageCodes.EmbeddingModelInvalid));
            case Failure.CancelsItself:
                throw new OperationCanceledException();
            case Failure.RelativePath:
                return Lease(device, "graph.onnx");
            case Failure.MissingFile:
                return Lease(device, Path.Combine(_cache, "missing.onnx"));
            default:
                var path = Path.Combine(_cache, "damaged.onnx");
                File.WriteAllText(path, "no graph");
                return Lease(device, path);
        }
    }

    [Theory]
    [InlineData(Failure.Throws, nameof(IOException), false)]
    [InlineData(Failure.ThrowsWithCode, EngineMessageCodes.EmbeddingModelInvalid, false)]
    [InlineData(Failure.CancelsItself, nameof(InvalidOperationException), false)]
    [InlineData(Failure.RelativePath, nameof(ArgumentException), false)]
    [InlineData(Failure.MissingFile, nameof(FileNotFoundException), true)]
    [InlineData(Failure.DamagedFile, nameof(OnnxRuntimeException), true)]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_graph_that_cannot_be_had_fails_the_device_and_the_next_one_is_tried(Failure failure, string error, bool released)
    {
        var graphs = Source((device, _) => device == "gpu" ? Fail(failure, device) : null);
        await using (var provider = Provider(new OnnxEmbeddingOptions { Devices = [new Device("gpu"), ExecutionProviders.Cpu], Graphs = graphs }))
        {
            await AssertVectorsAsync(provider);
            Assert.Equal([EmbeddingDeviceState.Failed, EmbeddingDeviceState.Active], provider.Devices.Select(device => device.State));
            Assert.Equal(error, provider.Devices[0].Error);
        }
        Assert.Equal(released ? 1 : 0, _log.Count(entry => entry == "release gpu"));
        // Never the original in its place: the application asked for another graph.
        Assert.DoesNotContain("open gpu model", _log);

        // Alone, and in a session of the application: the same code.
        var code = failure == Failure.ThrowsWithCode ? error : EngineMessageCodes.EmbeddingDeviceUnavailable;
        await using var alone = Provider(new OnnxEmbeddingOptions { Devices = [new Device("gpu")], Graphs = graphs });
        Assert.Equal(code, (await Assert.ThrowsAsync<EmbeddingException>(() => alone.LoadAsync(Ct))).ErrorCode);
        var exception = await Assert.ThrowsAsync<EmbeddingException>(() => OpenAsync(new Device("gpu"), graphs, Ct));
        Assert.Equal(code, exception.ErrorCode);
        Assert.Equal(released ? 3 : 0, _log.Count(entry => entry == "release gpu"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task Cancelling_while_the_graph_is_made_ends_the_load_and_no_other_device_is_tried(bool throws)
    {
        using var cancelled = new CancellationTokenSource();
        var path = Write("rewritten");
        var graphs = Source((device, token) =>
        {
            cancelled.Cancel();
            if (throws)
            {
                token.ThrowIfCancellationRequested();
            }
            return Lease(device, path);
        });
        await using var provider = Provider(new OnnxEmbeddingOptions { Devices = [new Device("gpu"), ExecutionProviders.Cpu], Graphs = graphs });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => provider.LoadAsync(cancelled.Token));
        Assert.False(provider.IsLoaded);
        string[] log = ["ask gpu", "release gpu"];
        Assert.Equal(log.Take(throws ? 1 : 2), _log);
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task Cancelling_while_the_graph_is_made_ends_the_opening_of_a_session()
    {
        using var cancelled = new CancellationTokenSource();
        var path = Write("rewritten");
        var graphs = Source((device, _) =>
        {
            cancelled.Cancel();
            return Lease(device, path);
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => OpenAsync(new Device("gpu"), graphs, cancelled.Token));
        Assert.Equal(["ask gpu", "release gpu"], _log);
    }

    private MemoryProbes ProbesOf(IReadOnlyList<ReadOnlyMemory<float>> vectors)
    {
        var probes = new MemoryProbes();
        probes.Vectors[EmbeddingProbes.KeyFor(TestModel.Definition.Space)] = vectors;
        return probes;
    }

    private async Task<MemoryProbes> StoredAsync()
    {
        using var maker = await OpenAsync(ExecutionProviders.Cpu, null, Ct);
        return ProbesOf(maker.ComputeProbes(Ct)!);
    }

    /// <summary>A rewritten graph that is wrong does not reach an index that has vectors.</summary>
    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_graph_that_computes_other_vectors_is_refused_like_a_device_that_does_not_fit()
    {
        var path = Write("wrong", seed: 2);
        await using var provider = Provider(new OnnxEmbeddingOptions
        {
            Devices = [new Device("gpu"), ExecutionProviders.Cpu], ProbeVectors = await StoredAsync(),
            Graphs = Source((device, _) => device == "gpu" ? Lease(device, path) : null),
        });
        await AssertVectorsAsync(provider);
        Assert.Equal([EmbeddingDeviceState.Inconsistent, EmbeddingDeviceState.Active], provider.Devices.Select(device => device.State));
        Assert.Equal(EngineMessageCodes.EmbeddingDeviceMismatch, provider.Devices[0].Error);
        Assert.Equal(["ask gpu", "open gpu wrong", "release gpu", "ask cpu", "open cpu model"], _log);
    }

    /// <summary>A device that is opened a second time loads what was compared: its lease lasts until then, and the source is not asked again.</summary>
    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_deviating_device_is_opened_again_with_the_graph_that_was_compared()
    {
        var path = Write("deviates", seed: 2);
        await using var provider = Provider(new OnnxEmbeddingOptions
        {
            Devices = [new Device("a"), new Device("b")], ProbeVectors = await StoredAsync(), DeviceVectors = DeviceVectorPolicies.UseAndMarkBelow(0.99),
            Graphs = Source((device, _) => Lease(device, path)),
        });
        var result = (await provider.EmbedAsync(["red"], EmbeddingPurpose.Query, Ct))[0];
        Assert.Equal((null, "a", true), (result.Error, result.DeviceId, result.Deviates));
        Assert.Equal(["ask a", "open a deviates", "ask b", "open b deviates", "open a deviates", "release a", "release b"], _log);
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_deviating_device_that_is_not_needed_lets_its_graph_go()
    {
        var path = Write("deviates", seed: 2);
        await using var provider = Provider(new OnnxEmbeddingOptions
        {
            Devices = [new Device("a"), new Device("b")], ProbeVectors = await StoredAsync(), DeviceVectors = DeviceVectorPolicies.UseAndMarkBelow(0.99),
            Graphs = Source((device, _) => device == "a" ? Lease(device, path) : null),
        });
        await AssertVectorsAsync(provider);
        Assert.Equal(["ask a", "open a deviates", "ask b", "open b model", "release a"], _log);
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_lease_that_cannot_be_released_does_not_undo_the_load()
    {
        var path = Write("rewritten");
        var graphs = Source((_, _) => new ModelGraphLease(path, new Release(() => throw new IOException())));
        await using var provider = Provider(new OnnxEmbeddingOptions { Graphs = graphs });
        await AssertVectorsAsync(provider);
        Assert.Equal(EmbeddingDeviceState.Active, Assert.Single(provider.Devices).State);
        using var session = await OpenAsync(ExecutionProviders.Cpu, graphs, Ct);
        Assert.NotNull(session.ComputeProbes(Ct));
    }

    private Task<OnnxEmbeddingSession> OpenAsync(IExecutionProviderModule device, IModelGraphSource? graphs, CancellationToken cancellationToken) =>
        OnnxEmbeddingSession.OpenAsync(
            TestModel.Definition, new ModelFolderLease(_files.Folder), device, EmbeddingTokenizer.Load(Path.Combine(_files.Folder, "tokenizer.json")),
            graphs, cancellationToken);

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_session_of_the_application_loads_the_graph_too()
    {
        var path = Write("other", seed: 2);
        var stored = (await StoredAsync()).Vectors.Values.Single();
        using (var session = await OpenAsync(new Device("gpu"), Source((device, _) => Lease(device, path)), Ct))
        {
            Assert.Equal("gpu", session.DeviceId);
            Assert.Equal(["ask gpu", "release gpu"], _log);
            // The other table was really read.
            Assert.InRange(EmbeddingProbes.Compare(stored, session.ComputeProbes(Ct)!), -1, 0.99);
        }
        using (var session = await OpenAsync(new Device("gpu"), Source((_, _) => null), Ct))
        {
            Assert.Equal(1, EmbeddingProbes.Compare(stored, session.ComputeProbes(Ct)!), 6);
        }
    }

    /// <summary>The files of the definition are needed as before: a graph of the application is no way around a missing or unchecked file.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_files_of_the_definition_are_checked_before_the_source_is_asked(bool missing)
    {
        var path = Write("rewritten");
        var tokenizer = EmbeddingTokenizer.Load(Path.Combine(_files.Folder, "tokenizer.json"));
        if (missing)
        {
            File.Delete(Original);
        }
        var folder = new ModelFolderLease(_files.Folder, missing ? null : ["tokenizer.json"]);
        var exception = await Assert.ThrowsAsync<EmbeddingException>(() => OnnxEmbeddingSession.OpenAsync(
            TestModel.Definition, folder, ExecutionProviders.Cpu, tokenizer, Source((device, _) => Lease(device, path)), Ct));
        Assert.Equal(missing ? EngineMessageCodes.EmbeddingModelMissing : EngineMessageCodes.EmbeddingModelInvalid, exception.ErrorCode);
        Assert.Empty(_log);
    }

    /// <summary>The source finds the graph of a card under the id the application stored; the engine passes it on and does not read it.</summary>
    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task The_source_gets_the_id_of_the_application()
    {
        const string stored = "10DE/2C59 @ bus 100";
        var path = Write("rewritten");
        // A stand-in for the card: nothing is added to the options, so the processor computes.
        var mine = ExecutionProviders.DirectMlAdapter(
            stored, current => current[0], () => [new DetectedGpu(new GpuAdapter("gpu-1", "made up"), 0)], (_, _) => { });
        await using var provider = Provider(new OnnxEmbeddingOptions { Devices = [mine], Graphs = Source((device, _) => Lease(device, path)) });
        await AssertVectorsAsync(provider);
        Assert.Equal($"ask directml:{stored}", _log[0]);
        Assert.Equal($"open directml:{stored} rewritten", _log[1]);
    }

    [Fact]
    public void A_lease_needs_a_full_path_and_releases_once()
    {
        Assert.Throws<ArgumentNullException>("path", () => new ModelGraphLease(null!));
        Assert.Throws<ArgumentException>("path", () => new ModelGraphLease(""));
        Assert.Throws<ArgumentException>("path", () => new ModelGraphLease("graph.onnx"));
        var released = 0;
        var lease = new ModelGraphLease(Original, new Release(() => released++));
        Assert.Equal(Original, lease.Path);
        Assert.Equal(0, released);
        lease.Dispose();
        lease.Dispose();
        Assert.Equal(1, released);
        new ModelGraphLease(Original).Dispose();
    }
}
