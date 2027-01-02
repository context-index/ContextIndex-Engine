// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Security.Cryptography;
using ContextIndex.Engine.Resources;
using ContextIndex.Engine.Testing;
using Microsoft.ML.OnnxRuntime;

namespace ContextIndex.Engine.Embeddings.Onnx.Tests;

/// <summary>The provider with real inference over a tiny generated model.</summary>
public sealed class OnnxEmbeddingProviderTests : IDisposable
{
    private readonly TestModel _files = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _files.Dispose();

    private OnnxEmbeddingProvider Provider(OnnxEmbeddingOptions? options = null, OnnxEmbeddingModel? model = null) =>
        new(model ?? TestModel.Definition, _files.Source, options);

    private static async Task<IReadOnlyList<EmbeddingResult>> EmbedAsync(OnnxEmbeddingProvider provider, params string[] texts) =>
        await provider.EmbedAsync(texts, EmbeddingPurpose.Passage, Ct);

    private static void AssertVector(float[] expected, EmbeddingResult actual)
    {
        Assert.Null(actual.Error);
        Assert.Equal(expected.Length, actual.Vector.Length);
        for (var i = 0; i < expected.Length; i++)
        {
            Assert.Equal(expected[i], actual.Vector.Span[i], tolerance: 1e-5f);
        }
    }

    /// <summary>A device that runs on the processor but, like a GPU, gets padded batches.</summary>
    private sealed class BatchDevice(string id = "batch:0", Action<SessionOptions>? configure = null) : IExecutionProviderModule
    {
        public string DeviceId => id;

        public bool UsesBatches => true;

        public void Configure(SessionOptions options) => configure?.Invoke(options);
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task Vectors_are_the_normalised_mean_of_the_real_tokens_in_the_order_of_the_texts()
    {
        await using var provider = Provider();
        string[] texts = ["red", "blue green red blue", "green blue"];
        var results = await EmbedAsync(provider, texts);
        Assert.Equal(3, results.Count);
        for (var i = 0; i < texts.Length; i++)
        {
            AssertVector(TestModel.Expected(texts[i]), results[i]);
        }
        Assert.Equal([3, 6, 4], results.Select(result => result.Tokens));
        Assert.Empty(await EmbedAsync(provider));
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task Padded_batches_give_the_same_vectors_as_single_texts()
    {
        await using var provider = Provider(new OnnxEmbeddingOptions { Devices = [new BatchDevice()] });
        string[] texts = [.. Enumerable.Range(1, 25).Select(i => string.Join(' ', Enumerable.Range(0, i).Select(n => (n % 3) switch { 0 => "red", 1 => "green", _ => "blue" })))];
        var results = await EmbedAsync(provider, texts);
        for (var i = 0; i < texts.Length; i++)
        {
            AssertVector(TestModel.Expected(texts[i]), results[i]);
        }
        Assert.True(Assert.Single(provider.Devices).BatchIndependent);
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_device_whose_vectors_depend_on_the_batch_gets_one_text_at_a_time()
    {
        _files.WriteGraph("model.onnx", TestGraph.BatchDependent);
        await using var batches = Provider(new OnnxEmbeddingOptions { Devices = [new BatchDevice()] });
        await using var single = Provider();
        string[] texts = ["red", "green green", "blue red green"];
        var expected = await EmbedAsync(single, texts);
        var actual = await EmbedAsync(batches, texts);
        Assert.False(Assert.Single(batches.Devices).BatchIndependent);
        Assert.All(expected.Zip(actual), pair => AssertVector(pair.First.Vector.ToArray(), pair.Second));
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task The_prefix_belongs_to_the_purpose()
    {
        await using var provider = Provider(model: TestModel.Definition with { QueryPrefix = "query : ", PassagePrefix = "passage : " });
        AssertVector(TestModel.Expected("query : red"), (await provider.EmbedAsync(["red"], EmbeddingPurpose.Query, Ct))[0]);
        AssertVector(TestModel.Expected("passage : red"), (await provider.EmbedAsync(["red"], EmbeddingPurpose.Passage, Ct))[0]);
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task Long_texts_are_cut_to_the_token_limit_and_vectors_to_the_chosen_length()
    {
        await using var provider = Provider(model: TestModel.Definition with { MaxInputTokens = 8, CutDimensions = 2 });
        var result = (await EmbedAsync(provider, string.Join(' ', Enumerable.Repeat("red", 5_000))))[0];
        Assert.Equal(8, result.Tokens);
        var full = TestModel.Expected("red red red red red red");
        var norm = MathF.Sqrt(full[0] * full[0] + full[1] * full[1]);
        AssertVector([full[0] / norm, full[1] / norm], result);
        Assert.Equal(2, provider.Space.Dimensions);
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task The_model_can_pool_itself()
    {
        _files.WriteGraph("model.onnx", TestGraph.Pooled);
        await using var provider = Provider(model: TestModel.Definition with { Pooling = EmbeddingPooling.Model });
        AssertVector(TestModel.Expected("red blue"), (await EmbedAsync(provider, "red blue"))[0]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task Only_the_text_that_fails_gets_an_error(bool batches)
    {
        await using var provider = Provider(batches ? new OnnxEmbeddingOptions { Devices = [new BatchDevice()] } : null);
        var results = await EmbedAsync(provider, "red", TestModel.FailingWord, "blue", TestModel.NanWord, "green");
        AssertVector(TestModel.Expected("red"), results[0]);
        AssertVector(TestModel.Expected("blue"), results[2]);
        AssertVector(TestModel.Expected("green"), results[4]);
        Assert.Equal(EngineMessageCodes.EmbeddingTextFailed, results[1].Error!.Code);
        Assert.Equal(EngineMessageCodes.EmbeddingTextFailed, results[3].Error!.Code);
        Assert.Equal("VectorNotUsable", results[3].Error!.Args["Error"]);
        Assert.True(results[1].Vector.IsEmpty);
        Assert.DoesNotContain(TestModel.FailingWord, results[1].Error!.ToString(), StringComparison.Ordinal);
    }

    /// <summary>Writes the record of the installer for the files that are in the folder now.</summary>
    private void WriteRecord(params string[] names)
    {
        var files = names.Select(name =>
        {
            var content = File.ReadAllBytes(Path.Combine(_files.Folder, name));
            return $$"""{"path":"{{name}}","sha256":"{{Convert.ToHexStringLower(SHA256.HashData(content))}}","sizeBytes":{{content.Length}}}""";
        });
        File.WriteAllText(
            Path.Combine(_files.Folder, "model.json"),
            "{\"model\":{\"id\":\"" + TestModel.Id + "\",\"files\":[" + string.Join(',', files) + "]},\"licenceAccepted\":false}");
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_model_file_with_another_checksum_than_its_record_is_not_loaded()
    {
        WriteRecord("model.onnx", "tokenizer.json");
        await using (var provider = Provider())
        {
            AssertVector(TestModel.Expected("red"), (await EmbedAsync(provider, "red"))[0]);
        }
        // Same size, other weights: another application replaced the file.
        _files.WriteGraph("model.onnx", TestGraph.Plain, seed: 2);
        await using var changed = Provider();
        var exception = await Assert.ThrowsAsync<EmbeddingException>(() => changed.LoadAsync(Ct));
        Assert.Equal(EngineMessageCodes.EmbeddingModelInvalid, exception.ErrorCode);
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task The_files_of_a_model_cannot_be_changed_while_it_is_loaded()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows refuses it to programs that do not take part in the locks.");
        Exception? write = null, move = null;
        await using var provider = Provider(new OnnxEmbeddingOptions
        {
            OpenSession = (module, path) =>
            {
                var session = OnnxEmbeddingProvider.OpenSession(module, path);
                write = Record.Exception(() => File.AppendAllText(path, "x"));
                move = Record.Exception(() => Directory.Move(_files.Folder, _files.Folder + "-old"));
                return session;
            },
        });
        await provider.LoadAsync(Ct);
        Assert.IsAssignableFrom<IOException>(write);
        Assert.NotNull(move);
        // Afterwards the files are free again.
        File.Delete(Path.Combine(_files.Folder, "model.onnx"));
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task The_next_device_takes_over_when_the_preferred_one_fails()
    {
        await using var provider = Provider(new OnnxEmbeddingOptions
        {
            Devices = [new BatchDevice("gpu:0", _ => throw new OnnxRuntimeExceptionProbe()), ExecutionProviders.Cpu],
        });
        AssertVector(TestModel.Expected("red"), (await EmbedAsync(provider, "red"))[0]);
        Assert.Equal([EmbeddingDeviceState.Failed, EmbeddingDeviceState.Active], provider.Devices.Select(device => device.State));
        Assert.Equal(nameof(OnnxRuntimeExceptionProbe), provider.Devices[0].Error);
    }

    /// <summary>Q2b: the raw message is never persisted, but a sanitized one, with more to go on than <see cref="EmbeddingDeviceStatus.Error"/>
    /// alone.</summary>
    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_failed_device_reports_a_sanitized_message_instead_of_the_raw_one()
    {
        const string path = @"C:\Users\someone\AppData\Local\onnxruntime_providers_cuda.dll";
        await using var provider = Provider(new OnnxEmbeddingOptions
        {
            Devices = [new BatchDevice("gpu:0", _ => throw new OnnxRuntimeExceptionProbe($"""LoadLibrary failed for "{path}".""")), ExecutionProviders.Cpu],
        });
        AssertVector(TestModel.Expected("red"), (await EmbedAsync(provider, "red"))[0]);
        var sanitized = provider.Devices[0].SanitizedMessage;
        Assert.DoesNotContain(path, sanitized ?? "", StringComparison.Ordinal);
        Assert.DoesNotContain("someone", sanitized ?? "", StringComparison.Ordinal);
        Assert.Contains("LoadLibrary failed", sanitized, StringComparison.Ordinal);
    }

    /// <summary>Q7b: a process-wide cap on inference threads, for passages only, never for a query.</summary>
    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task MaxPassageInferenceThreads_limits_passages_only_across_the_process()
    {
        var budget = new ResourceBudget();
        await using var provider = Provider(new OnnxEmbeddingOptions { Budget = budget, MaxPassageInferenceThreads = 1 });
        // Held the way a passage call of a different model on the same budget would hold it.
        var held = ThreadGate.Of(budget, "embedding-passages", 1).Enter(Ct);

        AssertVector(TestModel.Expected("red"), (await provider.EmbedAsync(["red"], EmbeddingPurpose.Query, Ct))[0]);

        var passage = provider.EmbedAsync(["red"], EmbeddingPurpose.Passage, Ct);
        await Task.Delay(20, Ct);
        Assert.False(passage.IsCompleted);

        held.Dispose();
        AssertVector(TestModel.Expected("red"), (await passage)[0]);
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task No_device_working_reports_the_cause_and_its_message()
    {
        await using var provider = Provider(new OnnxEmbeddingOptions
        {
            Devices = [new BatchDevice("gpu:0", _ => throw new OnnxRuntimeExceptionProbe("no driver"))],
        });

        var failure = await Assert.ThrowsAsync<EmbeddingException>(() => EmbedAsync(provider, "red"));

        Assert.Equal(EngineMessageCodes.EmbeddingDeviceUnavailable, failure.ErrorCode);
        Assert.Equal(nameof(OnnxRuntimeExceptionProbe), failure.EngineMessage.Args["Error"]);
        Assert.Equal("no driver", failure.EngineMessage.Args["Message"]);
    }

    private sealed class OnnxRuntimeExceptionProbe(string message = "") : Exception(message);

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task Several_devices_work_together_only_when_their_vectors_agree()
    {
        _files.WriteGraph("other.onnx", TestGraph.Plain, seed: 2);
        await using var provider = Provider(new OnnxEmbeddingOptions
        {
            DeviceUse = EmbeddingDeviceUse.All,
            Devices = [ExecutionProviders.Cpu, new BatchDevice("same"), new BatchDevice("different")],
            OpenSession = (module, path) => OnnxEmbeddingProvider.OpenSession(
                module, module.DeviceId == "different" ? Path.Combine(Path.GetDirectoryName(path)!, "other.onnx") : path),
        });
        string[] texts = [.. Enumerable.Range(0, 200).Select(i => i % 2 == 0 ? "red blue" : "green")];
        var results = await EmbedAsync(provider, texts);
        Assert.All(results.Zip(texts), pair => AssertVector(TestModel.Expected(pair.Second), pair.First));
        Assert.Equal(
            [EmbeddingDeviceState.Active, EmbeddingDeviceState.Active, EmbeddingDeviceState.Inconsistent],
            provider.Devices.Select(device => device.State));
        Assert.True(provider.Devices[1].MinCosine > 0.999);
        Assert.True(provider.Devices[2].MinCosine < 0.999);
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_first_device_that_computes_only_zero_vectors_does_not_become_the_reference()
    {
        _files.WriteFixedGraph("zero.onnx", new float[TestModel.Dimensions]);
        await using var provider = Provider(new OnnxEmbeddingOptions
        {
            Devices = [new BatchDevice("zero"), new BatchDevice("good")],
            OpenSession = (module, path) => OnnxEmbeddingProvider.OpenSession(
                module, module.DeviceId == "zero" ? Path.Combine(Path.GetDirectoryName(path)!, "zero.onnx") : path),
        });

        var results = await EmbedAsync(provider, "red");

        AssertVector(TestModel.Expected("red"), Assert.Single(results));
        Assert.Equal([EmbeddingDeviceState.Inconsistent, EmbeddingDeviceState.Active], provider.Devices.Select(device => device.State));
        Assert.Equal(EngineMessageCodes.EmbeddingDeviceImplausible, provider.Devices[0].Error);
        Assert.Null(provider.Devices[0].MinCosine);
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_device_that_deliberately_returns_only_zero_vectors_works_with_AllowZeroVectors()
    {
        _files.WriteFixedGraph("model.onnx", new float[TestModel.Dimensions]);
        await using var provider = Provider(new OnnxEmbeddingOptions { AllowZeroVectors = true });

        var results = await EmbedAsync(provider, "red", "blue green");

        Assert.All(results, result => AssertVector(new float[TestModel.Dimensions], result));
        Assert.Equal(EmbeddingDeviceState.Active, Assert.Single(provider.Devices).State);
        Assert.Null(provider.Devices[0].Error);
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_first_device_is_enough_by_default()
    {
        await using var provider = Provider(new OnnxEmbeddingOptions { Devices = [ExecutionProviders.Cpu, new BatchDevice()] });
        await provider.LoadAsync(Ct);
        Assert.Equal("cpu", Assert.Single(provider.Devices).DeviceId);
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task Missing_and_damaged_files_have_their_own_codes()
    {
        async Task<string> CodeAsync(OnnxEmbeddingModel model)
        {
            await using var provider = Provider(model: model);
            return (await Assert.ThrowsAsync<EmbeddingException>(() => provider.LoadAsync(Ct))).ErrorCode;
        }

        Assert.Equal(EngineMessageCodes.EmbeddingModelMissing, await CodeAsync(TestModel.Definition with { Id = "absent" }));
        Assert.Equal(EngineMessageCodes.EmbeddingModelMissing, await CodeAsync(TestModel.Definition with { ModelFile = "absent.onnx" }));
        // The tokenizer file has another format, the vectors another length, the model no pooled output.
        Assert.Equal(EngineMessageCodes.EmbeddingModelInvalid, await CodeAsync(TestModel.Definition with { TokenizerFile = "model.onnx" }));
        Assert.Equal(EngineMessageCodes.EmbeddingModelInvalid, await CodeAsync(TestModel.Definition with { ModelDimensions = 5 }));
        Assert.Equal(EngineMessageCodes.EmbeddingModelInvalid, await CodeAsync(TestModel.Definition with { Pooling = EmbeddingPooling.Model }));
        await File.WriteAllTextAsync(Path.Combine(_files.Folder, "text.onnx"), "not a model", Ct);
        Assert.Equal(EngineMessageCodes.EmbeddingDeviceUnavailable, await CodeAsync(TestModel.Definition with { ModelFile = "text.onnx" }));
    }

    [Fact]
    public async Task A_missing_native_library_is_reported_as_such()
    {
        await using var provider = Provider(new OnnxEmbeddingOptions { OpenSession = (_, _) => throw new DllNotFoundException() });
        var exception = await Assert.ThrowsAsync<EmbeddingException>(() => provider.LoadAsync(Ct));
        Assert.Equal(EngineMessageCodes.EmbeddingRuntimeMissing, exception.ErrorCode);
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_failed_load_is_tried_again_by_the_next_call()
    {
        var attempts = 0;
        await using var provider = Provider(new OnnxEmbeddingOptions
        {
            OpenSession = (module, path) =>
                ++attempts == 1 ? throw new DllNotFoundException() : OnnxEmbeddingProvider.OpenSession(module, path),
        });
        await Assert.ThrowsAsync<EmbeddingException>(() => provider.LoadAsync(Ct));
        Assert.Null((await EmbedAsync(provider, "red"))[0].Error);
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task The_model_is_loaded_once_by_calls_at_the_same_time()
    {
        var loads = 0;
        await using var provider = Provider(new OnnxEmbeddingOptions
        {
            OpenSession = (module, path) =>
            {
                Interlocked.Increment(ref loads);
                return OnnxEmbeddingProvider.OpenSession(module, path);
            },
        });
        Assert.False(provider.IsLoaded);
        var results = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => EmbedAsync(provider, "red", "blue")));
        Assert.All(results, result => AssertVector(TestModel.Expected("blue"), result[1]));
        Assert.Equal(1, loads);
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task An_idle_model_leaves_the_memory_and_comes_back()
    {
        var time = new ManualTime();
        await using var provider = Provider(new OnnxEmbeddingOptions { UnloadAfter = TimeSpan.FromMinutes(5), TimeProvider = time });
        await provider.LoadAsync(Ct);
        time.Advance(TimeSpan.FromMinutes(4));
        await EmbedAsync(provider, "red");
        time.Advance(TimeSpan.FromMinutes(4));
        Assert.True(provider.IsLoaded);
        time.Advance(TimeSpan.FromMinutes(1));
        Assert.False(provider.IsLoaded);
        AssertVector(TestModel.Expected("red"), (await EmbedAsync(provider, "red"))[0]);
        Assert.True(provider.Unload());
        Assert.False(provider.Unload());
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task Unloading_and_disposing_during_calls_lets_them_finish()
    {
        var provider = Provider();
        string[] texts = [.. Enumerable.Repeat("red green blue", 2_000)];
        var running = Enumerable.Range(0, 4).Select(_ => EmbedAsync(provider, texts)).ToArray();
        for (var i = 0; i < 20; i++)
        {
            provider.Unload();
            await Task.Yield();
        }
        foreach (var results in await Task.WhenAll(running))
        {
            Assert.All(results, result => Assert.Null(result.Error));
        }
        await provider.DisposeAsync();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => EmbedAsync(provider, "red"));
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task Cancelling_stops_the_call_and_leaves_the_provider_usable()
    {
        await using var provider = Provider();
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await provider.EmbedAsync(["red"], EmbeddingPurpose.Query, cancelled.Token));

        await provider.LoadAsync(Ct);
        using var during = new CancellationTokenSource();
        string[] many = [.. Enumerable.Repeat("red green blue", 300_000)];
        var call = provider.EmbedAsync(many, EmbeddingPurpose.Passage, during.Token).AsTask();
        await during.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call);
        AssertVector(TestModel.Expected("red"), (await EmbedAsync(provider, "red"))[0]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task The_estimated_memory_stays_in_the_budget_and_larger_texts_still_run(bool batches)
    {
        // Room for two short texts; the long one alone needs more than the budget.
        var budget = 2 * MemoryGate.Estimate(1, 16, TestModel.Dimensions);
        await using var provider = Provider(new OnnxEmbeddingOptions
        {
            Parallelism = 8, MemoryBudgetBytes = budget, Devices = [batches ? new BatchDevice() : ExecutionProviders.Cpu],
        });
        var longText = string.Join(' ', Enumerable.Repeat("red", 30));
        string[] texts = [.. Enumerable.Repeat("red green", 300), longText];
        var results = await EmbedAsync(provider, texts);
        Assert.All(results.Zip(texts), pair => AssertVector(TestModel.Expected(pair.Second), pair.First));
        Assert.InRange(provider.Memory.Peak, 1, budget);
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task Speeds_and_the_hardware_profile_are_recorded_without_failing_the_call()
    {
        var speeds = new JsonSpeedSampleStore(Path.Combine(_files.Root, "state", "speeds.json"));
        var profiles = new JsonHardwareProfileStore(Path.Combine(_files.Root, "state", "hardware.json"));
        await using (var provider = Provider(new OnnxEmbeddingOptions { Parallelism = 2, SpeedSamples = speeds, HardwareProfiles = profiles }))
        {
            await EmbedAsync(provider, "red");
            Assert.Empty(await speeds.ReadAsync(Ct));
            await EmbedAsync(provider, [.. Enumerable.Repeat("red", 10)]);
        }
        var speed = Assert.Single(await speeds.ReadAsync(Ct));
        Assert.Equal((TestModel.Id, "cpu", 2, 10.0, 30.0), (speed.ModelId, speed.DeviceId, speed.Threads, speed.Chunks, speed.Tokens));
        var profile = Assert.Single(await profiles.ReadAsync(Ct));
        Assert.Equal(EmbeddingDeviceState.Active, Assert.Single(profile.Devices).State);
        Assert.NotEmpty(profile.RuntimeVersion);
        Assert.DoesNotContain(Environment.MachineName, await File.ReadAllTextAsync(Path.Combine(_files.Root, "state", "hardware.json"), Ct), StringComparison.OrdinalIgnoreCase);

        // A folder in place of the file: every write fails.
        var broken = Directory.CreateDirectory(Path.Combine(_files.Root, "broken.json")).FullName;
        await using var other = Provider(new OnnxEmbeddingOptions { SpeedSamples = new JsonSpeedSampleStore(broken), HardwareProfiles = new JsonHardwareProfileStore(broken) });
        Assert.All(await EmbedAsync(other, [.. Enumerable.Repeat("red", 10)]), result => Assert.Null(result.Error));
    }

    [Fact]
    public void The_space_changes_with_everything_that_changes_vectors()
    {
        var model = TestModel.Definition;
        OnnxEmbeddingModel[] variants =
        [
            model, model with { Id = "other" }, model with { Revision = "2" }, model with { CutDimensions = 2 },
            model with { Pooling = EmbeddingPooling.Cls }, model with { Normalization = EmbeddingNormalization.None },
            model with { PassagePrefix = "passage: " }, model with { MaxInputTokens = 64 },
        ];
        Assert.Equal(variants.Length, variants.Select(variant => variant.Space.Id).Distinct().Count());
        // A query prefix does not change the stored vectors.
        Assert.Equal(model.Space.Id, (model with { QueryPrefix = "query: " }).Space.Id);
    }

    [Fact]
    public void Wrong_definitions_are_refused()
    {
        void Refused(OnnxEmbeddingModel model) => Assert.ThrowsAny<ArgumentException>(() => new OnnxEmbeddingProvider(model, _files.Source));
        Refused(TestModel.Definition with { CutDimensions = 3 });
        Refused(TestModel.Definition with { ModelFile = "../model.onnx" });
        Refused(TestModel.Definition with { TokenizerFile = "C:tokenizer.json" });
        Refused(TestModel.Definition with { Id = "a|b" });
        Refused(TestModel.Definition with { TokenizerIds = (EmbeddingTokenizerIds)2 });
        Assert.Throws<ArgumentException>(() => Provider(new OnnxEmbeddingOptions { Devices = [] }));
    }

    [Theory]
    [InlineData("..")]
    [InlineData("../tiny")]
    [InlineData("tiny/..")]
    [InlineData(".hidden")]
    [InlineData("C:")]
    public async Task A_model_id_never_leaves_the_folder(string id) =>
        Assert.Null(await _files.Source.FindModelFolderAsync(id, Ct));

    [Fact]
    public void The_built_in_models_are_valid_and_have_different_spaces()
    {
        Assert.Equal(7, OnnxEmbeddingModels.All.Count);
        Assert.All(OnnxEmbeddingModels.All, model => new OnnxEmbeddingProvider(model, _files.Source));
        Assert.Equal(7, OnnxEmbeddingModels.All.Select(model => model.Space.Id).Distinct().Count());
        Assert.Equal(384, OnnxEmbeddingModels.Find("multilingual-e5-small")!.ModelDimensions);
        Assert.Null(OnnxEmbeddingModels.Find("unknown"));
    }

    /// <summary>The catalog's own Precision must stay the one the real file has, for every built-in model whose folder is given.</summary>
    [Theory]
    [InlineData("multilingual-e5-small")]
    [InlineData("multilingual-e5-small-fp16")]
    [InlineData("embeddinggemma-300m")]
    [InlineData("embeddinggemma-300m-fp32")]
    public async Task The_built_in_precision_is_that_of_the_real_file(string id)
    {
        var models = Environment.GetEnvironmentVariable("CONTEXTINDEX_TEST_MODELS_ROOT");
        Assert.SkipWhen(models is null, "Set CONTEXTINDEX_TEST_MODELS_ROOT to a folder with the built-in models.");
        var folder = Path.Combine(models, id);
        Assert.SkipUnless(Directory.Exists(folder), $"{folder} is missing.");
        var model = OnnxEmbeddingModels.Find(id)!;
        var reading = await EmbeddingModelReader.ReadAsync(folder, model.Id, model.Revision, cancellationToken: Ct);
        Assert.Equal(model.Precision, reading.Model!.Precision);
    }

    /// <summary>The real model, when a folder with it is given; the check of the whole path with a real tokenizer.</summary>
    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_real_model_finds_the_passage_that_answers_the_question()
    {
        var root = Environment.GetEnvironmentVariable("CONTEXTINDEX_TEST_MODELS_ROOT");
        Assert.SkipWhen(root is null, "Set CONTEXTINDEX_TEST_MODELS_ROOT to a folder with multilingual-e5-small.");
        await using var provider = new OnnxEmbeddingProvider(OnnxEmbeddingModels.Find("multilingual-e5-small")!, new FolderModelSource(root));
        var passages = await EmbedAsync(provider, "Orders are shipped after the payment is confirmed.", "Die Katze schläft auf dem Sofa.");
        var query = (await provider.EmbedAsync(["Wann wird meine Bestellung versendet?"], EmbeddingPurpose.Query, Ct))[0];
        Assert.True(PoolingMath.Cosine(query.Vector.Span, passages[0].Vector.Span) > PoolingMath.Cosine(query.Vector.Span, passages[1].Vector.Span));
    }
}
