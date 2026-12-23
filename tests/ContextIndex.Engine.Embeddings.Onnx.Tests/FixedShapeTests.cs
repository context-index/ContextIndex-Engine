// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Text;
using ContextIndex.Engine.Testing;
using Microsoft.ML.OnnxRuntime;

namespace ContextIndex.Engine.Embeddings.Onnx.Tests;

/// <summary>
/// Devices that know their input sizes in advance (<see cref="IExecutionProviderModule.Shapes"/>), on the processor. That the vectors stay the
/// same is also in <see cref="ReferenceVectorTests"/>.
/// </summary>
public sealed class FixedShapeTests : IDisposable
{
    private readonly TestModel _files = new();
    private readonly List<string> _opened = [];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Graph => Path.Combine(_files.Folder, "model.onnx");

    private IEmbeddingTokenizer Tokenizer => EmbeddingTokenizer.Load(Path.Combine(_files.Folder, "tokenizer.json"));

    public void Dispose() => _files.Dispose();

    /// <summary>A device with shapes; what it configures is up to another one.</summary>
    private sealed class ShapedDevice(IReadOnlyList<EmbeddingInputShape>? shapes, IExecutionProviderModule? inner = null, bool concurrent = true)
        : IExecutionProviderModule
    {
        public string DeviceId => "shaped:0";

        public bool UsesBatches => true;

        public bool AllowsConcurrentRuns => concurrent;

        public IReadOnlyList<EmbeddingInputShape>? Shapes => shapes;

        public void Configure(SessionOptions options) => inner?.Configure(options);
    }

    private static ShapedDevice Device(params EmbeddingInputShape[] shapes) => new(shapes);

    /// <summary>Notes the input sizes of every session that is opened.</summary>
    private InferenceSession Open(IExecutionProviderModule module, string path)
    {
        var session = OnnxEmbeddingProvider.OpenSession(module, path);
        lock (_opened)
        {
            _opened.Add(string.Join('|', session.InputMetadata.Select(input => $"{input.Key}:{string.Join('x', input.Value.Dimensions)}").Order()));
        }
        return session;
    }

    private static string Inputs(int texts, int tokens) => $"attention_mask:{texts}x{tokens}|input_ids:{texts}x{tokens}";

    private OnnxEmbeddingProvider Provider(OnnxEmbeddingOptions options, OnnxEmbeddingModel? model = null) =>
        new(model ?? TestModel.Definition, _files.Source, options with { OpenSession = Open });

    private Task<OnnxEmbeddingSession> OpenAsync(IExecutionProviderModule device, OnnxEmbeddingModel? model = null) =>
        OnnxEmbeddingSession.OpenAsync(model ?? TestModel.Definition, new ModelFolderLease(_files.Folder), device, Tokenizer, Ct);

    private int[] Ids(string text) => Tokenizer.Encode(text, TestModel.Definition.MaxInputTokens);

    private static string Words(int count) => string.Join(' ', Enumerable.Range(0, count).Select(i => i % 3 == 0 ? "red" : i % 3 == 1 ? "green" : "blue"));

    private static void AssertVector(string text, ReadOnlySpan<float> actual)
    {
        var expected = TestModel.Expected(text);
        Assert.Equal(expected.Length, actual.Length);
        for (var i = 0; i < expected.Length; i++)
        {
            Assert.Equal(expected[i], actual[i], tolerance: 1e-5f);
        }
    }

    [Theory]
    [InlineData(1, "8x1")]
    [InlineData(32, "8x32")]
    [InlineData(128, "8x128")]
    [InlineData(129, "8x128 4x129")]
    [InlineData(256, "8x128 4x256")]
    [InlineData(500, "8x128 4x256 2x500")]
    [InlineData(512, "8x128 4x256 2x512")]
    [InlineData(513, "")]
    [InlineData(1024, "")]
    public void The_usual_shapes_end_at_the_limit_of_the_model(int limit, string expected) =>
        Assert.Equal(expected, string.Join(' ', EmbeddingInputShapes.For(limit).Select(shape => $"{shape.Texts}x{shape.Tokens}")));

    [Fact]
    public void A_shape_has_at_least_one_text_and_one_token()
    {
        Assert.Throws<ArgumentOutOfRangeException>("Texts", () => new EmbeddingInputShape(0, 8));
        Assert.Throws<ArgumentOutOfRangeException>("Tokens", () => new EmbeddingInputShape(8, -1));
        Assert.Throws<ArgumentOutOfRangeException>("Tokens", () => new EmbeddingInputShape(8, 8) with { Tokens = 0 });
        Assert.Throws<ArgumentOutOfRangeException>(() => EmbeddingInputShapes.For(0));
        Assert.Equal(new EmbeddingInputShape(8, 16), new EmbeddingInputShape(4, 16) with { Texts = 8 });
    }

    [Fact]
    public void A_device_takes_any_size_unless_it_says_otherwise()
    {
        Assert.Null(ExecutionProviders.Cpu.Shapes);
        Assert.Null(ExecutionProviders.DirectMl().Shapes);
        var shaped = Device(new EmbeddingInputShape(1, 32));
        Assert.Same(shaped.Shapes, ExecutionProviders.WithTuning(shaped, new EmbeddingDeviceTuning()).Shapes);
    }

    /// <summary>The native session really has the sizes, and every batch has the places of the shape its longest text goes to.</summary>
    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task Every_shape_has_a_session_and_the_batches_fill_it()
    {
        // In no order, and one of them twice.
        await using var provider = Provider(new OnnxEmbeddingOptions { Devices = [Device(new(2, 32), new(4, 8), new(2, 32))] });
        await provider.LoadAsync(Ct);
        Assert.Equal([Inputs(4, 8), Inputs(2, 32)], _opened);
        Assert.Equal((EmbeddingDeviceState.Active, true), (provider.Devices[0].State, provider.Devices[0].BatchIndependent));

        // Three long texts: two inferences. Five short ones: one place in the second of them, then one more inference.
        string[] texts = [Words(10), "red", Words(30), "blue", "green red", Words(20), "green", "red blue"];
        var before = provider.Memory.Entries;
        var results = await provider.EmbedAsync(texts, EmbeddingPurpose.Passage, Ct);
        Assert.Equal(3, provider.Memory.Entries - before);
        // By the size of the shape, not by that of the texts: that is what the device computes.
        Assert.Equal(MemoryGate.Estimate(2, 32, TestModel.Dimensions), provider.Memory.Peak);
        foreach (var (text, result) in texts.Zip(results))
        {
            Assert.Null(result.Error);
            AssertVector(text, result.Vector.Span);
        }
    }

    /// <summary>The limits for batches with an open size would only leave places empty.</summary>
    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task Limits_for_batches_do_not_change_a_shape()
    {
        await using var provider = Provider(new OnnxEmbeddingOptions
        {
            Devices = [ExecutionProviders.WithTuning(Device(new EmbeddingInputShape(4, 32)), new EmbeddingDeviceTuning { MaxBatchTokens = 1 })],
            MemoryBudgetBytes = 1,
        });
        var results = await provider.EmbedAsync(["red", "green", "blue", "red red"], EmbeddingPurpose.Passage, Ct);
        Assert.All(results, result => Assert.Null(result.Error));
        Assert.Equal(1, provider.Memory.Entries);
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task Only_the_text_that_causes_a_failure_gets_an_error()
    {
        await using var provider = Provider(new OnnxEmbeddingOptions { Devices = [Device(new EmbeddingInputShape(4, 32))] });
        string[] texts = ["red", TestModel.FailingWord, TestModel.NanWord, "blue"];
        var results = await provider.EmbedAsync(texts, EmbeddingPurpose.Passage, Ct);
        AssertVector("red", results[0].Vector.Span);
        AssertVector("blue", results[3].Vector.Span);
        Assert.Equal(
            [null, EngineMessageCodes.EmbeddingTextFailed, EngineMessageCodes.EmbeddingTextFailed, null], results.Select(result => result.Error?.Code));
    }

    /// <summary>A text is never cut for a device: the next one works, and alone the device says why it cannot.</summary>
    [Theory]
    [InlineData(31)]
    [InlineData(0)]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_device_whose_shapes_are_too_short_is_refused(int longest)
    {
        var graphs = new CountingGraphs();
        var device = longest == 0 ? Device() : Device(new(1, 8), new(1, longest));
        await using var both = Provider(new OnnxEmbeddingOptions { Devices = [device, ExecutionProviders.Cpu], Graphs = graphs });
        AssertVector(Words(30), (await both.EmbedAsync([Words(30)], EmbeddingPurpose.Query, Ct))[0].Vector.Span);
        Assert.Equal(
            [(EmbeddingDeviceState.Failed, EngineMessageCodes.EmbeddingDeviceShapesTooShort), (EmbeddingDeviceState.Active, null)],
            both.Devices.Select(status => (status.State, status.Error)));
        // Nothing was loaded or asked for it.
        Assert.Equal(["cpu"], graphs.Asked);
        Assert.Single(_opened);

        await using var alone = Provider(new OnnxEmbeddingOptions { Devices = [device] });
        var refused = await Assert.ThrowsAsync<EmbeddingException>(() => alone.LoadAsync(Ct));
        Assert.Equal(EngineMessageCodes.EmbeddingDeviceShapesTooShort, refused.ErrorCode);
        Assert.Equal($"The device shaped:0 computes at most {longest} tokens per text, but the embedding model takes 32.", refused.Message);
        Assert.Equal(refused.Message, (await Assert.ThrowsAsync<EmbeddingException>(() => OpenAsync(device))).Message);
    }

    private sealed class CountingGraphs : IModelGraphSource
    {
        public List<string> Asked { get; } = [];

        public ValueTask<ModelGraphLease?> OpenGraphAsync(
            OnnxEmbeddingModel model, ModelFolderLease folder, string deviceId, CancellationToken cancellationToken = default)
        {
            Asked.Add(deviceId);
            return new((ModelGraphLease?)null);
        }
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_session_takes_what_a_shape_holds_and_refuses_the_rest()
    {
        using var session = await OpenAsync(Device(new(4, 8), new(2, 32)));
        // One place stays free, and its result is thrown away. The padded length of the caller does not matter.
        var vectors = session.Run([Ids("red"), Ids(TestModel.NanWord), Ids("blue green")], 31, Ct);
        Assert.Equal(3, vectors.Length);
        AssertVector("red", vectors[0]);
        Assert.Null(vectors[1]);
        AssertVector("blue green", vectors[2]);
        AssertVector(Words(30), Assert.Single(session.Run([Ids(Words(30))], 32, Ct)));

        Assert.Throws<ArgumentException>("texts", () => session.Run([.. Enumerable.Repeat(Ids("red"), 5)], 8, Ct));
        Assert.Throws<ArgumentException>("texts", () => session.Run([Ids(Words(30)), Ids("red"), Ids("red")], 32, Ct));
        Assert.Throws<ArgumentException>("texts", () => session.Run([[.. Enumerable.Repeat(4, 33)]], 33, Ct));
        AssertVector("red", Assert.Single(session.Run([Ids("red")], 3, Ct)));
    }

    /// <summary>Shapes of the same length: a query alone need not pay for the places of a batch.</summary>
    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_text_alone_goes_to_the_smallest_shape()
    {
        await using var provider = Provider(new OnnxEmbeddingOptions { Devices = [Device(new(4, 32), new(1, 32))] });
        await provider.EmbedAsync(["red"], EmbeddingPurpose.Query, Ct);
        Assert.Equal(MemoryGate.Estimate(1, 32, TestModel.Dimensions), provider.Memory.Peak);
        await provider.EmbedAsync(["red", "blue", "green", "red red"], EmbeddingPurpose.Passage, Ct);
        Assert.Equal(MemoryGate.Estimate(4, 32, TestModel.Dimensions), provider.Memory.Peak);
        Assert.Equal(2, provider.Memory.Entries);
    }

    /// <summary>The probe vectors of an index do not depend on the shapes of the device that computes them.</summary>
    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task The_probes_are_those_of_a_device_without_shapes()
    {
        using var free = await OpenAsync(ExecutionProviders.Cpu);
        using var shaped = await OpenAsync(Device(new(4, 8), new(2, 32)));
        Assert.Equal(1, EmbeddingProbes.Compare(free.ComputeProbes(Ct)!, shaped.ComputeProbes(Ct)!), 6);
    }

    /// <summary>
    /// The mean of this graph includes the padding, so a text has another vector in every shape. The short probe texts reach only the first one:
    /// without the comparison the mistake would come to light in the index.
    /// </summary>
    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_device_whose_shapes_give_other_vectors_is_not_used()
    {
        _files.WriteGraph("model.onnx", TestGraph.Pooled);
        var model = TestModel.Definition with { Pooling = EmbeddingPooling.Model };
        var profiled = new ProfiledDevice(_files.Root, concurrent: true);
        var device = new ShapedDevice([new(1, 16), new(1, 32)], profiled);
        await using var provider = Provider(new OnnxEmbeddingOptions { Devices = [device, ExecutionProviders.Cpu] }, model);
        await provider.LoadAsync(Ct);
        Assert.Equal(
            [(EmbeddingDeviceState.Failed, nameof(NotSupportedException)), (EmbeddingDeviceState.Active, null)],
            provider.Devices.Select(status => (status.State, status.Error)));
        // Both of its sessions were freed.
        Assert.Equal(2, profiled.FreedSessions().Count);

        var refused = await Assert.ThrowsAsync<EmbeddingException>(() => OpenAsync(device, model));
        Assert.Equal(EngineMessageCodes.EmbeddingDeviceUnavailable, refused.ErrorCode);
        Assert.IsType<NotSupportedException>(refused.InnerException);
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_device_whose_vectors_depend_on_the_batch_gets_one_text_at_a_time()
    {
        _files.WriteGraph("model.onnx", TestGraph.BatchDependent);
        // Short texts: in a long shape the padding, which is the same for all, would hide the other text of the batch.
        await using var provider = Provider(
            new OnnxEmbeddingOptions { Devices = [Device(new EmbeddingInputShape(2, 8))] }, TestModel.Definition with { MaxInputTokens = 8 });
        var alone = await provider.EmbedAsync(["red"], EmbeddingPurpose.Passage, Ct);
        Assert.False(Assert.Single(provider.Devices).BatchIndependent);
        var together = await provider.EmbedAsync(["blue", "red", "green"], EmbeddingPurpose.Passage, Ct);
        Assert.Equal(4, provider.Memory.Entries);
        Assert.Equal(alone[0].Vector.ToArray(), together[1].Vector.ToArray());
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task Every_slot_has_all_shapes_where_a_session_runs_one_inference_at_a_time()
    {
        var device = new ShapedDevice([new(2, 8), new(1, 32)], concurrent: false);
        await using var provider = Provider(new OnnxEmbeddingOptions { Devices = [device], BatchesPerDevice = 2 });
        string[] texts = [.. Enumerable.Range(1, 30).Select(Words)];
        var results = await provider.EmbedAsync(texts, EmbeddingPurpose.Passage, Ct);
        Assert.Equal([Inputs(2, 8), Inputs(1, 32), Inputs(2, 8), Inputs(1, 32)], _opened);
        foreach (var (text, result) in texts.Zip(results))
        {
            AssertVector(text, result.Vector.Span);
        }
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_shape_that_cannot_be_opened_frees_the_others()
    {
        var profiled = new ProfiledDevice(_files.Root, concurrent: true);
        await using var provider = new OnnxEmbeddingProvider(TestModel.Definition, _files.Source, new OnnxEmbeddingOptions
        {
            Devices = [new ShapedDevice([new(4, 8), new(2, 32)], profiled), ExecutionProviders.Cpu],
            OpenSession = (module, path) => profiled.Sessions == 1 && module.DeviceId != "cpu"
                ? throw new InvalidOperationException()
                : OnnxEmbeddingProvider.OpenSession(module, path),
        });
        await provider.LoadAsync(Ct);
        Assert.Equal([nameof(InvalidOperationException), null], provider.Devices.Select(status => status.Error));
        Assert.Single(profiled.FreedSessions());
    }

    /// <summary>A compiler can need minutes per shape, so a load that is not wanted any more ends before the next one.</summary>
    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_cancelled_load_opens_no_further_shape()
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var opened = 0;
        await using var provider = new OnnxEmbeddingProvider(TestModel.Definition, _files.Source, new OnnxEmbeddingOptions
        {
            Devices = [Device(new(4, 8), new(2, 32))],
            OpenSession = (module, path) =>
            {
                opened++;
                var session = OnnxEmbeddingProvider.OpenSession(module, path);
                stop.Cancel();
                return session;
            },
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => provider.LoadAsync(stop.Token));
        Assert.Equal(1, opened);
        Assert.False(provider.IsLoaded);
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_measurement_uses_the_batches_of_the_shapes()
    {
        var profiled = new ProfiledDevice(_files.Root, concurrent: true);
        int[][] texts = [Ids(Words(20)), .. Enumerable.Repeat(Ids("red"), 5)];
        using (var session = await OpenAsync(new ShapedDevice([new(3, 32)], profiled)))
        {
            // One token per batch would be single texts.
            var measured = session.Measure(texts, new EmbeddingDeviceTuning { MaxBatchTokens = 1 }, TimeSpan.Zero, Ct);
            Assert.Equal((6, 22L + 5 * 3), (measured.Texts, measured.Tokens));
            Assert.Throws<ArgumentException>("texts", () => session.Measure([[.. Enumerable.Repeat(4, 33)]], new(), TimeSpan.Zero, Ct));
        }
        // One to warm up, then two batches of three.
        Assert.Equal(3, Assert.Single(profiled.FreedSessions()).Count);
    }

    /// <summary>The sizes are read from the bytes: the path of such a graph is the folder with its weights.</summary>
    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_graph_in_memory_gets_the_shapes_too()
    {
        var profiled = new ProfiledDevice(_files.Root, concurrent: true);
        var graphs = new MemoryGraphs(_files.GraphWithoutWeights());
        string[] texts = ["red", Words(20), "blue green"];
        await using (var provider = Provider(new OnnxEmbeddingOptions { Devices = [new ShapedDevice([new(2, 8), new(1, 32)], profiled)], Graphs = graphs }))
        {
            var results = await provider.EmbedAsync(texts, EmbeddingPurpose.Passage, Ct);
            Assert.Equal(EmbeddingDeviceState.Active, Assert.Single(provider.Devices).State);
            foreach (var (text, result) in texts.Zip(results))
            {
                Assert.Null(result.Error);
                AssertVector(text, result.Vector.Span);
            }
        }
        // No session came from a file, and there was one per shape.
        Assert.Empty(_opened);
        Assert.Equal(2, profiled.FreedSessions().Count());

        using var session = await OnnxEmbeddingSession.OpenAsync(
            TestModel.Definition, new ModelFolderLease(_files.Folder), Device(new EmbeddingInputShape(2, 32)), Tokenizer, graphs, Ct);
        AssertVector("red", Assert.Single(session.Run([Ids("red")], 32, Ct)));
    }

    private sealed class MemoryGraphs(byte[] graph) : IModelGraphSource
    {
        public ValueTask<ModelGraphLease?> OpenGraphAsync(
            OnnxEmbeddingModel model, ModelFolderLease folder, string deviceId, CancellationToken cancellationToken = default) =>
            new(new ModelGraphLease(graph, folder.Folder));
    }

    /// <summary>A graph that was made for one shape, for example by a compiler, needs no names for its sizes.</summary>
    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_graph_that_has_the_shape_already_works_only_with_it()
    {
        // A size is a number (field 1) instead of a name (field 2); the long form of the number keeps the length of the file.
        ReplaceInGraph([0x12, 5, .. "batch"u8], [8, 0x82, 0x80, 0x80, 0x80, 0x80, 0]);
        ReplaceInGraph([0x12, 6, .. "length"u8], [8, 0xA0, 0x80, 0x80, 0x80, 0x80, 0x80, 0]);
        Assert.All(GraphInputs.Read(Graph), input => Assert.Equal([new(2, null), new(32, null)], input.Dimensions));

        using (var session = await OpenAsync(Device(new EmbeddingInputShape(2, 32))))
        {
            AssertVector("red", Assert.Single(session.Run([Ids("red")], 32, Ct)));
        }
        var refused = await Assert.ThrowsAsync<EmbeddingException>(() => OpenAsync(Device(new EmbeddingInputShape(4, 32))));
        Assert.IsType<NotSupportedException>(refused.InnerException);
    }

    private void ReplaceInGraph(byte[] old, byte[] with)
    {
        var graph = File.ReadAllBytes(Graph);
        Assert.Equal(old.Length, with.Length);
        for (int at; (at = graph.AsSpan().IndexOf(old)) >= 0;)
        {
            with.CopyTo(graph, at);
        }
        File.WriteAllBytes(Graph, graph);
    }

    public static TheoryData<string, bool> Sizes => new()
    {
        { "input_ids:batch,length attention_mask:batch,length", true },
        { "input_ids:2,length", true },
        { "input_ids:2,8", true },
        { "input_ids:batch,length table:7,4", true },
        { "input_ids:2,9", false },
        { "input_ids:-1,length", false },
        { "input_ids:same,same", false },
        { "input_ids:?,length", false },
        { "input_ids:batch", false },
        { "input_ids:batch,length past_key_values.0.key:batch,16,past,64", false },
    };

    [Theory]
    [MemberData(nameof(Sizes))]
    public void Only_named_sizes_can_be_fixed(string inputs, bool possible)
    {
        GraphInput[] graph = [.. inputs.Split(' ').Select(input => input.Split(':')).Select(parts => new GraphInput(
            parts[0],
            [.. parts[1].Split(',').Select(size =>
                size == "?" ? default : int.TryParse(size, out var number) ? new GraphDimension(number, null) : new(null, size))]))];
        var shape = new EmbeddingInputShape(2, 8);
        var device = Device(shape);
        if (possible)
        {
            Assert.Equal(device.DeviceId, FixedShapes.Device(device, graph, shape).DeviceId);
        }
        else
        {
            Assert.Throws<NotSupportedException>(() => FixedShapes.Device(device, graph, shape));
        }
    }

    [Fact]
    public void The_inputs_of_a_graph_are_read_with_the_names_of_their_sizes()
    {
        var expected = "input_ids:batch,length attention_mask:batch,length";
        string Describe(string path) => string.Join(' ', GraphInputs.Read(path).Select(
            input => $"{input.Name}:{string.Join(',', input.Dimensions.Select(size => size.Name))}"));
        Assert.Equal(expected, Describe(Graph));
        Assert.Equal(expected, Describe(Path.Combine(AppContext.BaseDirectory, "ReferenceData", "model.onnx")));
    }

    /// <summary>A file that ends early or has another byte gives an answer or the one exception for it, and it always ends.</summary>
    [Fact]
    public void A_damaged_graph_file_is_recognised()
    {
        var graph = File.ReadAllBytes(Graph);
        var refused = 0;
        for (var length = 0; length < graph.Length; length++)
        {
            Try(graph[..length]);
        }
        Assert.InRange(refused, graph.Length / 2, graph.Length);
        for (var at = 0; at < graph.Length; at++)
        {
            byte[] changed = [.. graph];
            changed[at] ^= 0xFF;
            Try(changed);
        }
        Assert.Throws<InvalidDataException>(() => GraphInputs.Read(new MemoryStream(Encoding.UTF8.GetBytes("not a graph"))));

        void Try(byte[] file)
        {
            try
            {
                GraphInputs.Read(new MemoryStream(file));
            }
            catch (InvalidDataException)
            {
                refused++;
            }
        }
    }
}
