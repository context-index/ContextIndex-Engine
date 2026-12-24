// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Text.Json;
using ContextIndex.Engine.Testing;

namespace ContextIndex.Engine.Embeddings.Onnx.Tests;

/// <summary>
/// <see cref="OnnxEmbeddingOptions.ImportedProbes"/>: the device check an application had before goes on with the engine. The devices are
/// stand-ins on the processor; those whose id begins with "bad" run a model with other vectors.
/// </summary>
public sealed class ImportedProbeTests : IDisposable
{
    /// <summary>Texts of the application, not those of the engine.</summary>
    private static readonly string[] Texts = ["query : red", "green green blue", "red blue"];

    private readonly TestModel _files = new(TestGraph.Switchable);
    private readonly SwitchDevice _gpu = new();
    private readonly SwitchDevice _bad = new("bad:0");
    private readonly Probes _probes = new();
    private readonly Policy _policy = new();

    public ImportedProbeTests() => _files.WriteGraph("bad.onnx", TestGraph.Switchable, seed: 2);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static EmbeddingProbeRecord Record { get; } = new(Texts, [.. Texts.Select(text => new ReadOnlyMemory<float>(TestModel.Expected(text)))]);

    public void Dispose()
    {
        _gpu.Dispose();
        _bad.Dispose();
        _files.Dispose();
    }

    private sealed class Probes : IProbeVectorStore
    {
        public Dictionary<string, IReadOnlyList<ReadOnlyMemory<float>>> Stored { get; } = [];

        public ValueTask<IReadOnlyList<ReadOnlyMemory<float>>?> ReadAsync(string key, CancellationToken cancellationToken = default) =>
            new(Stored.GetValueOrDefault(key));

        public ValueTask SaveAsync(string key, IReadOnlyList<ReadOnlyMemory<float>> vectors, CancellationToken cancellationToken = default)
        {
            Stored.Add(key, vectors);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class Policy : IDeviceVectorPolicy
    {
        public IDeviceVectorPolicy Inner { get; set; } = DeviceVectorPolicies.RefuseBelow(0.999);

        public List<DeviceVectorComparison> Asked { get; } = [];

        public ValueTask<DeviceVectorDecision> DecideAsync(DeviceVectorComparison comparison, CancellationToken cancellationToken = default)
        {
            Asked.Add(comparison);
            return Inner.DecideAsync(comparison, cancellationToken);
        }
    }

    private OnnxEmbeddingProvider Provider(EmbeddingProbeRecord? record, bool store, params IExecutionProviderModule[] devices) => new(
        TestModel.Definition, _files.Source, new OnnxEmbeddingOptions
        {
            Devices = devices, ImportedProbes = record, ProbeVectors = store ? _probes : null, DeviceVectors = _policy,
            DeviceLoss = EmbeddingDeviceLoss.UseNextDevice,
            OpenSession = (module, path) => OnnxEmbeddingProvider.OpenSession(
                module, module.DeviceId.StartsWith("bad", StringComparison.Ordinal) ? Path.Combine(Path.GetDirectoryName(path)!, "bad.onnx") : path),
        });

    private static async Task<EmbeddingResult> PassageAsync(OnnxEmbeddingProvider provider) =>
        (await provider.EmbedAsync(["red"], EmbeddingPurpose.Passage, Ct))[0];

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task The_first_device_that_fits_takes_the_check_over_with_the_vectors_of_the_engine()
    {
        await using (var first = Provider(Record, store: true, _bad, ExecutionProviders.Cpu))
        {
            Assert.Equal("cpu", (await PassageAsync(first)).DeviceId);
            // What was probed, against what, and which guard refused: readable for the application.
            Assert.Equal(
                [(EmbeddingDeviceState.Inconsistent, DeviceVectorReference.Imported, DeviceVectorDecision.Refuse),
                    (EmbeddingDeviceState.Active, DeviceVectorReference.Imported, DeviceVectorDecision.Use)],
                first.Devices.Select(device => (device.State, device.Reference!.Value, device.Decision!.Value)));
            Assert.Equal(EngineMessageCodes.EmbeddingDeviceMismatch, first.Devices[0].Error);
            Assert.InRange(first.Devices[0].StoredCosine!.Value, -1, 0.999);
            Assert.Equal(1, first.Devices[1].StoredCosine!.Value, 6);
        }
        // Those of the engine's own texts, under its own key.
        Assert.Equal(EmbeddingProbes.KeyFor(TestModel.Definition.Space), Assert.Single(_probes.Stored).Key);
        Assert.Equal(3, _probes.Stored.Values.Single().Count);

        // From now on the imported ones are not needed.
        _policy.Asked.Clear();
        await using var next = Provider(Record, store: true, _bad, ExecutionProviders.Cpu);
        await next.LoadAsync(Ct);
        Assert.Equal([DeviceVectorReference.Stored, DeviceVectorReference.Stored], _policy.Asked.Select(comparison => comparison.Reference));
        Assert.Single(_probes.Stored);
    }

    [Theory]
    [InlineData(DeviceVectorDecision.Refuse)]
    [InlineData(DeviceVectorDecision.QueriesOnly)]
    [InlineData(DeviceVectorDecision.UseAndMark)]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_device_that_does_not_fit_stores_nothing(DeviceVectorDecision decision)
    {
        _policy.Inner = decision switch
        {
            DeviceVectorDecision.QueriesOnly => DeviceVectorPolicies.QueriesOnlyBelow(0.999),
            DeviceVectorDecision.UseAndMark => DeviceVectorPolicies.UseAndMarkBelow(0.999),
            _ => _policy.Inner,
        };
        await using var provider = Provider(Record, store: true, _bad);
        if (decision == DeviceVectorDecision.UseAndMark)
        {
            Assert.True((await PassageAsync(provider)).Deviates);
        }
        else
        {
            Assert.Equal(EngineMessageCodes.EmbeddingDeviceMismatch, (await Assert.ThrowsAsync<EmbeddingException>(() => PassageAsync(provider))).ErrorCode);
        }
        Assert.Empty(_probes.Stored);
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task Without_a_store_every_load_is_compared()
    {
        await using var provider = Provider(Record, store: false, ExecutionProviders.Cpu);
        await provider.LoadAsync(Ct);
        provider.Unload();
        await provider.LoadAsync(Ct);
        Assert.Equal(2, _policy.Asked.Count);
        Assert.All(_policy.Asked, comparison => Assert.Equal(DeviceVectorReference.Imported, comparison.Reference));
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_device_that_takes_over_is_compared_with_them_too()
    {
        await using var provider = Provider(Record, store: false, _gpu, _bad, ExecutionProviders.Cpu);
        await provider.LoadAsync(Ct);
        _gpu.Broken = true;
        var result = await PassageAsync(provider);
        Assert.Equal((null, "cpu"), (result.Error, result.DeviceId));
        Assert.Equal(
            [EmbeddingDeviceState.Lost, EmbeddingDeviceState.Inconsistent, EmbeddingDeviceState.Active], provider.Devices.Select(device => device.State));
        Assert.Equal(["gpu:0", "bad:0", "cpu"], _policy.Asked.Select(comparison => comparison.DeviceId));
        Assert.All(_policy.Asked, comparison => Assert.Equal(DeviceVectorReference.Imported, comparison.Reference));
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task Texts_the_tokenizer_cannot_encode_do_not_fit_and_do_not_block_the_load()
    {
        _policy.Inner = DeviceVectorPolicies.UseAndMarkBelow(0.999);
        // It has a token for every character of the engine's texts, and none for an unknown one.
        var vocabulary = string.Concat(EmbeddingProbes.Texts).Distinct().Select((c, i) => (c, i)).ToDictionary(entry => entry.c.ToString(), entry => 4 + entry.i % 6);
        await File.WriteAllTextAsync(
            Path.Combine(_files.Folder, "tokenizer.json"),
            $$"""{ "model": { "type": "BPE", "vocab": {{JsonSerializer.Serialize(vocabulary)}}, "merges": [] } }""", Ct);
        var record = new EmbeddingProbeRecord(["red", "\u4E2D"], [TestModel.Expected("red"), TestModel.Expected("blue")]);
        await using var provider = Provider(record, store: true, ExecutionProviders.Cpu);
        Assert.True((await PassageAsync(provider)).Deviates);
        Assert.Equal(0, provider.Devices[0].StoredCosine);
        Assert.Empty(_probes.Stored);
    }

    [Fact]
    public void A_record_is_checked_and_copied()
    {
        string[] texts = ["a", "b"];
        float[] vector = [1, 0];
        var record = new EmbeddingProbeRecord(texts, [vector, new float[] { 0, 1 }]);
        texts[0] = "changed";
        vector[0] = 5;
        Assert.Equal(["a", "b"], record.Texts);
        Assert.Equal([1f, 0f], record.Vectors[0].ToArray());

        ReadOnlyMemory<float> x = new float[] { 1, 0 };
        Assert.Throws<ArgumentException>("texts", () => new EmbeddingProbeRecord([], []));
        Assert.Throws<ArgumentException>("texts", () => new EmbeddingProbeRecord([null!], [x]));
        var many = Enumerable.Repeat("a", EmbeddingProbeRecord.MaxTexts + 1).ToArray();
        Assert.Throws<ArgumentException>("texts", () => new EmbeddingProbeRecord(many, [.. many.Select(_ => x)]));
        Assert.Throws<ArgumentException>("vectors", () => new EmbeddingProbeRecord(["a", "b"], [x]));
        Assert.Throws<ArgumentException>("vectors", () => new EmbeddingProbeRecord(["a"], [ReadOnlyMemory<float>.Empty]));
        Assert.Throws<ArgumentException>("vectors", () => new EmbeddingProbeRecord(["a", "b"], [x, new float[] { 1, 0, 0 }]));
        Assert.Throws<ArgumentException>("vectors", () => new EmbeddingProbeRecord(["a"], [new float[] { 0, 0 }]));
        Assert.Throws<ArgumentException>("vectors", () => new EmbeddingProbeRecord(["a"], [new float[] { 1, float.NaN }]));
        Assert.Throws<ArgumentNullException>("texts", () => new EmbeddingProbeRecord(null!, []));
        Assert.Throws<ArgumentNullException>("vectors", () => new EmbeddingProbeRecord([], null!));
    }

    [Fact]
    public void Vectors_of_another_length_than_the_space_are_refused() =>
        Assert.Throws<ArgumentException>("options", () => Provider(new EmbeddingProbeRecord(["a"], [new float[] { 1, 0 }]), store: false, ExecutionProviders.Cpu));
}
