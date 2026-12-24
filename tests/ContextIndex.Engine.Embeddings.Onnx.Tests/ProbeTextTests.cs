// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Text.Json;
using ContextIndex.Engine.Testing;

namespace ContextIndex.Engine.Embeddings.Onnx.Tests;

/// <summary>
/// Models whose tokenizer cannot encode the short texts devices are checked with: the model works as far as that is safe, and the provider says
/// what was left out. The devices are stand-ins on the processor; those whose id begins with "bad" run a model with other vectors.
/// </summary>
public sealed class ProbeTextTests : IDisposable
{
    private readonly TestModel _files = new(TestGraph.Switchable);
    private readonly SwitchDevice _gpu = new();
    private readonly SwitchDevice _bad = new("bad:0");
    private readonly Probes _probes = new();

    public ProbeTextTests() => _files.WriteGraph("bad.onnx", TestGraph.Switchable, seed: 2);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _gpu.Dispose();
        _bad.Dispose();
        _files.Dispose();
    }

    private sealed class Probes : IProbeVectorStore, IHardwareProfileStore
    {
        public IReadOnlyList<ReadOnlyMemory<float>>? Stored { get; private set; }

        public HardwareProfile? Profile { get; private set; }

        public ValueTask<IReadOnlyList<ReadOnlyMemory<float>>?> ReadAsync(string key, CancellationToken cancellationToken = default) => new(Stored);

        public ValueTask SaveAsync(string key, IReadOnlyList<ReadOnlyMemory<float>> vectors, CancellationToken cancellationToken = default)
        {
            Stored = vectors;
            return ValueTask.CompletedTask;
        }

        public ValueTask SaveAsync(HardwareProfile profile, CancellationToken cancellationToken = default)
        {
            Profile = profile;
            return ValueTask.CompletedTask;
        }

        public ValueTask<IReadOnlyList<HardwareProfile>> ReadAsync(CancellationToken cancellationToken = default) => new([]);
    }

    /// <summary>A tokenizer that knows these characters only and has no token for an unknown one. Several characters share a token.</summary>
    private void WriteTokenizer(string characters) => File.WriteAllText(
        Path.Combine(_files.Folder, "tokenizer.json"),
        $$"""
        { "model": { "type": "BPE", "vocab": {{JsonSerializer.Serialize(characters.Distinct().Select((c, i) => (c, i)).ToDictionary(e => e.c.ToString(), e => 4 + e.i % 6))}}, "merges": [] } }
        """);

    private static string Ascii { get; } = new([.. Enumerable.Range(32, 95).Select(c => (char)c)]);

    private OnnxEmbeddingProvider Provider(EmbeddingProbeRecord? imported, params IExecutionProviderModule[] devices) => new(
        TestModel.Definition, _files.Source, new OnnxEmbeddingOptions
        {
            Devices = devices, ProbeVectors = _probes, HardwareProfiles = _probes, ImportedProbes = imported, DeviceLoss = EmbeddingDeviceLoss.UseNextDevice,
            OpenSession = (module, path) => OnnxEmbeddingProvider.OpenSession(
                module, module.DeviceId.StartsWith("bad", StringComparison.Ordinal) ? Path.Combine(Path.GetDirectoryName(path)!, "bad.onnx") : path),
        });

    private static async Task<EmbeddingResult> PassageAsync(OnnxEmbeddingProvider provider, string text) =>
        (await provider.EmbedAsync([text], EmbeddingPurpose.Passage, Ct))[0];

    private static void AssertProblem(int failed, EngineMessage? problem)
    {
        Assert.Equal(EngineMessageCodes.EmbeddingProbeTextsFailed, problem?.Code);
        Assert.Equal(
            $"EmbeddingProbeTextsFailed: The tokenizer of the model cannot encode {failed} of the 5 test texts for devices.", problem!.ToString());
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task The_devices_are_checked_with_the_texts_that_are_left()
    {
        WriteTokenizer(Ascii);
        await using (var first = Provider(null, _gpu))
        {
            Assert.Null(first.ProbeProblem);
            Assert.Null((await PassageAsync(first, "abc")).Error);
            // Those in German and Arabic.
            AssertProblem(2, first.ProbeProblem);
            Assert.Equal(2, _probes.Profile!.SkippedProbeTexts);
        }
        // The vectors keep their places: English, then zeros for the other two.
        Assert.Equal([true, false, false], _probes.Stored!.Select(vector => vector.ToArray().Any(value => value != 0)));
        Assert.All(_probes.Stored!, vector => Assert.Equal(TestModel.Dimensions, vector.Length));

        await using var next = Provider(null, _bad, ExecutionProviders.Cpu);
        Assert.Equal("cpu", (await PassageAsync(next, "abc")).DeviceId);
        Assert.Equal([EmbeddingDeviceState.Inconsistent, EmbeddingDeviceState.Active], next.Devices.Select(device => device.State));
        Assert.Equal(1, next.Devices[1].StoredCosine!.Value, 6);

        // A session on its own gives the same vectors.
        using var folder = await _files.Source.OpenModelAsync(TestModel.Id, Ct);
        using var session = await OnnxEmbeddingSession.OpenAsync(
            TestModel.Definition, folder!, ExecutionProviders.Cpu, EmbeddingTokenizer.Load(Path.Combine(_files.Folder, "tokenizer.json")), cancellationToken: Ct);
        Assert.Equal(1, EmbeddingProbes.Compare(_probes.Stored!, session.ComputeProbes(Ct)!), 6);
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task Without_any_text_the_processor_works_and_other_devices_do_not()
    {
        WriteTokenizer("abc");
        await using (var provider = Provider(null, _gpu, ExecutionProviders.Cpu))
        {
            var results = await provider.EmbedAsync(["abc", "xyz", "cab"], EmbeddingPurpose.Passage, Ct);
            Assert.Equal([null, EngineMessageCodes.EmbeddingTextFailed, null], results.Select(result => result.Error?.Code));
            Assert.Equal("cpu", results[0].DeviceId);
            AssertProblem(5, provider.ProbeProblem);
            Assert.Equal(
                [("gpu:0", EmbeddingDeviceState.Failed, EngineMessageCodes.EmbeddingProbeTextsFailed), ("cpu", EmbeddingDeviceState.Active, null)],
                provider.Devices.Select(device => (device.DeviceId, device.State, device.Error)));
            Assert.Equal(0, _gpu.Opened);
        }
        await using var alone = Provider(null, _gpu);
        AssertProblem(5, (await Assert.ThrowsAsync<EmbeddingException>(() => alone.LoadAsync(Ct))).EngineMessage);
        Assert.Null(_probes.Stored);

        using var folder = await _files.Source.OpenModelAsync(TestModel.Id, Ct);
        using var session = await OnnxEmbeddingSession.OpenAsync(
            TestModel.Definition, folder!, ExecutionProviders.Cpu, EmbeddingTokenizer.Load(Path.Combine(_files.Folder, "tokenizer.json")), cancellationToken: Ct);
        Assert.Null(session.ComputeProbes(Ct));
    }

    [Theory]
    [InlineData(EmbeddingDeviceUse.First)]
    [InlineData(EmbeddingDeviceUse.All)]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task Texts_of_the_application_make_other_devices_possible(EmbeddingDeviceUse use)
    {
        WriteTokenizer("abc");
        string[] texts = ["a", "cab", "bbca"];
        EmbeddingProbeRecord record;
        await using (var maker = Provider(null, ExecutionProviders.Cpu))
        {
            record = new EmbeddingProbeRecord(texts, [.. (await maker.EmbedAsync(texts, EmbeddingPurpose.Passage, Ct)).Select(result => result.Vector)]);
        }
        await using var provider = new OnnxEmbeddingProvider(TestModel.Definition, _files.Source, new OnnxEmbeddingOptions
        {
            Devices = [_gpu, ExecutionProviders.Cpu], DeviceUse = use, ProbeVectors = _probes, ImportedProbes = record, DeviceLoss = EmbeddingDeviceLoss.UseNextDevice,
            // With more the processor takes all four texts below, and nothing runs on the lost device.
            Parallelism = 1,
        });
        Assert.Null((await PassageAsync(provider, "abc")).Error);
        Assert.Equal((EmbeddingDeviceState.Active, DeviceVectorReference.Imported), (provider.Devices[0].State, provider.Devices[0].Reference!.Value));
        // There is nothing the engine could store, so the imported ones stay in use.
        Assert.Null(_probes.Stored);

        // They also tell a lost device from a text it cannot compute.
        _gpu.Broken = true;
        Assert.All(await provider.EmbedAsync(["abc", "cba", "b", "a"], EmbeddingPurpose.Passage, Ct), result => Assert.Equal((null, "cpu"), (result.Error, result.DeviceId)));
        // With several devices the processor can be faster and take all four. A call with one text has one worker, and the slots take turns.
        for (var call = 0; call < 1000 && provider.Devices[0].State == EmbeddingDeviceState.Active; call++)
        {
            var result = await PassageAsync(provider, "abc");
            Assert.Equal((null, "cpu"), (result.Error, result.DeviceId));
        }
        Assert.Equal(EmbeddingDeviceState.Lost, provider.Devices[0].State);
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_model_that_encodes_all_texts_has_no_problem()
    {
        await using var provider = Provider(null, ExecutionProviders.Cpu);
        await provider.LoadAsync(Ct);
        Assert.Null(provider.ProbeProblem);
        Assert.Equal(0, _probes.Profile!.SkippedProbeTexts);
    }

    private sealed class Tokenizer(Func<string, int[]> encode) : IEmbeddingTokenizer
    {
        public int PadId => 0;

        public int[] Encode(string text, int maxTokens) => encode(text);
    }

    [Fact]
    public void A_damaged_tokenizer_is_still_refused()
    {
        var failure = Assert.Throws<EmbeddingException>(() => EmbeddingProbes.Encode(new Tokenizer(_ => throw new KeyNotFoundException()), 32));
        Assert.Equal((EngineMessageCodes.EmbeddingModelInvalid, "tokenizer"), (failure.ErrorCode, failure.EngineMessage.Args["Reason"]));
    }

    [Fact]
    public void Only_the_stored_texts_are_encoded_when_no_other_is_needed()
    {
        var seen = new List<string>();
        var tokenizer = new Tokenizer(text =>
        {
            seen.Add(text);
            return [1];
        });
        var encoded = EmbeddingProbes.Encode(tokenizer, 32, storedOnly: true);
        Assert.Equal(EmbeddingProbes.Texts[EmbeddingProbes.Stored], seen);
        Assert.Equal(new int?[] { 0, 1, 2 }, encoded.Stored);
        Assert.Null(encoded.Problem);
        seen.Clear();
        Assert.Null(EmbeddingProbes.Encode(tokenizer, 32).Problem);
        Assert.Equal(EmbeddingProbes.Texts, seen);
    }

    [Fact]
    public void Zeros_stand_for_a_text_that_was_left_out()
    {
        ReadOnlyMemory<float> x = new float[] { 1, 0 }, y = new float[] { 1, 1 }, zero = new float[2], longer = new float[3];
        Assert.Equal(1, EmbeddingProbes.Compare([x, zero], [x, zero]), 12);
        Assert.Equal(1, EmbeddingProbes.Compare([x, zero], [x, y]), 12);
        Assert.Equal(Math.Sqrt(0.5), EmbeddingProbes.Compare([x, x], [zero, y]), 12);
        Assert.Equal(0, EmbeddingProbes.Compare([zero, zero], [zero, zero]));
        Assert.Equal(0, EmbeddingProbes.Compare([x, zero], [x, longer]));
    }
}
