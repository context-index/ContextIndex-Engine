// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Testing;
using Microsoft.ML.OnnxRuntime;

namespace ContextIndex.Engine.Embeddings.Onnx.Tests;

/// <summary>The public session of one device: the vectors and codes of the provider, and a lifetime that is safe with several threads.</summary>
public sealed class OnnxEmbeddingSessionTests : IDisposable
{
    private static readonly string Reference = Path.Combine(AppContext.BaseDirectory, "ReferenceData");

    private readonly TestModel _files = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private IEmbeddingTokenizer Tokenizer => EmbeddingTokenizer.Load(Path.Combine(_files.Folder, "tokenizer.json"));

    public void Dispose() => _files.Dispose();

    private Task<OnnxEmbeddingSession> OpenAsync(
        IExecutionProviderModule? device = null, OnnxEmbeddingModel? model = null, IReadOnlyCollection<string>? checkedFiles = null,
        IEmbeddingTokenizer? tokenizer = null, CancellationToken cancellationToken = default) =>
        OnnxEmbeddingSession.OpenAsync(
            model ?? TestModel.Definition, new ModelFolderLease(_files.Folder, checkedFiles), device ?? ExecutionProviders.Cpu, tokenizer ?? Tokenizer,
            cancellationToken);

    private int[] Ids(string text) => Tokenizer.Encode(text, TestModel.Definition.MaxInputTokens);

    private static void AssertVector(float[] expected, float[]? actual)
    {
        Assert.NotNull(actual);
        Assert.Equal(expected.Length, actual.Length);
        for (var i = 0; i < expected.Length; i++)
        {
            Assert.Equal(expected[i], actual[i], tolerance: 1e-5f);
        }
    }

    private sealed class Device(Action<SessionOptions> configure, bool concurrent = true) : IExecutionProviderModule
    {
        public string DeviceId => "test:0";

        public bool UsesBatches => true;

        public bool AllowsConcurrentRuns => concurrent;

        public void Configure(SessionOptions options) => configure(options);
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

    private sealed class ReferenceFolder : IEmbeddingModelSource
    {
        public ValueTask<string?> FindModelFolderAsync(string modelId, CancellationToken cancellationToken = default) => new(Reference);
    }

    /// <summary>Vectors and probes, bit for bit: an application can share an index between its own sessions and the provider.</summary>
    [Theory]
    [MemberData(nameof(VectorPoolingTests.Runs), MemberType = typeof(VectorPoolingTests))]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_session_gives_the_vectors_and_the_probes_of_the_provider(string kind, EmbeddingPooling pooling)
    {
        string[] texts = ["the red house", "Straße Ωμέγα 订单 😀", "", string.Concat(Enumerable.Repeat("a long text ", 40))];
        var model = new OnnxEmbeddingModel
        {
            Id = "reference", Revision = "1", ModelDimensions = 8, Pooling = pooling, MaxInputTokens = 32, TokenizerFile = $"tokenizer-{kind}.json",
        };
        var stored = new MemoryProbes();
        await using var provider = new OnnxEmbeddingProvider(model, new ReferenceFolder(), new OnnxEmbeddingOptions { ProbeVectors = stored });
        var expected = await provider.EmbedAsync(texts, EmbeddingPurpose.Passage, Ct);

        var tokenizer = EmbeddingTokenizer.Load(Path.Combine(Reference, model.TokenizerFile));
        using var session = await OnnxEmbeddingSession.OpenAsync(model, new ModelFolderLease(Reference), ExecutionProviders.Cpu, tokenizer, Ct);
        Assert.Same(model, session.Model);
        Assert.Equal("cpu", session.DeviceId);
        foreach (var (text, result) in texts.Zip(expected))
        {
            var ids = tokenizer.Encode(text, model.MaxInputTokens);
            Assert.Equal(result.Vector.ToArray(), Assert.Single(session.Run([ids], ids.Length, Ct)));
        }

        var (key, vectors) = Assert.Single(stored.Vectors);
        Assert.Equal(key, EmbeddingProbes.KeyFor(model.Space));
        var probes = session.ComputeProbes(Ct);
        Assert.NotNull(probes);
        Assert.Equal(vectors.Select(vector => vector.ToArray()), probes.Select(vector => vector.ToArray()));
        Assert.Equal(1, EmbeddingProbes.Compare(vectors, probes), 6);
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_padded_batch_keeps_the_order_and_has_null_for_a_vector_that_cannot_be_used()
    {
        using var session = await OpenAsync(cancellationToken: Ct);
        var vectors = session.Run([Ids("red"), Ids(TestModel.NanWord), Ids("blue green red blue")], 9, Ct);
        Assert.Equal(3, vectors.Length);
        AssertVector(TestModel.Expected("red"), vectors[0]);
        Assert.Null(vectors[1]);
        AssertVector(TestModel.Expected("blue green red blue"), vectors[2]);
    }

    /// <summary>The way out for an index that has vectors but no probe vectors: the device that made it writes them, before any other one loads.</summary>
    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task Probes_of_the_device_that_made_the_index_refuse_another_one()
    {
        var stored = new MemoryProbes();
        using (var maker = await OpenAsync(cancellationToken: Ct))
        {
            stored.Vectors[EmbeddingProbes.KeyFor(TestModel.Definition.Space)] = maker.ComputeProbes(Ct)!;
        }
        var options = new OnnxEmbeddingOptions { ProbeVectors = stored };
        await using (var same = new OnnxEmbeddingProvider(TestModel.Definition, _files.Source, options))
        {
            await same.LoadAsync(Ct);
        }
        _files.WriteGraph("model.onnx", TestGraph.Plain, seed: 2);
        await using var other = new OnnxEmbeddingProvider(TestModel.Definition, _files.Source, options);
        var exception = await Assert.ThrowsAsync<EmbeddingException>(() => other.LoadAsync(Ct));
        Assert.Equal(EngineMessageCodes.EmbeddingDeviceMismatch, exception.ErrorCode);
        using var session = await OpenAsync(cancellationToken: Ct);
        Assert.InRange(EmbeddingProbes.Compare(stored.Vectors.Values.Single(), session.ComputeProbes(Ct)!), -1, 0.99);
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_device_without_usable_probe_vectors_has_none()
    {
        _files.WriteFixedGraph("model.onnx", [0, 0, 0, 0]);
        using var session = await OpenAsync(cancellationToken: Ct);
        Assert.Null(session.ComputeProbes(Ct));
    }

    [Fact]
    public void Probes_that_cannot_be_compared_have_no_similarity()
    {
        ReadOnlyMemory<float> x = new float[] { 1, 0 }, y = new float[] { 1, 1 }, longer = new float[] { 1, 0, 0 }, nan = new[] { float.NaN, 0 };
        Assert.Equal(1, EmbeddingProbes.Compare([x, y], [x, y]), 12);
        // The smallest one counts.
        Assert.Equal(Math.Sqrt(0.5), EmbeddingProbes.Compare([x, x], [x, y]), 12);
        Assert.Equal(0, EmbeddingProbes.Compare([x, y], [x]));
        Assert.Equal(0, EmbeddingProbes.Compare([], []));
        Assert.Equal(0, EmbeddingProbes.Compare([x], [longer]));
        Assert.Equal(0, EmbeddingProbes.Compare([x, x], [x, nan]));
        Assert.Equal(0, EmbeddingProbes.Compare([ReadOnlyMemory<float>.Empty], [ReadOnlyMemory<float>.Empty]));
        Assert.Throws<ArgumentNullException>("stored", () => EmbeddingProbes.Compare(null!, []));
        Assert.Throws<ArgumentNullException>("current", () => EmbeddingProbes.Compare([], null!));
        Assert.Throws<ArgumentNullException>("space", () => EmbeddingProbes.KeyFor(null!));
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task Opening_fails_with_the_codes_of_the_provider()
    {
        async Task<string> CodeAsync(OnnxEmbeddingModel? model = null, IExecutionProviderModule? device = null, string[]? checkedFiles = null) =>
            (await Assert.ThrowsAsync<EmbeddingException>(() => OpenAsync(device, model, checkedFiles, cancellationToken: Ct))).ErrorCode;

        Assert.Equal(EngineMessageCodes.EmbeddingModelMissing, await CodeAsync(TestModel.Definition with { ModelFile = "absent.onnx" }));
        Assert.Equal(EngineMessageCodes.EmbeddingModelMissing, await CodeAsync(TestModel.Definition with { TokenizerFile = "absent.json" }));
        Assert.Equal(EngineMessageCodes.EmbeddingModelInvalid, await CodeAsync(checkedFiles: ["model.onnx"]));
        Assert.Equal(EngineMessageCodes.EmbeddingModelInvalid, await CodeAsync(checkedFiles: ["tokenizer.json"]));
        Assert.Equal(EngineMessageCodes.EmbeddingModelInvalid, await CodeAsync(TestModel.Definition with { Pooling = EmbeddingPooling.Model }));
        await File.WriteAllTextAsync(Path.Combine(_files.Folder, "text.onnx"), "not a model", Ct);
        Assert.Equal(EngineMessageCodes.EmbeddingDeviceUnavailable, await CodeAsync(TestModel.Definition with { ModelFile = "text.onnx" }));
        Assert.Equal(EngineMessageCodes.EmbeddingDeviceUnavailable, await CodeAsync(device: new Device(_ => throw new NotSupportedException())));
        // Not the cancellation of the caller.
        Assert.Equal(EngineMessageCodes.EmbeddingDeviceUnavailable, await CodeAsync(device: new Device(_ => throw new OperationCanceledException())));
        Assert.Equal(EngineMessageCodes.EmbeddingRuntimeMissing, await CodeAsync(device: new Device(_ => throw new DllNotFoundException())));
        Assert.Equal(
            EngineMessageCodes.GpuAdapterMissing,
            await CodeAsync(device: ExecutionProviders.DirectMlAdapter("gone", () => [], (_, _) => Assert.Fail("No adapter was found."))));

        using var session = await OpenAsync(checkedFiles: ["model.onnx", "tokenizer.json"], cancellationToken: Ct);
        AssertVector(TestModel.Expected("red"), session.Run([Ids("red")], 3, Ct)[0]);
    }

    [Fact]
    public async Task Opening_checks_its_arguments()
    {
        var folder = new ModelFolderLease(_files.Folder);
        await Assert.ThrowsAsync<ArgumentNullException>("model", () => OnnxEmbeddingSession.OpenAsync(null!, folder, ExecutionProviders.Cpu, Tokenizer, Ct));
        await Assert.ThrowsAsync<ArgumentNullException>("folder", () => OnnxEmbeddingSession.OpenAsync(TestModel.Definition, null!, ExecutionProviders.Cpu, Tokenizer, Ct));
        await Assert.ThrowsAsync<ArgumentNullException>("device", () => OnnxEmbeddingSession.OpenAsync(TestModel.Definition, folder, null!, Tokenizer, Ct));
        await Assert.ThrowsAsync<ArgumentNullException>("tokenizer", () => OnnxEmbeddingSession.OpenAsync(TestModel.Definition, folder, ExecutionProviders.Cpu, null!, Ct));
        await Assert.ThrowsAsync<ArgumentException>(() => OpenAsync(model: TestModel.Definition with { ModelFile = "../model.onnx" }));
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task Running_checks_its_arguments()
    {
        using var session = await OpenAsync(cancellationToken: Ct);
        void Refused(string argument, IReadOnlyList<int[]> texts, int length) =>
            Assert.Equal(argument, Assert.ThrowsAny<ArgumentException>(() => session.Run(texts, length, Ct)).ParamName);

        Refused("texts", null!, 3);
        Refused("texts", [], 3);
        Refused("texts", [[2, 4, 3], null!], 3);
        Refused("texts", [[2, 4, 3], []], 3);
        Refused("texts", [[2, 4, 3]], 2);
        // In the graph, -7 would be the row of "red", counted from the end.
        Refused("texts", [[2, -7, 3]], 3);
        Refused("paddedLength", [[2, 4, 3]], 0);
        Refused("paddedLength", [[2], [2]], int.MaxValue);
        AssertVector(TestModel.Expected("red"), session.Run([[2, 4, 3]], 3, Ct)[0]);
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_failed_inference_has_its_cause_and_leaves_the_session_usable()
    {
        using var session = await OpenAsync(new Device(_ => { }, concurrent: false), cancellationToken: Ct);
        var exception = Assert.Throws<EmbeddingException>(() => session.Run([Ids("red"), Ids(TestModel.FailingWord)], 3, Ct));
        Assert.Equal(EngineMessageCodes.EmbeddingTextFailed, exception.ErrorCode);
        Assert.IsType<OnnxRuntimeException>(exception.InnerException);
        Assert.Equal(nameof(OnnxRuntimeException), exception.EngineMessage.Args["Error"]);
        Assert.Equal(exception.InnerException.Message, exception.EngineMessage.Args["Message"]);
        Assert.NotEmpty(exception.EngineMessage.Args["Message"]);
        AssertVector(TestModel.Expected("red"), session.Run([Ids("red")], 3, Ct)[0]);

        using var wrong = await OpenAsync(model: TestModel.Definition with { ModelDimensions = 5 }, cancellationToken: Ct);
        Assert.IsType<InvalidDataException>(Assert.Throws<EmbeddingException>(() => wrong.Run([Ids("red")], 3, Ct)).InnerException);
    }

    /// <summary>The token is cancelled when the options are ready: only ONNX Runtime itself can stop after that, and there is no second attempt.</summary>
    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task Cancelling_stops_the_loading_inside_onnx_runtime()
    {
        using var cancelled = new CancellationTokenSource();
        var attempts = 0;
        var device = new Device(_ =>
        {
            attempts++;
            cancelled.Cancel();
        });
        Assert.Throws<OperationCanceledException>(
            () => OnnxEmbeddingProvider.OpenSession(device, Path.Combine(_files.Folder, "model.onnx"), cancelled.Token));
        Assert.Equal(1, attempts);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => OpenAsync(device, cancellationToken: cancelled.Token));

        using var during = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => OpenAsync(new Device(_ => during.Cancel()), cancellationToken: during.Token));
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task Cancelling_ends_a_call_also_while_it_waits_for_its_turn()
    {
        using var session = await OpenAsync(new Device(_ => { }, concurrent: false), cancellationToken: Ct);
        using var before = new CancellationTokenSource();
        await before.CancelAsync();
        Assert.ThrowsAny<OperationCanceledException>(() => session.Run([Ids("red")], 3, before.Token));

        // The place of an inference that runs.
        await session.Turn!.WaitAsync(Ct);
        using var waiting = new CancellationTokenSource();
        var cancelled = Task.Run(() => session.Run([Ids("red")], 3, waiting.Token), Ct);
        var next = Task.Run(() => session.Run([Ids("blue")], 3, Ct), Ct);
        await waiting.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled);
        Assert.False(next.IsCompleted);
        session.Turn.Release();
        AssertVector(TestModel.Expected("blue"), (await next)[0]);
    }

    /// <summary>A tokenizer that stops inside <see cref="OnnxEmbeddingSession.ComputeProbes"/>, so that a call is certainly running.</summary>
    private sealed class PausingTokenizer(IEmbeddingTokenizer inner) : IEmbeddingTokenizer, IDisposable
    {
        public SemaphoreSlim Reached { get; } = new(0);

        public SemaphoreSlim Continue { get; } = new(0);

        public int PadId => inner.PadId;

        public int[] Encode(string text, int maxTokens)
        {
            Reached.Release();
            Continue.Wait(Ct);
            return inner.Encode(text, maxTokens);
        }

        public void Dispose()
        {
            Reached.Dispose();
            Continue.Dispose();
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task Disposing_returns_at_once_and_the_last_call_frees_the_model(bool concurrent)
    {
        using var tokenizer = new PausingTokenizer(Tokenizer);
        var device = new ProfiledDevice(_files.Root, concurrent);
        var session = await OpenAsync(device, tokenizer: tokenizer, cancellationToken: Ct);
        var running = Task.Run(() => session.ComputeProbes(Ct), Ct);
        await tokenizer.Reached.WaitAsync(Ct);

        session.Dispose();
        session.Dispose();
        Assert.Throws<ObjectDisposedException>(() => session.Run([Ids("red")], 3, Ct));
        Assert.Throws<ObjectDisposedException>(() => session.ComputeProbes(Ct));
        Assert.False(running.IsCompleted);
        Assert.Empty(device.FreedSessions());

        // Three inferences begin after Dispose: the session is still there for them.
        tokenizer.Continue.Release(3);
        Assert.Equal(3, (await running)!.Count);
        Assert.Equal(3, Assert.Single(device.FreedSessions()).Count);
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task Calls_of_many_threads_finish_or_are_refused_when_the_session_is_disposed()
    {
        for (var round = 0; round < 20; round++)
        {
            var session = await OpenAsync(new Device(_ => { }, concurrent: round % 2 == 0), cancellationToken: Ct);
            var ids = Ids("red green blue");
            var expected = TestModel.Expected("red green blue");
            using var started = new CountdownEvent(4);
            var calls = Enumerable.Range(0, 4).Select(_ => Task.Factory.StartNew(
                () =>
                {
                    AssertVector(expected, session.Run([ids], ids.Length, Ct)[0]);
                    started.Signal();
                    try
                    {
                        while (true)
                        {
                            AssertVector(expected, session.Run([ids], ids.Length, Ct)[0]);
                        }
                    }
                    catch (ObjectDisposedException)
                    {
                        // The only way out.
                    }
                }, Ct, TaskCreationOptions.LongRunning, TaskScheduler.Default)).ToArray();
            started.Wait(Ct);
            session.Dispose();
            await Task.WhenAll(calls);
        }
    }

    /// <summary>The second case shows that the test would see an overlap.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task Inferences_wait_for_each_other_on_a_device_that_runs_one_at_a_time(bool concurrent)
    {
        const int Threads = 8, Runs = 150;
        var device = new ProfiledDevice(_files.Root, concurrent);
        int[][] batch = [.. Enumerable.Repeat(Ids("red green blue"), 32)];
        using (var session = await OpenAsync(device, cancellationToken: Ct))
        {
            using var start = new Barrier(Threads);
            await Task.WhenAll(Enumerable.Range(0, Threads).Select(_ => Task.Factory.StartNew(
                () =>
                {
                    start.SignalAndWait(Ct);
                    for (var i = 0; i < Runs; i++)
                    {
                        session.Run(batch, 256, Ct);
                    }
                }, Ct, TaskCreationOptions.LongRunning, TaskScheduler.Default)));
        }
        var runs = Assert.Single(device.FreedSessions());
        Assert.Equal(Threads * Runs, runs.Count);
        Assert.Equal(concurrent, ProfiledDevice.Overlaps(runs));
    }
}
