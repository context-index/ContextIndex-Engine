// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Text;
using ContextIndex.Engine.Events;
using ContextIndex.Engine.Resources;
using ContextIndex.Engine.Testing;
using Microsoft.ML.OnnxRuntime;

namespace ContextIndex.Engine.Embeddings.Onnx.Tests;

/// <summary>
/// Provider libraries and the devices behind them. No library of a vendor is used: the files are made up, and where one has to load, the
/// tests have a runtime of their own.
/// </summary>
public sealed class ProviderLibraryTests : IDisposable
{
    private const string Provider = "MadeUpExecutionProvider";

    /// <summary>The runtime of the tests does not use them, and real ones need the native library, which not every platform has.</summary>
    private const SessionOptions NoOptions = null!;

    private static readonly OnnxProviderDevice Npu = new(Provider, EmbeddingDeviceKind.Npu, 0x5143, 7) { Name = "npu" };
    private static readonly OnnxProviderDevice Gpu = new(Provider, EmbeddingDeviceKind.Gpu, 0x5143, 8) { Name = "gpu" };

    private readonly TestModel _files = new();
    private readonly FakeRuntime _runtime = new();
    private readonly ProviderLibraryRegistry _registry;

    public ProviderLibraryTests() => _registry = new ProviderLibraryRegistry(_runtime);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _files.Dispose();

    [Fact]
    public void The_same_name_and_path_is_loaded_once_and_another_path_is_refused()
    {
        var first = Library("first.dll");
        _registry.Add("vendor", first);
        _registry.Add("vendor", first);
        AssertFails("name", () => _registry.Add("vendor", Library("second.dll")));
        Assert.Equal([("vendor", first)], _runtime.Loaded);
    }

    /// <summary>Registered twice, every device would be there twice, and no choice without a function would be possible any more.</summary>
    [Fact]
    public void A_file_with_a_second_name_is_not_loaded_again()
    {
        var file = Library("first.dll");
        _registry.Add("vendor", file);
        _registry.Add("other", file);
        Assert.Equal([("vendor", file)], _runtime.Loaded);
        AssertFails("name", () => _registry.Add("other", Library("second.dll")));
    }

    [Fact]
    public void Paths_are_compared_as_the_system_does()
    {
        _registry.Add("vendor", Library("first.dll"));
        var otherCase = Path.Combine(_files.Root, "FIRST.dll");
        if (OperatingSystem.IsWindows())
        {
            _registry.Add("vendor", otherCase);
        }
        else
        {
            AssertFails("name", () => _registry.Add("vendor", otherCase));
        }
        Assert.Single(_runtime.Loaded);
    }

    [Fact]
    public void A_failed_library_can_be_tried_again()
    {
        var file = Path.Combine(_files.Root, "late.dll");
        AssertFails("missing", () => _registry.Add("vendor", file));
        AssertFails("missing", () => _registry.Add("vendor", Path.Combine(_files.Root, "no-folder", "late.dll")));
        AssertFails("load", () => _registry.Add("vendor", _files.Root));
        Library("late.dll");
        _runtime.LoadFailure = new DllNotFoundException();
        Assert.Equal(EngineMessageCodes.EmbeddingRuntimeMissing, Assert.Throws<EmbeddingException>(() => _registry.Add("vendor", file)).ErrorCode);
        _runtime.LoadFailure = null;
        _registry.Add("vendor", file);
        Assert.Equal([("vendor", file)], _runtime.Loaded);
    }

    /// <summary>On Windows the file cannot be replaced between the check of its telemetry and the load.</summary>
    [Fact]
    public void The_file_cannot_be_changed_while_it_is_loaded()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Other systems do not lock open files.");
        var file = Library("first.dll");
        _runtime.OnLoad = path => Assert.Throws<IOException>(() => File.WriteAllText(path, "changed"));
        _registry.Add("vendor", file);
        File.WriteAllText(file, "free again");
    }

    [Theory]
    [InlineData("library.dll")]
    [InlineData("./library.dll")]
    [InlineData("")]
    [InlineData(" ")]
    public void Only_a_full_path_is_accepted(string path)
    {
        Assert.ThrowsAny<ArgumentException>(() => OnnxProviderLibraries.Register("vendor", path));
        Assert.ThrowsAny<ArgumentException>(() => OnnxProviderLibraries.CheckTelemetry(path));
        Assert.ThrowsAny<ArgumentException>(() => ExecutionProviders.Provider(new OnnxProviderTarget("npu:0", Provider) { LibraryPath = path }));
    }

    [Fact]
    public void Names_are_required()
    {
        Assert.ThrowsAny<ArgumentException>(() => OnnxProviderLibraries.Register(" ", Library("first.dll")));
        Assert.ThrowsAny<ArgumentException>(() => ExecutionProviders.Provider(new OnnxProviderTarget("", Provider)));
        Assert.ThrowsAny<ArgumentException>(() => ExecutionProviders.Provider(new OnnxProviderTarget("npu:0", " ")));
        Assert.Throws<ArgumentNullException>(() => ExecutionProviders.Provider(null!));
    }

    /// <summary>The real ONNX Runtime with a file that is no library: the error has a code, and the message has no path.</summary>
    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public void Onnx_runtime_refuses_a_file_that_is_no_library()
    {
        var failure = AssertFails("load", () => OnnxProviderLibraries.Register("no-library", Library("no-library.dll", "text")));
        Assert.IsType<OnnxRuntimeException>(failure.InnerException);
        Assert.DoesNotContain("no-library", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public void Onnx_runtime_lists_the_processor()
    {
        var processor = Assert.Single(OnnxProviderLibraries.Devices(), device => device.ProviderName == "CPUExecutionProvider");
        Assert.Equal(EmbeddingDeviceKind.Cpu, processor.Kind);
    }

    [Fact]
    public void A_device_has_the_values_of_the_hardware_and_the_provider()
    {
        var device = ProviderRuntime.Describe(
            Provider, OrtHardwareDeviceType.GPU, 0x10DE, uint.MaxValue,
            new Dictionary<string, string> { ["Description"] = "A card", ["LUID"] = "18446744073709551615", ["Discrete"] = "1" },
            new Dictionary<string, string> { ["version"] = "2", ["Discrete"] = "0" });
        Assert.Equal((Provider, EmbeddingDeviceKind.Gpu, 0x10DE, -1, "A card", -1L), (device.ProviderName, device.Kind, device.VendorId, device.HardwareId, device.Name, device.AdapterLuid));
        Assert.Equal(["Description=A card", "Discrete=0", "LUID=18446744073709551615", "version=2"], device.Metadata.Select(entry => $"{entry.Key}={entry.Value}").Order(StringComparer.Ordinal));

        var unknown = ProviderRuntime.Describe(
            Provider, (OrtHardwareDeviceType)99, 0, 0, new Dictionary<string, string> { ["LUID"] = "-5", ["Description"] = " " }, new Dictionary<string, string>());
        Assert.Equal((EmbeddingDeviceKind.Unknown, null, null), (unknown.Kind, unknown.Name, unknown.AdapterLuid));
    }

    /// <summary>The engine never reads the id, and it belongs to the device in every status.</summary>
    [Theory]
    [InlineData("my npu / slot 3")]
    [InlineData("directml:0")]
    [InlineData("npu:0")]
    public void A_host_id_names_a_provider_device(string id)
    {
        _runtime.Found = [Gpu, Npu];
        var module = Module(new OnnxProviderTarget(id, Provider) { Kind = EmbeddingDeviceKind.Npu, VendorId = 0x5143 });
        module.Configure(NoOptions);
        Assert.Equal(id, module.DeviceId);
        Assert.Equal(new EmbeddingDeviceInfo(EmbeddingDeviceKind.Npu) { VendorId = 0x5143, SharesSystemMemory = true }, module.Info);
        Assert.Equal([Npu], _runtime.Used);
    }

    [Fact]
    public void Exactly_one_device_must_fit()
    {
        var twin = Gpu with { Name = "twin" };
        _runtime.Found = [Npu, Gpu, twin, Gpu with { ProviderName = "OtherExecutionProvider", HardwareId = 9 }];
        var gpu = new OnnxProviderTarget("mine", Provider) { Kind = EmbeddingDeviceKind.Gpu };
        AssertUnavailable("ambiguous", gpu);
        AssertUnavailable("ambiguous", gpu with { Kind = EmbeddingDeviceKind.Unknown });
        AssertUnavailable("missing", gpu with { HardwareId = 9 });
        AssertUnavailable("missing", gpu with { VendorId = 1 });
        AssertUnavailable("missing", gpu with { Kind = EmbeddingDeviceKind.Cpu });
        AssertUnavailable("missing", gpu with { ProviderName = "madeupexecutionprovider", HardwareId = 8 });
        AssertUnavailable("missing", gpu, _ => null);
        AssertUnavailable("missing", gpu, _ => Npu);
        AssertUnavailable("missing", gpu, _ => new OnnxProviderDevice(Provider, EmbeddingDeviceKind.Gpu, 0x5143, 8));
        Assert.Empty(_runtime.Used);

        IReadOnlyList<OnnxProviderDevice>? offered = null;
        Module(gpu, devices => (offered = devices)[1]).Configure(NoOptions);
        Assert.Equal([Gpu, twin], offered);
        Assert.Equal("twin", Assert.Single(_runtime.Used).Name);
    }

    /// <summary>Passed on, it would look as if the caller had cancelled the load.</summary>
    [Fact]
    public void A_choice_that_is_cancelled_is_a_failure_of_the_device()
    {
        _runtime.Found = [Npu];
        var module = Module(new OnnxProviderTarget("npu:0", Provider), _ => throw new OperationCanceledException());
        Assert.Throws<InvalidOperationException>(() => module.Configure(NoOptions));
    }

    [Fact]
    public void The_library_of_a_target_is_loaded_when_the_device_is_used()
    {
        var file = Library("first.dll");
        _runtime.Found = [Npu];
        var target = new OnnxProviderTarget("npu:0", Provider) { LibraryPath = file };
        var module = Module(target);
        Assert.Empty(_runtime.Loaded);
        module.Configure(NoOptions);
        module.Configure(NoOptions);
        Module(target with { DeviceId = "npu:again" }).Configure(NoOptions);
        Assert.Equal([(Provider, file)], _runtime.Loaded);
    }

    /// <summary>A provider without a library that lists no devices, for example CoreML. A wish for certain hardware cannot be met there.</summary>
    [Fact]
    public void A_provider_that_is_a_part_of_the_runtime_is_added_by_its_name()
    {
        var target = new OnnxProviderTarget("mac", "CoreML") { ProviderOptions = new Dictionary<string, string> { ["ModelFormat"] = "MLProgram" } };
        Module(target).Configure(NoOptions);
        Assert.Equal("CoreML ModelFormat=MLProgram", Assert.Single(_runtime.BuiltIn));
        AssertUnavailable("missing", target with { VendorId = 1 });
        AssertUnavailable("missing", target with { HardwareId = 1 });
        AssertUnavailable("missing", target, devices => devices.FirstOrDefault());
        AssertUnavailable("missing", target with { LibraryPath = Library("first.dll") });
        Assert.Single(_runtime.BuiltIn);
    }

    [Fact]
    public void The_options_reach_the_provider_as_they_were_and_no_text_shows_them()
    {
        const string secret = "C:/Users/somebody/cache";
        var options = new Dictionary<string, string> { ["cache_dir"] = secret };
        var target = new OnnxProviderTarget("npu:0", Provider) { ProviderOptions = options, LibraryPath = Library("first.dll") };
        _runtime.Found = [Npu];
        var module = Module(target);
        options["cache_dir"] = "changed later";
        module.Configure(NoOptions);
        Assert.Equal(secret, _runtime.Options!["cache_dir"]);
        Assert.Equal($"OnnxProviderTarget {{ DeviceId = npu:0, ProviderName = {Provider}, Kind = Unknown }}", target.ToString());
    }

    /// <summary>A format that the file does not have: the load fails only when the setting arrives.</summary>
    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task The_settings_of_the_session_reach_onnx_runtime()
    {
        _runtime.Found = [Npu];
        var target = new OnnxProviderTarget("npu:0", Provider);
        await using (var works = new OnnxEmbeddingProvider(TestModel.Definition, _files.Source, new OnnxEmbeddingOptions { Devices = [Module(target)] }))
        {
            await works.LoadAsync(Ct);
        }
        var other = target with { SessionConfig = new Dictionary<string, string> { ["session.load_model_format"] = "ORT" } };
        await using var fails = new OnnxEmbeddingProvider(TestModel.Definition, _files.Source, new OnnxEmbeddingOptions { Devices = [Module(other)] });
        await Assert.ThrowsAsync<EmbeddingException>(() => fails.LoadAsync(Ct));
    }

    /// <summary>Every further session has a copy of the weights: the number of threads for the processor must not decide about it.</summary>
    [Theory]
    [InlineData(false, false, 1)]
    [InlineData(false, true, null)]
    [InlineData(true, false, null)]
    public void A_device_for_one_text_at_a_time_gets_one_session(bool batches, bool concurrent, int? expected)
    {
        var module = Module(new OnnxProviderTarget("npu:0", Provider) { UsesBatches = batches, AllowsConcurrentRuns = concurrent });
        Assert.Equal((batches, concurrent, expected), (module.UsesBatches, module.AllowsConcurrentRuns, module.Tuning?.ParallelBatches));
    }

    [Fact]
    public void The_input_sizes_of_a_target_are_those_of_the_device()
    {
        var shapes = new List<EmbeddingInputShape> { new(4, 8), new(2, 32) };
        var module = Module(new OnnxProviderTarget("npu:0", Provider) { Shapes = shapes });
        shapes.Clear();
        Assert.Equal([new EmbeddingInputShape(4, 8), new EmbeddingInputShape(2, 32)], module.Shapes);
        Assert.Same(module.Shapes, ExecutionProviders.WithTuning(module, new EmbeddingDeviceTuning()).Shapes);
        Assert.Null(Module(new OnnxProviderTarget("npu:0", Provider)).Shapes);
    }

    /// <summary>One session per shape on the device of the library, which is loaded and reported once, and the vectors of any other device.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_target_with_fixed_input_sizes_gives_the_same_vectors(bool batches)
    {
        var sink = new ContentScanningEventSink(_files.Root);
        var file = Library("first.dll");
        _runtime.Found = [Npu];
        var opened = new List<string>();
        var target = new OnnxProviderTarget("npu:0", Provider) { LibraryPath = file, UsesBatches = batches, Shapes = [new(2, 32), new(4, 8)] };
        await using var provider = new OnnxEmbeddingProvider(TestModel.Definition, _files.Source, new OnnxEmbeddingOptions
        {
            Devices = [Module(target)],
            Events = sink,
            OpenSession = (module, path) =>
            {
                var session = OnnxEmbeddingProvider.OpenSession(module, path);
                opened.Add(string.Join('x', session.InputMetadata["input_ids"].Dimensions));
                return session;
            },
        });
        string[] texts = ["red", "green blue", string.Join(' ', Enumerable.Repeat("blue", 20))];
        var results = await provider.EmbedAsync(texts, EmbeddingPurpose.Passage, Ct);
        Assert.Equal(["4x8", "2x32"], opened);
        Assert.Equal([Npu, Npu], _runtime.Used);
        Assert.Equal((Provider, file), Assert.Single(_runtime.Loaded));
        Assert.Single(sink.Events.OfType<EmbeddingLibraryChecked>());
        foreach (var (text, result) in texts.Zip(results))
        {
            Assert.Null(result.Error);
            Assert.All(TestModel.Expected(text).Zip(result.Vector.ToArray()), pair => Assert.Equal(pair.First, pair.Second, tolerance: 1e-5f));
        }
        Assert.Empty(sink.Findings);
    }

    /// <summary>What cannot work is known before the library runs in the process.</summary>
    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_target_with_input_sizes_that_are_too_short_does_not_load_its_library()
    {
        var sink = new ContentScanningEventSink(_files.Root);
        _runtime.Found = [Npu];
        var target = new OnnxProviderTarget("npu:0", Provider) { LibraryPath = Library("first.dll"), Shapes = [new(4, 8)] };
        await using var provider = new OnnxEmbeddingProvider(
            TestModel.Definition, _files.Source, new OnnxEmbeddingOptions { Devices = [Module(target), ExecutionProviders.Cpu], Events = sink });
        await provider.LoadAsync(Ct);
        Assert.Equal(
            (EmbeddingDeviceState.Failed, EngineMessageCodes.EmbeddingDeviceShapesTooShort), (provider.Devices[0].State, provider.Devices[0].Error));
        Assert.Equal(EmbeddingDeviceState.Active, provider.Devices[1].State);
        Assert.Empty(_runtime.Loaded);
        Assert.Empty(sink.Events.OfType<EmbeddingLibraryChecked>());
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task The_telemetry_of_a_library_is_reported_before_the_library_and_the_session()
    {
        var sink = new ContentScanningEventSink("first.dll", _files.Root);
        var file = Library("first.dll", "Some telemetry of the vendor");
        _runtime.Found = [Npu];
        _runtime.OnLoad = _ => Assert.IsType<EmbeddingLibraryChecked>(Assert.Single(sink.Events));
        var device = ExecutionProviders.WithTuning(
            Module(new OnnxProviderTarget("npu:0", Provider) { Kind = EmbeddingDeviceKind.Npu, LibraryPath = file }), new EmbeddingDeviceTuning { ParallelBatches = 2 });
        await using var provider = new OnnxEmbeddingProvider(
            TestModel.Definition, _files.Source, new OnnxEmbeddingOptions { Devices = [device, ExecutionProviders.Cpu], Events = sink });
        await provider.LoadAsync(Ct);
        Assert.Equal(new EmbeddingLibraryChecked(EmbeddingDeviceKind.Npu, EmbeddingLibraryTelemetry.NotSwitchedOff), sink.Events[0]);
        Assert.Equal(ModelLoadOutcome.Loaded, Assert.IsType<ModelLoadMeasured>(sink.Events[1]).Outcome);
        Assert.Equal(2, sink.Events.Count);
        Assert.Equal((Provider, file), Assert.Single(_runtime.Loaded));
        Assert.Equal("npu:0", provider.Devices[0].DeviceId);
        Assert.Empty(sink.Findings);
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_library_that_cannot_be_used_costs_only_its_device()
    {
        var sink = new ContentScanningEventSink(_files.Root);
        var missing = Module(new OnnxProviderTarget("npu:0", Provider) { LibraryPath = Path.Combine(_files.Root, "missing.dll") });
        await using var provider = new OnnxEmbeddingProvider(
            TestModel.Definition, _files.Source, new OnnxEmbeddingOptions { Devices = [missing, ExecutionProviders.Cpu], Events = sink });
        await provider.LoadAsync(Ct);
        Assert.Equal((EmbeddingDeviceState.Failed, EngineMessageCodes.EmbeddingProviderLibraryFailed), (provider.Devices[0].State, provider.Devices[0].Error));
        Assert.Equal(EmbeddingDeviceState.Active, provider.Devices[1].State);
        Assert.IsType<ModelLoadMeasured>(Assert.Single(sink.Events));
        Assert.Empty(sink.Findings);
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task The_limit_for_npus_applies_to_a_target()
    {
        _runtime.Found = [Npu];
        var budget = new ResourceBudget();
        budget.SetLimits(WorkKind.Embedding, new ResourceLimits { AllowNpu = false });
        await using var provider = new OnnxEmbeddingProvider(
            TestModel.Definition, _files.Source,
            new OnnxEmbeddingOptions { Devices = [Module(new OnnxProviderTarget("npu:0", Provider) { Kind = EmbeddingDeviceKind.Npu })], Budget = budget });
        await provider.LoadAsync(Ct);
        Assert.Equal(["cpu"], provider.Devices.Select(device => device.DeviceId));
        Assert.Empty(_runtime.Used);
    }

    private const string Upload = "https://mobile.events.data.microsoft.com/OneCollector/1.0";
    private const string Events = "Microsoft.ML.ONNXRuntime";
    private const string Off = OnnxTelemetry.Variable;
    private const string OffWindows = OnnxTelemetry.WindowsVariable;

    /// <summary>The first rows are what the files of ONNX Runtime and its providers contain.</summary>
    [Theory]
    [InlineData(Upload + "|" + Events + "|" + Off + "|" + OffWindows, EmbeddingLibraryTelemetry.SwitchedOff, EmbeddingLibraryTelemetry.SwitchedOff)]   // WebGPU for Windows
    [InlineData(Upload + "|" + Off + "|" + OffWindows, EmbeddingLibraryTelemetry.SwitchedOff, EmbeddingLibraryTelemetry.SwitchedOff)]                  // WebGPU for Linux
    [InlineData(Events + "|" + OffWindows, EmbeddingLibraryTelemetry.SwitchedOff, EmbeddingLibraryTelemetry.NotFound)]                                 // ONNX Runtime 1.32 for Windows
    [InlineData(Events, EmbeddingLibraryTelemetry.NotSwitchedOff, EmbeddingLibraryTelemetry.NotFound)]                                                 // QNN; DirectML build 1.24.4
    [InlineData(Upload, EmbeddingLibraryTelemetry.NotSwitchedOff, EmbeddingLibraryTelemetry.NotSwitchedOff)]
    [InlineData(Upload + "|" + OffWindows, EmbeddingLibraryTelemetry.NotSwitchedOff, EmbeddingLibraryTelemetry.NotSwitchedOff)]
    [InlineData(Upload + "|" + Events + "|" + Off, EmbeddingLibraryTelemetry.NotSwitchedOff, EmbeddingLibraryTelemetry.SwitchedOff)]
    [InlineData("vendor_telemetry_init", EmbeddingLibraryTelemetry.NotSwitchedOff, EmbeddingLibraryTelemetry.NotSwitchedOff)]
    [InlineData("VENDOR_TELEMETRY", EmbeddingLibraryTelemetry.NotSwitchedOff, EmbeddingLibraryTelemetry.NotSwitchedOff)]
    [InlineData("nothing of interest", EmbeddingLibraryTelemetry.NotFound, EmbeddingLibraryTelemetry.NotFound)]
    [InlineData("", EmbeddingLibraryTelemetry.NotFound, EmbeddingLibraryTelemetry.NotFound)]
    public void The_file_says_whether_the_switches_reach_its_telemetry(string texts, EmbeddingLibraryTelemetry windows, EmbeddingLibraryTelemetry other)
    {
        foreach (var encoding in new[] { Encoding.ASCII, Encoding.Unicode })
        {
            var bytes = encoding.GetBytes(texts.Replace('|', '\0'));
            Assert.Equal(windows, LibraryTelemetry.Check(new MemoryStream(bytes), windows: true));
            Assert.Equal(other, LibraryTelemetry.Check(new MemoryStream(bytes), windows: false));
        }
    }

    /// <summary>The file is read in parts of 1 MiB, and a text can lie across the border of two.</summary>
    [Fact]
    public void A_text_is_found_at_every_place_of_a_large_file()
    {
        var text = Encoding.Unicode.GetBytes(Upload);
        foreach (var border in new[] { 1 << 20, 2 << 20 })
        {
            for (var start = border - text.Length - 60; start <= border + 60; start += 7)
            {
                var file = new byte[(2 << 20) + 500];
                text.CopyTo(file, start);
                Assert.Equal(EmbeddingLibraryTelemetry.NotSwitchedOff, LibraryTelemetry.Check(new MemoryStream(file), windows: false));
            }
        }
    }

    [Fact]
    public void The_check_loads_nothing()
    {
        Assert.Equal(EmbeddingLibraryTelemetry.SwitchedOff, _registry.Telemetry(Library("first.dll", Upload + " " + Off)));
        AssertFails("missing", () => _registry.Telemetry(Path.Combine(_files.Root, "missing.dll")));
        Assert.Empty(_runtime.Loaded);
        Assert.Equal(EmbeddingLibraryTelemetry.NotFound, OnnxProviderLibraries.CheckTelemetry(Library("second.dll")));
    }

    private IExecutionProviderModule Module(OnnxProviderTarget target, Func<IReadOnlyList<OnnxProviderDevice>, OnnxProviderDevice?>? pick = null) =>
        new ProviderModule(target, pick, _registry);

    private string Library(string name, string content = "made up")
    {
        var path = Path.Combine(_files.Root, name);
        File.WriteAllText(path, content);
        return path;
    }

    private void AssertUnavailable(
        string reason, OnnxProviderTarget target, Func<IReadOnlyList<OnnxProviderDevice>, OnnxProviderDevice?>? pick = null)
    {
        var failure = Assert.Throws<EmbeddingException>(() => Module(target, pick).Configure(NoOptions));
        Assert.Equal(EngineMessageCodes.EmbeddingDeviceUnavailable, failure.ErrorCode);
        Assert.Contains($"({reason})", failure.Message, StringComparison.Ordinal);
    }

    private static EmbeddingException AssertFails(string reason, Action call)
    {
        var failure = Assert.Throws<EmbeddingException>(call);
        Assert.Equal(EngineMessageCodes.EmbeddingProviderLibraryFailed, failure.ErrorCode);
        Assert.Contains($"({reason})", failure.Message, StringComparison.Ordinal);
        return failure;
    }

    /// <summary>Accepts every file and has the devices of the test. A session on one of them computes on the processor.</summary>
    private sealed class FakeRuntime : IProviderRuntime
    {
        public List<(string Name, string Path)> Loaded { get; } = [];

        public List<OnnxProviderDevice> Used { get; } = [];

        public List<string> BuiltIn { get; } = [];

        public IReadOnlyList<OnnxProviderDevice> Found { get; set; } = [];

        public IReadOnlyDictionary<string, string>? Options { get; private set; }

        public Exception? LoadFailure { get; set; }

        public Action<string>? OnLoad { get; set; }

        public void Load(string name, string path)
        {
            if (LoadFailure is { } failure)
            {
                throw failure;
            }
            OnLoad?.Invoke(path);
            Loaded.Add((name, path));
        }

        public IReadOnlyList<ProviderDevice> Devices() => [.. Found.Select(device => new ProviderDevice(device, (_, options) =>
        {
            Used.Add(device);
            Options = options;
        }))];

        public void AppendBuiltIn(SessionOptions options, string providerName, IReadOnlyDictionary<string, string> providerOptions) =>
            BuiltIn.Add($"{providerName} {string.Join(' ', providerOptions.Select(option => $"{option.Key}={option.Value}"))}");
    }
}
