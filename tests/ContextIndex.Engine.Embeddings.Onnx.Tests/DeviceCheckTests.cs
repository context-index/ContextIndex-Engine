// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Runtime.InteropServices;
using System.Text.Json;
using ContextIndex.Engine.Hardware;
using ContextIndex.Engine.Testing;
using Microsoft.ML.OnnxRuntime;

namespace ContextIndex.Engine.Embeddings.Onnx.Tests;

/// <summary>
/// <see cref="OnnxEmbeddingSession.CheckDevice"/>: the numbers an application gets for its own texts. The devices are stand-ins on the processor. The
/// mistakes a device or an application can make are made here on purpose: a check that misses one of them is worse than none.
/// </summary>
public sealed class DeviceCheckTests : IDisposable
{
    private const string Long = "red green blue red green blue red green blue red green blue red green blue red green blue";

    private static readonly string[] Texts = ["query : red", "green green blue", Long];

    private readonly TestModel _files = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static EmbeddingProbeRecord Record { get; } = RecordOf(Texts, Texts);

    private IEmbeddingTokenizer Tokenizer => EmbeddingTokenizer.Load(Path.Combine(_files.Folder, "tokenizer.json"));

    public void Dispose() => _files.Dispose();

    /// <summary>A record of texts whose vectors are those of other texts.</summary>
    private static EmbeddingProbeRecord RecordOf(string[] texts, string[] vectorsOf) =>
        new(texts, [.. vectorsOf.Select(text => new ReadOnlyMemory<float>(TestModel.Expected(text)))]);

    private Task<OnnxEmbeddingSession> OpenAsync(
        IExecutionProviderModule? device = null, string file = "model.onnx", IEmbeddingTokenizer? tokenizer = null) => OnnxEmbeddingSession.OpenAsync(
            TestModel.Definition with { ModelFile = file }, new ModelFolderLease(_files.Folder), device ?? new Device(), tokenizer ?? Tokenizer, Ct);

    private sealed class Device(bool batches = true, params EmbeddingInputShape[] shapes) : IExecutionProviderModule
    {
        public string DeviceId => "test:0";

        public bool UsesBatches => batches;

        public IReadOnlyList<EmbeddingInputShape>? Shapes => shapes.Length == 0 ? null : shapes;

        public void Configure(SessionOptions options)
        {
        }
    }

    /// <summary>A tokenizer of the application that fails for some texts.</summary>
    private sealed class FailingTokenizer(IEmbeddingTokenizer inner, Func<string, Exception?> failure) : IEmbeddingTokenizer
    {
        public int PadId => inner.PadId;

        public int[] Encode(string text, int maxTokens) => failure(text) is { } exception ? throw exception : inner.Encode(text, maxTokens);
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_device_that_fits_gets_ones_and_a_record_for_the_next_check()
    {
        using var session = await OpenAsync();
        var check = session.CheckDevice(Texts, Record, cancellationToken: Ct);
        Assert.Equal(("test:0", TestModel.Definition.Space.Id), (check.DeviceId, check.SpaceId));
        Assert.Equal(session.ProbeIdentity, check.Identity);
        AssertCosines(check.Stored, 1, 1, 3);
        AssertCosines(check.Batched, 1, 1, 3);
        Assert.Equal(Texts, check.Current!.Texts);
        Assert.Equal(1, Record.CompareWith(check.Current).Min, 6);

        var comparison = check.ToComparison()!;
        Assert.Equal(("test:0", check.SpaceId, check.Stored!.Min, DeviceVectorReference.Imported),
            (comparison.DeviceId, comparison.SpaceId, comparison.MinCosine, comparison.Reference));
        Assert.Equal(DeviceVectorDecision.Use, await DeviceVectorPolicies.RefuseBelow(0.999).DecideAsync(comparison, Ct));
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task The_first_check_has_nothing_to_compare_with_and_does_not_look_like_a_success()
    {
        using var session = await OpenAsync();
        var first = session.CheckDevice(Texts, cancellationToken: Ct);
        Assert.Null(first.Stored);
        Assert.Null(first.ToComparison());
        var second = session.CheckDevice(Texts, first.Current, cancellationToken: Ct);
        AssertCosines(second.Stored, 1, 1, 3);
    }

    /// <summary>Deliberate mistake: a device that computes other vectors, as with a broken driver.</summary>
    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_device_with_other_vectors_is_found()
    {
        _files.WriteGraph("bad.onnx", TestGraph.Plain, seed: 2);
        using var session = await OpenAsync(file: "bad.onnx");
        var check = session.CheckDevice(Texts, Record, cancellationToken: Ct);
        double[] expected = [.. Record.Vectors.Zip(check.Current!.Vectors, (a, b) => VectorPooling.CosineSimilarity(a.Span, b.Span))];
        AssertCosines(check.Stored, expected.Min(), expected.Average(), 3);
        Assert.InRange(check.Stored!.Min, -1, 0.99);
        Assert.Equal(DeviceVectorDecision.Refuse, await DeviceVectorPolicies.Default.DecideAsync(check.ToComparison()!, Ct));
        // Its batches are as wrong as its single texts: this comparison alone would not find the mistake.
        AssertCosines(check.Batched, 1, 1, 3);
    }

    /// <summary>Deliberate mistake: one wrong vector among many. The mean hides it, the lowest cosine does not.</summary>
    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task One_wrong_vector_is_in_the_lowest_cosine()
    {
        string[] texts = [.. Enumerable.Repeat("red", 63), "blue"];
        string[] vectorsOf = [.. Enumerable.Repeat("red", 63), "green green green"];
        using var session = await OpenAsync();
        var check = session.CheckDevice(texts, RecordOf(texts, vectorsOf), cancellationToken: Ct);
        var wrong = VectorPooling.CosineSimilarity(TestModel.Expected("blue"), TestModel.Expected("green green green"));
        Assert.InRange(wrong, -1, 0.99);
        AssertCosines(check.Stored, wrong, (63 + wrong) / 64, 64);
    }

    /// <summary>Deliberate mistakes of the application: vectors in another order, and vectors of other texts under a record it did not notice.</summary>
    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task Mixed_up_vectors_and_other_texts_do_not_pass()
    {
        using var session = await OpenAsync();
        var mixed = session.CheckDevice(Texts, RecordOf(Texts, [Texts[1], Texts[0], Texts[2]]), cancellationToken: Ct);
        Assert.InRange(mixed.Stored!.Min, -1, 0.99);
        string[] reversed = [.. Enumerable.Reverse(Texts)];
        Assert.Throws<ArgumentException>("stored", () => session.CheckDevice(reversed, Record, cancellationToken: Ct));
        Assert.Throws<ArgumentException>("stored", () => session.CheckDevice(Texts[..2], Record, cancellationToken: Ct));
    }

    /// <summary>Deliberate mistake: a device whose vectors depend on the batch. Alone every text fits, so only the second comparison finds it.</summary>
    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task Vectors_that_depend_on_the_batch_are_found()
    {
        _files.WriteGraph("model.onnx", TestGraph.BatchDependent);
        using var session = await OpenAsync();
        var check = session.CheckDevice(Texts, session.CheckDevice(Texts, cancellationToken: Ct).Current, cancellationToken: Ct);
        AssertCosines(check.Stored, 1, 1, 3);

        int[][] ids = [.. Texts.Select(text => Tokenizer.Encode(text, 32)).OrderByDescending(text => text.Length)];
        var together = session.Run(ids, OnnxEmbeddingProvider.Padded(ids[0].Length), Ct);
        double[] expected = [.. ids.Zip(together, (text, vector) => VectorPooling.CosineSimilarity(session.Run([text], text.Length, Ct)[0], vector))];
        AssertCosines(check.Batched, expected.Min(), expected.Average(), 3);
        Assert.InRange(check.Batched!.Min, -1, 0.9999);
    }

    /// <summary>A text that was alone in its batch says nothing about batches; a cosine of 1 for it would.</summary>
    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task Only_texts_that_shared_a_batch_count()
    {
        _files.WriteGraph("model.onnx", TestGraph.BatchDependent);
        using var session = await OpenAsync();
        // Room for the long text alone, and then for the two short ones together.
        var limit = OnnxEmbeddingProvider.Padded(Tokenizer.Encode(Long, 32).Length);
        Assert.True(2 * OnnxEmbeddingProvider.Padded(Tokenizer.Encode(Texts[0], 32).Length) <= limit);
        Assert.Equal(2, session.CheckDevice(Texts, options: new() { MaxBatchTokens = limit }, cancellationToken: Ct).Batched!.Texts);
        Assert.Null(session.CheckDevice(Texts, options: new() { MaxBatchTokens = 1 }, cancellationToken: Ct).Batched);
        Assert.Null(session.CheckDevice(["red"], cancellationToken: Ct).Batched);
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_device_without_batches_is_compared_in_batches_only_when_asked()
    {
        using var session = await OpenAsync(new Device(batches: false));
        Assert.Null(session.CheckDevice(Texts, Record, cancellationToken: Ct).Batched);
        AssertCosines(session.CheckDevice(Texts, Record, new() { MaxBatchTokens = 8_192 }, Ct).Batched, 1, 1, 3);
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task Fixed_shapes_decide_about_the_batches()
    {
        using (var single = await OpenAsync(new Device(true, new EmbeddingInputShape(1, 32))))
        {
            var check = single.CheckDevice(Texts, Record, cancellationToken: Ct);
            AssertCosines(check.Stored, 1, 1, 3);
            Assert.Null(check.Batched);
        }
        using var pairs = await OpenAsync(new Device(true, new EmbeddingInputShape(2, 32)));
        AssertCosines(pairs.CheckDevice(Texts, Record, cancellationToken: Ct).Batched, 1, 1, 2);
        Assert.Null(pairs.CheckDevice(Texts, Record, new() { MaxBatchTokens = 1 }, Ct).Batched);
    }

    /// <summary>Deliberate mistake: a text without a usable vector must not disappear from the numbers.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_text_without_a_vector_counts_zero_and_the_device_is_no_reference(bool failsInTokenizer)
    {
        string[] texts = ["red", failsInTokenizer ? "green" : TestModel.NanWord, "blue"];
        using var session = await OpenAsync(
            tokenizer: failsInTokenizer ? new FailingTokenizer(Tokenizer, text => text == "green" ? new InvalidDataException() : null) : null);
        var check = session.CheckDevice(texts, RecordOf(texts, ["red", "green", "blue"]), cancellationToken: Ct);
        AssertCosines(check.Stored, 0, 2.0 / 3, 3);
        AssertCosines(check.Batched, 1, 1, 2);
        Assert.Null(check.Current);
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_damaged_tokenizer_and_a_failed_inference_are_errors_and_not_numbers()
    {
        using (var damaged = await OpenAsync(tokenizer: new FailingTokenizer(Tokenizer, _ => new KeyNotFoundException())))
        {
            Assert.Equal(
                EngineMessageCodes.EmbeddingModelInvalid,
                Assert.Throws<EmbeddingException>(() => damaged.CheckDevice(Texts, Record, cancellationToken: Ct)).ErrorCode);
        }
        using var session = await OpenAsync();
        Assert.Equal(
            EngineMessageCodes.EmbeddingTextFailed,
            Assert.Throws<EmbeddingException>(() => session.CheckDevice(["red", TestModel.FailingWord], cancellationToken: Ct)).ErrorCode);
        AssertCosines(session.CheckDevice(Texts, Record, cancellationToken: Ct).Stored, 1, 1, 3);
    }

    /// <summary>An application that cut its texts earlier than the model does gets the vectors it has stored.</summary>
    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task Long_texts_are_cut_where_the_stored_ones_were()
    {
        // Two words and the two tokens around them.
        var stored = RecordOf(["red blue green green"], ["red blue"]);
        using var session = await OpenAsync();
        Assert.Equal(1, session.CheckDevice(stored.Texts, stored, new() { MaxTokens = 4 }, Ct).Stored!.Min, 6);
        Assert.InRange(session.CheckDevice(stored.Texts, stored, cancellationToken: Ct).Stored!.Min, -1, 0.9999);
        Assert.Equal(1, session.CheckDevice(Texts, Record, new() { MaxTokens = int.MaxValue }, Ct).Stored!.Min, 6);
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task Arguments_are_checked()
    {
        var session = await OpenAsync();
        Assert.Throws<ArgumentNullException>("texts", () => session.CheckDevice(null!, cancellationToken: Ct));
        Assert.Throws<ArgumentException>("texts", () => session.CheckDevice([], cancellationToken: Ct));
        Assert.Throws<ArgumentException>("texts", () => session.CheckDevice([null!], cancellationToken: Ct));
        Assert.Throws<ArgumentException>(
            "texts", () => session.CheckDevice([.. Enumerable.Repeat("red", EmbeddingProbeRecord.MaxTexts + 1)], cancellationToken: Ct));
        var shorter = new EmbeddingProbeRecord(["red"], [new float[] { 1, 0 }]);
        Assert.Throws<ArgumentException>("stored", () => session.CheckDevice(["red"], shorter, cancellationToken: Ct));
        Assert.Throws<ArgumentOutOfRangeException>("options", () => session.CheckDevice(Texts, options: new() { MaxTokens = 0 }, cancellationToken: Ct));
        Assert.Throws<ArgumentOutOfRangeException>("options", () => session.CheckDevice(Texts, options: new() { MaxBatchTokens = 0 }, cancellationToken: Ct));
        Assert.ThrowsAny<OperationCanceledException>(() => session.CheckDevice(Texts, cancellationToken: new CancellationToken(true)));
        session.Dispose();
        Assert.Throws<ObjectDisposedException>(() => session.CheckDevice(Texts, cancellationToken: Ct));
    }

    [Fact]
    public void Two_records_are_compared_without_a_device()
    {
        string[] texts = ["a", "b"];
        var first = new EmbeddingProbeRecord(texts, [new float[] { 1, 0 }, new float[] { 0, 2 }]);
        var second = new EmbeddingProbeRecord(texts, [new float[] { 3, 0 }, new float[] { 3, 4 }]);
        AssertCosines(first.CompareWith(second), 0.8, 0.9, 2);
        AssertCosines(second.CompareWith(first), 0.8, 0.9, 2);
        Assert.Throws<ArgumentNullException>("other", () => first.CompareWith(null!));
        Assert.Throws<ArgumentException>("other", () => first.CompareWith(new EmbeddingProbeRecord(["b", "a"], second.Vectors)));
        Assert.Throws<ArgumentException>("other", () => first.CompareWith(new EmbeddingProbeRecord(["a"], [first.Vectors[0]])));
        Assert.Throws<ArgumentException>(
            "other", () => first.CompareWith(new EmbeddingProbeRecord(texts, [new float[] { 1, 0, 0 }, new float[] { 0, 1, 0 }])));
    }

    /// <summary>The application asks when to check again: the same software is equal, a new driver is not.</summary>
    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_new_driver_changes_the_identity()
    {
        var driver = "32.0.0.1";
        IReadOnlyList<DetectedGpu> Adapters() => GpuIdentity.WithIds(
        [
            new DetectedGpu(new GpuAdapter("", "other") { VendorId = 1, DeviceId = 1, DriverVersion = "1.0" }, 0),
            new DetectedGpu(new GpuAdapter("", "card") { VendorId = 2, DeviceId = 2, DriverVersion = driver }, 1),
        ]);
        // A stand-in: nothing is added to the options, so the processor computes.
        var device = ExecutionProviders.DirectMlAdapter("mine", adapters => adapters[1], Adapters, (_, _) => { });

        using var before = await OpenAsync(device);
        using var same = await OpenAsync(ExecutionProviders.WithTuning(device, new EmbeddingDeviceTuning { MaxBatchTokens = 64 }));
        Assert.Equal("32.0.0.1", before.ProbeIdentity.DriverVersion);
        Assert.Equal(before.ProbeIdentity, same.ProbeIdentity);

        driver = "32.0.0.2";
        using var after = await OpenAsync(device);
        Assert.Equal("32.0.0.2", after.ProbeIdentity.DriverVersion);
        Assert.NotEqual(before.ProbeIdentity, after.ProbeIdentity);
        Assert.Equal("32.0.0.1", before.ProbeIdentity.DriverVersion);
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task The_identity_names_the_runtime_and_the_system_and_no_driver_for_the_processor()
    {
        using var session = await OpenAsync(ExecutionProviders.Cpu);
        var identity = session.ProbeIdentity;
        Assert.Equal(OrtEnv.Instance().GetVersionString(), identity.RuntimeVersion);
        Assert.Equal(RuntimeInformation.OSDescription.Trim(), identity.OperatingSystem);
        Assert.NotEmpty(identity.InstructionSet);
        Assert.Null(identity.DriverVersion);
        Assert.Null(identity.DirectMlVersion);
    }

    /// <summary>The application keeps the result in a store of its own.</summary>
    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_check_survives_json()
    {
        using var session = await OpenAsync();
        var check = session.CheckDevice(Texts, Record, cancellationToken: Ct);
        var read = JsonSerializer.Deserialize<EmbeddingDeviceCheck>(JsonSerializer.Serialize(check))!;
        Assert.Equal((check.Identity, check.Stored, check.Batched), (read.Identity, read.Stored, read.Batched));
        Assert.Equal(check.Current!.Texts, read.Current!.Texts);
        Assert.Equal(check.Current.Vectors.Select(vector => vector.ToArray()), read.Current.Vectors.Select(vector => vector.ToArray()));
        // The texts of the application do not get into a log with the result.
        Assert.DoesNotContain("green", check.ToString(), StringComparison.Ordinal);
    }

    private static void AssertCosines(EmbeddingCosines? actual, double min, double mean, int texts)
    {
        Assert.NotNull(actual);
        Assert.Equal(min, actual.Min, 6);
        Assert.Equal(mean, actual.Mean, 6);
        Assert.Equal(texts, actual.Texts);
    }
}
