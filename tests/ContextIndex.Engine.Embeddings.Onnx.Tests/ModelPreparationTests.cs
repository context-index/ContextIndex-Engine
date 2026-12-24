// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Diagnostics;
using System.Globalization;
using System.Text;
using ContextIndex.Engine.Testing;
using Microsoft.ML.OnnxRuntime;

namespace ContextIndex.Engine.Embeddings.Onnx.Tests;

/// <summary>
/// Preparing a model in a helper process. No NPU is needed: the processor takes its place, and a made-up helper that of a compiler that fails.
/// </summary>
[Collection(nameof(ChildProcess))]
public sealed class ModelPreparationTests : IDisposable
{
    private const string FakeApp = "ContextIndex.Engine.Embeddings.Onnx.FakeHelper";

    private static readonly EmbeddingInputShape[] Shapes = [new(2, 8), new(1, 32)];

    /// <summary>The processor, as a device behind a target.</summary>
    private static readonly OnnxProviderTarget Processor = new("prepared:0", "CPUExecutionProvider")
    {
        Kind = EmbeddingDeviceKind.Cpu, UsesBatches = true, Shapes = Shapes,
    };

    private readonly TestModel _files = new();
    private readonly string _root = Directory.CreateTempSubdirectory("ci-engine-prepared-").FullName;
    private readonly List<string> _opened = [];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Cache => Path.Combine(_root, "cache");

    private string Notes => Path.Combine(_root, "notes.txt");

    private ModelFolderLease Folder => new(_files.Folder);

    public void Dispose()
    {
        _files.Dispose();
        Directory.Delete(_root, recursive: true);
    }

    private OnnxHelperCommand Fake(string mode)
    {
        var tests = Path.Combine(PackageClosure.RepositoryRoot(), "tests");
        var folder = Path.Combine(tests, FakeApp, Path.GetRelativePath(
            Path.Combine(tests, typeof(ModelPreparationTests).Assembly.GetName().Name!), AppContext.BaseDirectory));
        return new OnnxHelperCommand(OnnxHelperCommand.DotnetHost().FileName, ["exec", Path.Combine(folder, FakeApp + ".dll"), mode, Notes]);
    }

    private Task<ModelPreparation> PrepareAsync(
        OnnxProviderTarget? target = null, string? fake = null, TimeSpan? timeout = null, IProgress<ModelPreparationProgress>? progress = null,
        CancellationToken? cancellationToken = null) =>
        OnnxModelPreparation.RunAsync(
            TestModel.Definition, Folder, target ?? Processor,
            new ModelPreparationOptions(Cache) { Helper = fake is null ? null : Fake(fake), Timeout = timeout ?? TimeSpan.FromMinutes(5) }, progress,
            cancellationToken ?? Ct);

    private ModelPreparation? Find(OnnxProviderTarget? target = null) =>
        OnnxModelPreparation.Find(TestModel.Definition, Folder, target ?? Processor, Cache);

    private static (ModelPreparationState, string?, string?) Outcome(ModelPreparation? result) =>
        (result!.State, result.Problem?.Code, result.Problem?.Args.Values.SingleOrDefault());

    private static (ModelPreparationState, string?, string?) Reason(ModelPreparationState state, string reason) =>
        (state, EngineMessageCodes.EmbeddingPreparationFailed, reason);

    /// <summary>The folders of the runs of all keys.</summary>
    private string[] Runs() => Directory.Exists(Cache)
        ? [.. Directory.GetDirectories(Cache).SelectMany(key => Directory.GetDirectories(key))] : [];

    private OnnxEmbeddingProvider Provider(OnnxProviderTarget target, params IExecutionProviderModule[] others) =>
        new(TestModel.Definition, _files.Source, new OnnxEmbeddingOptions
        {
            Devices = [ExecutionProviders.Provider(target), .. others],
            OpenSession = (module, path) =>
            {
                lock (_opened)
                {
                    _opened.Add(path);
                }
                return OnnxEmbeddingProvider.OpenSession(module, path);
            },
        });

    private sealed class Reports : IProgress<ModelPreparationProgress>
    {
        public List<ModelPreparationProgress> All { get; } = [];

        public void Report(ModelPreparationProgress value) => All.Add(value);
    }

    // With the real helper.

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_prepared_model_is_found_again_and_gives_the_vectors_of_the_processor()
    {
        var reports = new Reports();
        var result = await PrepareAsync(progress: reports);
        Assert.Equal((ModelPreparationState.Ready, null, null), Outcome(result));
        Assert.Equal(Shapes, result.Shapes.Select(shape => shape.Shape));
        Assert.All(result.Shapes, shape =>
        {
            Assert.True(shape.CompileTime > TimeSpan.Zero && shape.RunTime > TimeSpan.Zero);
            Assert.InRange(shape.MinCosine, 0.99999, 1.00001);
            Assert.True(shape.ProviderShare is null or 1);
        });
        Assert.Equal([new(0, 2, Shapes[0]), new(1, 2, Shapes[1]), new ModelPreparationProgress(2, 2, null)], reports.All);

        var run = Assert.Single(Runs());
        Assert.Equal(["s0", "s1"], Directory.GetDirectories(run).Select(Path.GetFileName).Order());
        for (var i = 0; i < Shapes.Length; i++)
        {
            var graph = Path.Combine(run, $"s{i}", PreparedModel.GraphFile);
            // Fixed in the file itself: the compiler of a vendor has seen the sizes.
            Assert.All(GraphInputs.Read(graph), input => Assert.Equal([Shapes[i].Texts, Shapes[i].Tokens], input.Dimensions.Select(size => size.Size ?? -1)));
            Assert.Equal([PreparedModel.WeightFile], OnnxGraphFile.Read(graph, Ct).WeightFiles);
        }

        var found = Find();
        Assert.Equal((result.State, result.Problem), (found!.State, found.Problem));
        Assert.Equal(result.Shapes.Select(shape => (shape.Shape, shape.MinCosine)), found.Shapes.Select(shape => (shape.Shape, shape.MinCosine)));

        await using var provider = Provider(Processor with { PreparedModelsFolder = Cache });
        var vectors = await provider.EmbedAsync(["red green", "blue", "red green blue red green blue red green"], EmbeddingPurpose.Query, Ct);
        Assert.Equal([EmbeddingDeviceState.Active], provider.Devices.Select(device => device.State));
        Assert.Equal([.. Enumerable.Range(0, 2).Select(i => Path.Combine(run, $"s{i}", PreparedModel.GraphFile))], _opened);
        string[] texts = ["red green", "blue", "red green blue red green blue red green"];
        for (var i = 0; i < texts.Length; i++)
        {
            Assert.All(TestModel.Expected(texts[i]).Zip(vectors[i].Vector.ToArray()), pair => Assert.Equal(pair.First, pair.Second, 1e-5));
        }
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_provider_that_compiles_nothing_is_unsuitable_and_never_loads_the_model()
    {
        // Without a kind, the target is no processor, for which there is nothing to compile.
        var target = Processor with { Kind = EmbeddingDeviceKind.Unknown };
        Assert.Equal(Reason(ModelPreparationState.Unsuitable, "not-compiled"), Outcome(await PrepareAsync(target)));
        // It is remembered: an hour of compiling is not repeated to learn the same.
        Assert.Equal(Reason(ModelPreparationState.Unsuitable, "not-compiled"), Outcome(Find(target)));
        await using var provider = Provider(target with { PreparedModelsFolder = Cache });
        var refused = await Assert.ThrowsAsync<EmbeddingException>(() => provider.LoadAsync(Ct));
        Assert.Equal((EngineMessageCodes.EmbeddingDeviceNotPrepared, "unsuitable"), (refused.ErrorCode, refused.EngineMessage.Args["Reason"]));
        Assert.Empty(_opened);
    }

    [Theory]
    // Without the two test texts in German and Arabic, and without any.
    [InlineData(" !\"#$%&'()*+,-./0123456789:;<=>?@ABCDEFGHIJKLMNOPQRSTUVWXYZ[\\]^_`abcdefghijklmnopqrstuvwxyz{|}~", true)]
    [InlineData("abc", false)]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task Test_texts_the_tokenizer_cannot_encode_are_left_out_and_one_has_to_be_left(string characters, bool ready)
    {
        var tokens = System.Text.Json.JsonSerializer.Serialize(characters.Select((c, i) => (c, i)).ToDictionary(e => e.c.ToString(), e => 4 + e.i % 6));
        File.WriteAllText(Path.Combine(_files.Folder, "tokenizer.json"), $$"""{ "model": { "type": "BPE", "vocab": {{tokens}}, "merges": [] } }""");
        var result = await PrepareAsync();
        if (ready)
        {
            Assert.Equal((ModelPreparationState.Ready, null), (result.State, result.Problem));
            return;
        }
        Assert.Equal((ModelPreparationState.Failed, EngineMessageCodes.EmbeddingProbeTextsFailed), (result.State, result.Problem?.Code));
        Assert.Equal(("5", "5"), (result.Problem!.Args["Failed"], result.Problem.Args["Total"]));
        Assert.Empty(result.Shapes);
        Assert.Null(Find());
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_missing_device_and_a_library_that_does_not_load_are_failures_with_their_own_codes()
    {
        Assert.Equal(
            (ModelPreparationState.Failed, EngineMessageCodes.EmbeddingDeviceUnavailable, "missing"),
            Outcome(await PrepareAsync(Processor with { VendorId = 0x7FFF_0001 })));
        var library = Path.Combine(_root, "no-library.dll");
        Assert.Equal(
            (ModelPreparationState.Failed, EngineMessageCodes.EmbeddingProviderLibraryFailed, "missing"),
            Outcome(await PrepareAsync(Processor with { LibraryPath = library })));
        await File.WriteAllTextAsync(library, "text", Ct);
        Assert.Equal(
            (ModelPreparationState.Failed, EngineMessageCodes.EmbeddingProviderLibraryFailed, "load"),
            Outcome(await PrepareAsync(Processor with { LibraryPath = library })));
        Assert.Empty(Runs());
    }

    [Fact]
    public async Task A_helper_whose_application_is_gone_ends()
    {
        var command = OnnxHelperCommand.DotnetHost();
        using var helper = Process.Start(new ProcessStartInfo(command.FileName, [.. command.Arguments, OnnxHelper.Argument])
        {
            RedirectStandardInput = true, RedirectStandardOutput = true, UseShellExecute = false,
        })!;
        Assert.Equal(Encoding.ASCII.GetString(OnnxHelper.Ready).TrimEnd(), await helper.StandardOutput.ReadLineAsync(Ct));
        Assert.False(helper.HasExited);
        helper.StandardInput.Close();
        await helper.WaitForExitAsync(Ct).WaitAsync(TimeSpan.FromSeconds(30), Ct);
    }

    [Fact]
    public void An_ordinary_start_of_an_application_is_no_helper()
    {
        Assert.False(OnnxHelper.RunIfRequested([]));
        Assert.False(OnnxHelper.RunIfRequested(["--verbose"]));
        Assert.False(OnnxHelper.RunIfRequested([OnnxHelper.Argument, "more"]));
    }

    // With the made-up helper.

    [Theory]
    [InlineData("other-program", "start")]
    [InlineData("crash", "crash")]
    [InlineData("no-answer", "crash")]
    [InlineData("damaged", "answer")]
    [InlineData("impossible", "answer")]
    [InlineData("unknown-error", "answer")]
    [InlineData("strange-value", "answer")]
    [InlineData("no-files", "answer")]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_helper_that_fails_costs_only_the_preparation(string mode, string reason)
    {
        Assert.Equal(Reason(ModelPreparationState.Failed, reason), Outcome(await PrepareAsync(fake: mode)));
        Assert.Null(Find());
        Assert.Empty(Runs());
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_program_that_cannot_be_started_is_a_failure()
    {
        var result = await OnnxModelPreparation.RunAsync(
            TestModel.Definition, Folder, Processor,
            new ModelPreparationOptions(Cache) { Helper = new OnnxHelperCommand(Path.Combine(_root, "nothing"), []) }, cancellationToken: Ct);
        Assert.Equal(Reason(ModelPreparationState.Failed, "start"), Outcome(result));
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_helper_that_hangs_is_ended_after_the_time()
    {
        Assert.Equal(Reason(ModelPreparationState.Failed, "time"), Outcome(await PrepareAsync(fake: "hang", timeout: TimeSpan.FromSeconds(3))));
        AssertHelperIsGone();
        Assert.Empty(Runs());
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task Cancelling_ends_the_helper_and_keeps_nothing()
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var running = PrepareAsync(fake: "hang", cancellationToken: stop.Token);
        while (!File.Exists(Notes) || new FileInfo(Notes).Length == 0)
        {
            Assert.False(running.IsCompleted);
            await Task.Delay(20, Ct);
        }
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running);
        AssertHelperIsGone();
        Assert.Empty(Runs());
    }

    private void AssertHelperIsGone()
    {
        var id = int.Parse(File.ReadLines(Notes).First(), CultureInfo.InvariantCulture);
        Assert.Throws<ArgumentException>(() => Process.GetProcessById(id));
    }

    /// <summary>The libraries of a vendor write to the console and can crash when they are unloaded; neither changes the result.</summary>
    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task Noise_and_a_crash_after_the_answer_do_not_matter()
    {
        var reports = new Reports();
        Assert.Equal(ModelPreparationState.Ready, (await PrepareAsync(fake: "noise", progress: reports)).State);
        Assert.Equal([0, 1, 2], reports.All.Select(report => report.Finished));
        Assert.Equal(ModelPreparationState.Ready, Find()!.State);
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task The_helper_starts_without_telemetry_and_its_command_line_tells_nothing()
    {
        await PrepareAsync(Processor with { SessionConfig = new Dictionary<string, string> { ["a.b"] = "secret" } }, fake: "answer");
        var notes = await File.ReadAllLinesAsync(Notes, Ct);
        Assert.Equal([OnnxHelper.Argument, "1"], notes[1..3]);
        if (OperatingSystem.IsWindows())
        {
            Assert.Equal("1", notes[3]);
        }
        foreach (var file in Directory.GetFiles(Cache, "*.json", SearchOption.AllDirectories))
        {
            Assert.DoesNotContain("secret", await File.ReadAllTextAsync(file, Ct), StringComparison.Ordinal);
        }
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_failure_keeps_the_older_result_and_a_new_result_replaces_it()
    {
        await PrepareAsync(fake: "answer");
        var first = Assert.Single(Runs());
        Assert.Equal((ModelPreparationState.Failed, EngineMessageCodes.EmbeddingDeviceUnavailable, "missing"), Outcome(await PrepareAsync(fake: "device-error")));
        Assert.Equal(first, Assert.Single(Runs()));
        Assert.Equal(ModelPreparationState.Ready, Find()!.State);

        await PrepareAsync(fake: "answer");
        Assert.NotEqual(first, Assert.Single(Runs()));
        Assert.Equal(ModelPreparationState.Ready, Find()!.State);

        Assert.Equal(Reason(ModelPreparationState.Unsuitable, "provider-share"), Outcome(await PrepareAsync(fake: "low-share")));
        Assert.Equal(Reason(ModelPreparationState.Unsuitable, "provider-share"), Outcome(Find()));
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_run_in_use_stays_and_the_rest_of_a_dead_process_goes()
    {
        await PrepareAsync(fake: "answer");
        var used = Assert.Single(Runs());
        var rest = Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(used)!, new string('a', 32))).FullName;
        await File.WriteAllTextAsync(Path.Combine(rest, "half"), "", Ct);
        var other = Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(used)!, "of-the-application")).FullName;
        using (var hold = new FileStream(used + ".lock", FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            await PrepareAsync(fake: "answer");
            Assert.True(Directory.Exists(used));
            Assert.False(Directory.Exists(rest));
            Assert.True(Directory.Exists(other));
        }
        await PrepareAsync(fake: "answer");
        Assert.False(Directory.Exists(used));
        Assert.Single(Directory.GetFiles(Path.GetDirectoryName(used)!, "*.lock"));
    }

    // Loading.

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_device_that_is_not_prepared_says_so_and_the_next_one_works()
    {
        var target = Processor with { PreparedModelsFolder = Cache };
        await using (var provider = Provider(target, ExecutionProviders.Cpu))
        {
            await provider.LoadAsync(Ct);
            Assert.Equal(
                [(EmbeddingDeviceState.Failed, EngineMessageCodes.EmbeddingDeviceNotPrepared), (EmbeddingDeviceState.Active, null)],
                provider.Devices.Select(device => (device.State, device.Error)));
            Assert.Equal([Path.Combine(_files.Folder, "model.onnx")], _opened);
        }
        // Nothing was started or written.
        Assert.False(Directory.Exists(Cache));

        var tuned = ExecutionProviders.WithTuning(ExecutionProviders.Provider(target), new EmbeddingDeviceTuning { ParallelBatches = 1 });
        var refused = await Assert.ThrowsAsync<EmbeddingException>(() => OnnxEmbeddingSession.OpenAsync(
            TestModel.Definition, Folder, tuned, EmbeddingTokenizer.Load(Path.Combine(_files.Folder, "tokenizer.json")), Ct));
        Assert.Equal((EngineMessageCodes.EmbeddingDeviceNotPrepared, "missing"), (refused.ErrorCode, refused.EngineMessage.Args["Reason"]));
        Assert.Equal("prepared:0", refused.EngineMessage.Args["Device"]);
    }

    [Theory]
    [InlineData("other content")]
    [InlineData("answer", true)]
    [InlineData(null)]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_changed_or_missing_file_is_not_loaded(string? content, bool sameLength = false)
    {
        await PrepareAsync(fake: "answer");
        var file = Path.Combine(Assert.Single(Runs()), "s1", "deep", "cache.bin");
        if (content is null)
        {
            File.Delete(file);
        }
        else
        {
            await File.WriteAllTextAsync(file, sameLength ? "Answer" : content, Ct);
        }
        Assert.Null(Find());
        await using var provider = Provider(Processor with { PreparedModelsFolder = Cache });
        var refused = await Assert.ThrowsAsync<EmbeddingException>(() => provider.LoadAsync(Ct));
        Assert.Equal((EngineMessageCodes.EmbeddingDeviceNotPrepared, "changed"), (refused.ErrorCode, refused.EngineMessage.Args["Reason"]));
        Assert.Empty(_opened);
    }

    [Theory]
    [InlineData("\"Format\": 1", "\"Format\": 2")]
    [InlineData("\"s0/deep/cache.bin\"", "\"../../x\"")]
    [InlineData("\"Ready\"", "\"Failed\"")]
    [InlineData("\"MinCosine\": 0.999", "\"MinCosine\": 9")]
    [InlineData("{", "")]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_damaged_record_counts_as_not_prepared(string old, string replacement)
    {
        await PrepareAsync(fake: "answer");
        var record = Assert.Single(Directory.GetFiles(Cache, "*.json", SearchOption.AllDirectories));
        var text = await File.ReadAllTextAsync(record, Ct);
        Assert.Contains(old, text, StringComparison.Ordinal);
        await File.WriteAllTextAsync(record, text.Replace(old, replacement, StringComparison.Ordinal), Ct);
        Assert.Null(Find());
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task Another_model_file_setting_or_shape_is_not_prepared()
    {
        await PrepareAsync(fake: "answer");
        Assert.NotNull(Find(Processor with { DeviceId = "another name", UsesBatches = false }));
        OnnxProviderTarget[] others =
        [
            Processor with { Shapes = [new(1, 32)] },
            Processor with { ProviderOptions = new Dictionary<string, string> { ["a"] = "b" } },
            Processor with { SessionConfig = new Dictionary<string, string> { ["a"] = "b" } },
            Processor with { HardwareId = 5 },
            Processor with { VendorId = 5 },
            Processor with { Kind = EmbeddingDeviceKind.Npu },
            Processor with { LibraryPath = Path.Combine(_root, "missing.dll") },
        ];
        Assert.All(others, other => Assert.Null(Find(other)));
        _files.WriteGraph("model.onnx", TestGraph.Plain, seed: 2);
        Assert.Null(Find());
    }

    /// <summary>The weights of a large model are in files next to the graph, and the graph stays the same when they change.</summary>
    [Fact]
    public void The_key_covers_weights_library_and_runtime()
    {
        var library = Path.Combine(_root, "library.dll");
        File.WriteAllText(library, "1");
        var graph = Path.Combine(_files.Folder, "outside.onnx");
        File.WriteAllBytes(graph, _files.GraphWithoutWeights());
        var target = Processor with { LibraryPath = library };
        List<string> keys = [Key()];
        Assert.Equal(keys[0], Key());
        keys.Add(Key(new Runtime("1.33.0")));
        File.WriteAllText(library, "2");
        keys.Add(Key());
        _files.WriteGraph("model.onnx", TestGraph.Plain, seed: 2);
        keys.Add(Key());
        target = target with { CacheFolderOption = "cache_dir" };
        keys.Add(Key());
        Assert.Equal(keys.Count, keys.Distinct().Count());

        File.Delete(Path.Combine(_files.Folder, "model.onnx"));
        Assert.Equal(EngineMessageCodes.EmbeddingModelInvalid, Assert.Throws<EmbeddingException>(() => Key()).ErrorCode);

        string Key(Runtime? runtime = null) =>
            PreparedModelCache.KeyOf(target, new ProviderLibraryRegistry(runtime ?? new Runtime("1.32.0")), graph, Shapes, Ct);
    }

    private sealed class Runtime(string version) : IProviderRuntime
    {
        public List<IReadOnlyDictionary<string, string>> Used { get; } = [];

        public string Version => version;

        public void Load(string name, string path)
        {
        }

        public IReadOnlyList<ProviderDevice> Devices() => [];

        public void AppendBuiltIn(SessionOptions options, string providerName, IReadOnlyDictionary<string, string> providerOptions) =>
            Used.Add(providerOptions);
    }

    /// <summary>A provider with a cache of its own gets the original graph and, for each shape, the folder the preparation has filled.</summary>
    [Fact]
    public async Task A_provider_with_its_own_cache_gets_the_folder_of_the_shape()
    {
        var runtime = new Runtime("1.32.0");
        var registry = new ProviderLibraryRegistry(runtime);
        var target = new OnnxProviderTarget("npu:0", "MadeUp")
        {
            Shapes = Shapes, CacheFolderOption = "cache_dir", ProviderOptions = new Dictionary<string, string> { ["mode"] = "fast" }, PreparedModelsFolder = Cache,
        };
        var graph = Path.Combine(_files.Folder, "model.onnx");
        var cache = new PreparedModelCache(Cache);
        var key = PreparedModelCache.KeyOf(target, registry, graph, Shapes, Ct);
        string folder;
        using (var run = cache.Begin(key))
        {
            folder = run.Folder;
            foreach (var shape in (string[])["s0", "s1"])
            {
                await File.WriteAllTextAsync(Path.Combine(Directory.CreateDirectory(Path.Combine(folder, shape)).FullName, "blob"), "x", Ct);
            }
            PreparedShapeFindings found = new() { Compiled = true, CompileSeconds = 1, RunSeconds = 1, MinCosine = 1, ProviderShare = 1 };
            cache.Save(run, new ModelPreparation(ModelPreparationState.Ready, [], null), [found, found], Ct);
            run.Keep();
        }
        using var original = DeviceGraph.File(graph);
        using var prepared = new ProviderModule(target, null, registry).OpenPrepared(original, Shapes, Ct)!;
        foreach (var (shape, place) in Shapes.Select((shape, place) => (shape, place)))
        {
            var (device, opened) = prepared.For(shape, original);
            Assert.Same(original, opened);
            device.Configure(null!);
            Assert.Equal(
                [("cache_dir", Path.Combine(folder, $"s{place}")), ("mode", "fast")],
                runtime.Used[^1].Select(option => (option.Key, option.Value)).Order());
        }
        // The provider may write into its cache while the model is loaded.
        await File.WriteAllTextAsync(Path.Combine(folder, "s0", "blob"), "x", Ct);
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task The_files_are_held_while_the_model_is_loaded()
    {
        await PrepareAsync(fake: "answer");
        var run = Assert.Single(Runs());
        using var original = DeviceGraph.File(Path.Combine(_files.Folder, "model.onnx"));
        var device = (IProviderLibraryDevice)ExecutionProviders.Provider(Processor with { PreparedModelsFolder = Cache });
        using (device.OpenPrepared(original, Shapes, Ct))
        {
            Assert.Null(ModelFolderUse.TryLock(run + ".lock"));
            if (OperatingSystem.IsWindows())
            {
                Assert.Throws<IOException>(() => File.WriteAllText(Path.Combine(run, "s0", "deep", "cache.bin"), "x"));
            }
        }
        using var free = ModelFolderUse.TryLock(run + ".lock");
        Assert.NotNull(free);
    }

    // Rules without a process.

    [Fact]
    public async Task Shapes_below_the_limit_of_the_model_and_a_cache_as_input_are_unsuitable()
    {
        Assert.Equal(
            (ModelPreparationState.Unsuitable, EngineMessageCodes.EmbeddingDeviceShapesTooShort),
            await StateAndCode(TestModel.Definition, Processor with { Shapes = [new(1, 16)] }));
        // The input of an export of a text generator.
        await File.WriteAllBytesAsync(
            Path.Combine(_files.Folder, "model.onnx"),
            OnnxBytes.Model(OnnxBytes.Usual(OnnxBytes.Input("past_key_values.0.key", OnnxBytes.Float, "batch", 4, "past", 8))), Ct);
        Assert.Equal((ModelPreparationState.Unsuitable, EngineMessageCodes.EmbeddingPreparationFailed), await StateAndCode(TestModel.Definition, Processor));
        Assert.Null(OnnxModelPreparation.Find(TestModel.Definition, Folder, Processor with { Shapes = [new(1, 16)] }, Cache));
        await File.WriteAllTextAsync(Path.Combine(_files.Folder, "model.onnx"), "no graph", Ct);
        var damaged = await Assert.ThrowsAsync<EmbeddingException>(() => StateAndCode(TestModel.Definition, Processor));
        Assert.Equal(EngineMessageCodes.EmbeddingModelInvalid, damaged.ErrorCode);
        Assert.False(Directory.Exists(Cache));

        async Task<(ModelPreparationState, string?)> StateAndCode(OnnxEmbeddingModel model, OnnxProviderTarget target)
        {
            var result = await OnnxModelPreparation.RunAsync(model, Folder, target, new ModelPreparationOptions(Cache) { Helper = Fake("crash") }, null, Ct);
            return (result.State, result.Problem?.Code);
        }
    }

    [Fact]
    public async Task Wrong_arguments_are_refused_before_anything_starts()
    {
        var options = new ModelPreparationOptions(Cache);
        await Refused(Processor with { Shapes = null }, options);
        await Refused(Processor, new ModelPreparationOptions("relative"));
        await Refused(Processor, new ModelPreparationOptions(_files.Folder));
        await Refused(Processor, new ModelPreparationOptions(Path.Combine(_files.Folder, "cache")));
        await Refused(Processor, options with { Timeout = TimeSpan.Zero });
        await Refused(Processor, options with { MinProviderShare = 1.1 });
        await Refused(Processor, options with { MinProviderShare = double.NaN });
        await Refused(Processor, options with { MinCosine = 2 });
        await Refused(Processor with { CacheFolderOption = "x", ProviderOptions = new Dictionary<string, string> { ["x"] = "y" } }, options);
        Assert.Throws<ArgumentException>(() => ExecutionProviders.Provider(Processor with { Shapes = null, PreparedModelsFolder = Cache }));
        Assert.Throws<ArgumentException>(() => ExecutionProviders.Provider(Processor with { PreparedModelsFolder = "relative" }));
        Assert.False(Directory.Exists(Cache));

        Task Refused(OnnxProviderTarget target, ModelPreparationOptions options) =>
            Assert.ThrowsAnyAsync<ArgumentException>(() => OnnxModelPreparation.RunAsync(TestModel.Definition, Folder, target, options, null, Ct));
    }

    [Theory]
    [InlineData(true, 0.98, 0.9, 1, "vectors")]
    [InlineData(true, 1, 0.49, 1, "provider-share")]
    [InlineData(true, 1, 0.5, 1, null)]
    [InlineData(true, 1, null, 1, null)]
    [InlineData(true, 1, 1.0, 0.998, "shapes")]
    [InlineData(false, 0, null, 1, "not-compiled")]
    public void The_findings_decide(bool compiled, double cosine, double? share, double shapes, string? reason)
    {
        PreparedShapeFindings found = new() { Compiled = compiled, CompileSeconds = 1, RunSeconds = 1, MinCosine = cosine, ProviderShare = share };
        var result = new PreparationAnswer { Shapes = [found, found], ShapeCosine = shapes, Problem = null }.Judge(Shapes, 0.5, 0.99);
        Assert.Equal(reason is null ? (ModelPreparationState.Ready, null, null) : Reason(ModelPreparationState.Unsuitable, reason), Outcome(result));
        // A shape that is missing without a reason is a mistake of the helper.
        if (reason is null)
        {
            Assert.Throws<InvalidDataException>(() => new PreparationAnswer { Shapes = [found], ShapeCosine = 1, Problem = null }.Judge(Shapes, 0.5, 0.99));
        }
    }

    [Fact]
    public void The_share_of_a_provider_comes_from_the_times_of_the_operators()
    {
        const string Profile = """
            [ {"cat":"Session","name":"model_run","dur":900,"args":{}},
              {"cat":"Node","name":"a_fence_before","dur":50,"args":{"provider":"CPUExecutionProvider"}},
              {"cat":"Node","name":"a_kernel_time","dur":30,"args":{"provider":"QNNExecutionProvider"}},
              {"cat":"Node","name":"b_kernel_time","dur":10,"args":{"provider":"CPUExecutionProvider"}} ]
            """;
        Assert.Equal(0.75, Share(Profile, "QNNExecutionProvider"));
        Assert.Equal(0.75, Share(Profile, "QNN"));
        Assert.Equal(0, Share(Profile, "CoreML"));
        Assert.Null(Share("[]", "QNN"));

        static double? Share(string profile, string provider) => RuntimeProfile.ShareOf(new MemoryStream(Encoding.UTF8.GetBytes(profile)), provider);
    }

    [Fact]
    public void Paths_and_options_are_in_no_text()
    {
        var target = Processor with { PreparedModelsFolder = Cache, CacheFolderOption = "cache_dir" };
        Assert.DoesNotContain(_root, target.ToString(), StringComparison.Ordinal);
    }
}
