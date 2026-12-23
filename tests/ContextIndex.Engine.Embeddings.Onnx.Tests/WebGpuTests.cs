// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Resources;
using ContextIndex.Engine.Testing;
using Microsoft.ML.OnnxRuntime;

namespace ContextIndex.Engine.Embeddings.Onnx.Tests;

/// <summary>The WebGPU device: which card the provider gets, and the turns of its sessions. No GPU is used; <see cref="WebGpuLibraryTests"/> has the real library.</summary>
public sealed class WebGpuTests : IDisposable
{
    private const string High = "high-performance";
    private const string Low = "low-power";

    private readonly TestModel _files = new();
    private readonly Runtime _runtime = new();
    private readonly ProviderLibraryRegistry _registry;
    private readonly string _library;

    public WebGpuTests()
    {
        _registry = new ProviderLibraryRegistry(_runtime);
        _library = Path.Combine(_files.Root, "webgpu.dll");
        File.WriteAllText(_library, "made up");
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _files.Dispose();

    /// <param name="name">The name of the card.</param>
    /// <param name="discrete">What ONNX Runtime says about it: "1", "0" or nothing.</param>
    private static OnnxProviderDevice Card(string name, string? discrete) => new(WebGpuModule.ProviderName, EmbeddingDeviceKind.Gpu, 1, 2)
    {
        Name = name, Metadata = discrete is null ? new Dictionary<string, string>() : new Dictionary<string, string> { ["Discrete"] = discrete },
    };

    private WebGpuModule Module(WebGpuOptions? options = null) => new(_library, options ?? new WebGpuOptions(), _registry);

    /// <summary>The card and the class the provider was asked for.</summary>
    private (string? Card, string Power) Use(WebGpuOptions options)
    {
        _runtime.Used.Clear();
        Module(options).Configure(null!);
        var (device, given) = Assert.Single(_runtime.Used);
        Assert.Equal(["adapterIndex", "powerPreference"], given.Keys.Order(StringComparer.Ordinal));
        Assert.Equal("0", given["adapterIndex"]);
        return (device.Name, given["powerPreference"]);
    }

    private void AssertUnavailable(string reason, WebGpuOptions options)
    {
        _runtime.Used.Clear();
        var failure = Assert.Throws<EmbeddingException>(() => Module(options).Configure(null!));
        Assert.Equal(EngineMessageCodes.EmbeddingDeviceUnavailable, failure.ErrorCode);
        Assert.Contains($"({reason})", failure.Message, StringComparison.Ordinal);
        Assert.Empty(_runtime.Used);
    }

    /// <summary>Two sessions with different wishes must not ask the provider for different classes: it would refuse the second one.</summary>
    [Theory]
    [InlineData("1")]
    [InlineData("0")]
    [InlineData(null)]
    [InlineData("unknown")]
    public void The_only_card_is_used_whatever_its_kind(string? discrete)
    {
        _runtime.Found = [Card("only", discrete), new("OtherExecutionProvider", EmbeddingDeviceKind.Gpu, 1, 2)];
        Assert.Equal(("only", High), Use(new WebGpuOptions()));
        Assert.Equal(("only", High), Use(new WebGpuOptions { Power = WebGpuPower.LowPower }));
        Assert.Equal(("only", High), Use(new WebGpuOptions { Power = WebGpuPower.LowPower, Pick = devices => Assert.Single(devices) }));
    }

    [Fact]
    public void An_integrated_and_a_discrete_card_are_told_apart()
    {
        _runtime.Found = [Card("integrated", "0"), Card("discrete", "1")];
        Assert.Equal(("discrete", High), Use(new WebGpuOptions()));
        Assert.Equal(("integrated", Low), Use(new WebGpuOptions { Power = WebGpuPower.LowPower }));
        // The card that was picked decides, not the class beside it.
        Assert.Equal(("integrated", Low), Use(new WebGpuOptions { Pick = devices => devices[0] }));
        Assert.Equal(("discrete", High), Use(new WebGpuOptions { Power = WebGpuPower.LowPower, Pick = devices => devices[1] }));
    }

    /// <summary>The provider would take one of them, and nobody could say which one.</summary>
    [Fact]
    public void Two_cards_of_one_kind_are_never_guessed_between()
    {
        _runtime.Found = [Card("a", "1"), Card("b", "1")];
        AssertUnavailable("ambiguous", new WebGpuOptions());
        AssertUnavailable("ambiguous", new WebGpuOptions { Power = WebGpuPower.LowPower });
        AssertUnavailable("ambiguous", new WebGpuOptions { Pick = devices => devices[1] });

        _runtime.Found = [Card("a", "1"), Card("b", "1"), Card("integrated", "0")];
        AssertUnavailable("ambiguous", new WebGpuOptions());
        Assert.Equal(("integrated", Low), Use(new WebGpuOptions { Power = WebGpuPower.LowPower }));
    }

    /// <summary>ONNX Runtime 1.24.4 for Linux only knows the kind of NVIDIA cards. The other one can be a discrete card too.</summary>
    [Fact]
    public void A_second_card_of_unknown_kind_makes_the_choice_ambiguous()
    {
        _runtime.Found = [Card("known", "1"), Card("unknown", null)];
        AssertUnavailable("ambiguous", new WebGpuOptions());
        AssertUnavailable("ambiguous", new WebGpuOptions { Power = WebGpuPower.LowPower });
        AssertUnavailable("ambiguous", new WebGpuOptions { Pick = devices => devices[0] });
        AssertUnavailable("ambiguous", new WebGpuOptions { Pick = devices => devices[1] });
    }

    [Fact]
    public void A_card_that_is_not_there_is_missing()
    {
        _runtime.Found = [new("OtherExecutionProvider", EmbeddingDeviceKind.Gpu, 1, 2)];
        AssertUnavailable("missing", new WebGpuOptions());
        AssertUnavailable("missing", new WebGpuOptions { Pick = devices => devices.FirstOrDefault() });
        _runtime.Found = [Card("only", "1")];
        AssertUnavailable("missing", new WebGpuOptions { Pick = _ => null });
        AssertUnavailable("missing", new WebGpuOptions { Pick = _ => Card("another", "1") });
        Assert.Throws<InvalidOperationException>(() => Module(new WebGpuOptions { Pick = _ => throw new OperationCanceledException() }).Configure(null!));
    }

    [Fact]
    public void The_device_has_safe_values_and_the_name_of_the_application()
    {
        var module = ExecutionProviders.WebGpu(_library);
        Assert.Equal(("webgpu:0", true, false), (module.DeviceId, module.UsesBatches, module.AllowsConcurrentRuns));
        Assert.Equal(new EmbeddingDeviceInfo(EmbeddingDeviceKind.Gpu), module.Info);
        Assert.Equal(new EmbeddingDeviceTuning { ParallelBatches = 1 }, module.Tuning);
        Assert.Equal("my card / 3", ExecutionProviders.WebGpu(_library, new WebGpuOptions { DeviceId = "my card / 3" }).DeviceId);
        Assert.Throws<ArgumentException>("libraryPath", () => ExecutionProviders.WebGpu("webgpu.dll"));
        Assert.Throws<ArgumentException>("options", () => ExecutionProviders.WebGpu(_library, new WebGpuOptions { DeviceId = " " }));
        Assert.Throws<ArgumentException>("options", () => ExecutionProviders.WebGpu(_library, new WebGpuOptions { Power = (WebGpuPower)2 }));
    }

    [Fact]
    public void The_library_is_loaded_with_the_first_model_and_once()
    {
        _runtime.Found = [Card("only", "1")];
        var module = Module();
        Assert.Equal(EmbeddingLibraryTelemetry.NotFound, module.CheckLibrary());
        Assert.Empty(_runtime.Loaded);
        module.Configure(null!);
        module.Configure(null!);
        // The same library as data of the application: loaded twice, its card would be there twice.
        new ProviderModule(new OnnxProviderTarget("mine", WebGpuModule.ProviderName) { LibraryPath = _library }, null, _registry).Configure(null!);
        Assert.Equal([_library], _runtime.Loaded);

        File.Delete(_library);
        var missing = new WebGpuModule(_library, new WebGpuOptions(), new ProviderLibraryRegistry(_runtime));
        Assert.Equal(EngineMessageCodes.EmbeddingProviderLibraryFailed, Assert.Throws<EmbeddingException>(() => missing.Configure(null!)).ErrorCode);
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_provider_works_on_it_unless_gpus_are_forbidden()
    {
        _runtime.Found = [Card("only", "1")];
        var budget = new ResourceBudget();
        await using var provider = new OnnxEmbeddingProvider(
            TestModel.Definition, _files.Source, new OnnxEmbeddingOptions { Devices = [Module()], BatchesPerDevice = 4, Budget = budget });
        await provider.LoadAsync(Ct);
        Assert.Equal(["webgpu:0"], provider.Devices.Select(device => device.DeviceId));
        // One session: BatchesPerDevice does not ask for copies of the weights that would only wait for each other.
        Assert.Single(_runtime.Used);

        budget.SetLimits(WorkKind.Embedding, new ResourceLimits { AllowGpu = false });
        await provider.LoadAsync(Ct);
        Assert.Equal(["cpu"], provider.Devices.Select(device => device.DeviceId));
        // Given back. The turn belongs to the process, so a test of the real library may hold it right now.
        Assert.True(await WebGpuModule.SharedTurn.WaitAsync(TimeSpan.FromMinutes(1), Ct));
        WebGpuModule.SharedTurn.Release();
    }

    [Fact]
    public void Every_way_to_webgpu_shares_one_turn_and_other_devices_have_none()
    {
        var target = new OnnxProviderTarget("mine", WebGpuModule.ProviderName);
        IExecutionProviderModule[] webGpu =
        [
            Module(), Module(new WebGpuOptions { DeviceId = "other" }), ExecutionProviders.Provider(target),
            ExecutionProviders.WithTuning(Module(), new EmbeddingDeviceTuning { ParallelBatches = 2 }),
            FixedShapes.Device(Module(), [], new EmbeddingInputShape(1, 8)),
        ];
        Assert.All(webGpu, device => Assert.Same(WebGpuModule.SharedTurn, ModelSession.TurnOf(device)));
        IExecutionProviderModule[] others =
        [
            ExecutionProviders.Cpu, ExecutionProviders.DirectMl(), ExecutionProviders.Provider(target with { ProviderName = "MadeUpExecutionProvider" }),
            ExecutionProviders.WithTuning(ExecutionProviders.Cpu, new EmbeddingDeviceTuning()),
            FixedShapes.Device(ExecutionProviders.Cpu, [], new EmbeddingInputShape(1, 8)),
        ];
        Assert.All(others, device => Assert.Null(ModelSession.TurnOf(device)));
    }

    /// <summary>A device on the processor whose sessions take turns.</summary>
    private sealed class TurnDevice(SemaphoreSlim turn, IReadOnlyList<EmbeddingInputShape>? shapes) : IExecutionProviderModule, IProviderLibraryDevice
    {
        public string DeviceId => "turns";

        public bool UsesBatches => true;

        public bool AllowsConcurrentRuns => false;

        public SemaphoreSlim? Turn => turn;

        public IReadOnlyList<EmbeddingInputShape>? Shapes => shapes;

        public EmbeddingLibraryTelemetry? CheckLibrary() => null;

        public void Configure(SessionOptions options)
        {
        }
    }

    private Task<OnnxEmbeddingSession> OpenAsync(
        SemaphoreSlim turn, CancellationToken cancellationToken, IReadOnlyList<EmbeddingInputShape>? shapes = null) => OnnxEmbeddingSession.OpenAsync(
        TestModel.Definition, new ModelFolderLease(_files.Folder), new TurnDevice(turn, shapes),
        EmbeddingTokenizer.Load(Path.Combine(_files.Folder, "tokenizer.json")), cancellationToken);

    /// <summary>What another session does on the device at this moment is the test that holds the turn.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task Opening_running_and_closing_wait_for_the_other_sessions(bool fixedShapes)
    {
        EmbeddingInputShape[]? shapes = fixedShapes ? [new(1, 8), new(2, 32)] : null;
        using var turn = new SemaphoreSlim(1, 1);
        var session = await WaitsAsync(() => OpenAsync(turn, Ct, shapes));
        var vectors = await WaitsAsync(() => Task.Run(() => session.Run([[2, 4, 3]], 3, Ct), Ct));
        Assert.NotNull(Assert.Single(vectors));
        await WaitsAsync(() => Task.Run(
            () =>
            {
                session.Dispose();
                return true;
            }, Ct));

        async Task<T> WaitsAsync<T>(Func<Task<T>> call)
        {
            await turn.WaitAsync(Ct);
            var waiting = call();
            Assert.NotSame(waiting, await Task.WhenAny(waiting, Task.Delay(300, Ct)));
            turn.Release();
            var result = await waiting;
            Assert.Equal(1, turn.CurrentCount);
            return result;
        }
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task Waiting_can_be_cancelled_and_a_failure_gives_the_turn_back()
    {
        using var turn = new SemaphoreSlim(1, 1);
        using var cancelled = new CancellationTokenSource();
        using (var session = await OpenAsync(turn, Ct))
        {
            await turn.WaitAsync(Ct);
            var run = Task.Run(() => session.Run([[2, 4, 3]], 3, cancelled.Token), Ct);
            var open = OpenAsync(turn, cancelled.Token);
            cancelled.CancelAfter(100);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => open);
            Assert.Equal(0, turn.CurrentCount);
            turn.Release();

            // A token outside the table.
            Assert.Equal(EngineMessageCodes.EmbeddingTextFailed, Assert.Throws<EmbeddingException>(() => session.Run([[900]], 1, Ct)).ErrorCode);
            Assert.Equal(1, turn.CurrentCount);
            Assert.NotNull(session.Run([[2, 4, 3]], 3, Ct)[0]);
        }
        File.WriteAllText(Path.Combine(_files.Folder, "model.onnx"), "no graph");
        await Assert.ThrowsAsync<EmbeddingException>(() => OpenAsync(turn, Ct));
        Assert.Equal(1, turn.CurrentCount);
    }

    /// <summary>Has the cards of the test; a session on one of them computes on the processor.</summary>
    private sealed class Runtime : IProviderRuntime
    {
        public List<string> Loaded { get; } = [];

        public List<(OnnxProviderDevice Device, IReadOnlyDictionary<string, string> Options)> Used { get; } = [];

        public IReadOnlyList<OnnxProviderDevice> Found { get; set; } = [];

        public void Load(string name, string path) => Loaded.Add(path);

        public IReadOnlyList<ProviderDevice> Devices() =>
            [.. Found.Select(device => new ProviderDevice(device, (_, options) => Used.Add((device, options))))];

        public void AppendBuiltIn(SessionOptions options, string providerName, IReadOnlyDictionary<string, string> providerOptions) =>
            throw new NotSupportedException();
    }
}
