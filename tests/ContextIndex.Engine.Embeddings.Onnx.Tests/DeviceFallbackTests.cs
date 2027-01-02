// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Events;
using ContextIndex.Engine.Testing;
using Microsoft.ML.OnnxRuntime;

namespace ContextIndex.Engine.Embeddings.Onnx.Tests;

/// <summary>
/// <see cref="EmbeddingDeviceLoss.UseNextDevice"/>: the next device of the list takes over the texts of a lost one. The devices are stand-ins on
/// the processor; those whose id begins with "bad" run a model with other vectors.
/// </summary>
public sealed class DeviceFallbackTests : StoreTestBase<InMemoryStoreFactory>, IAsyncDisposable
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(30);

    private readonly TestModel _files = new(TestGraph.Switchable);
    private readonly SwitchDevice _gpu = new();
    private readonly SwitchDevice _other = new("gpu:1");
    private readonly SwitchDevice _bad = new("bad:0");
    private readonly RecordingEventSink _events = new();

    public DeviceFallbackTests() => _files.WriteGraph("bad.onnx", TestGraph.Switchable, seed: 2);

    public new async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        _gpu.Dispose();
        _other.Dispose();
        _bad.Dispose();
        _files.Dispose();
    }

    private sealed class Probes(bool saves = true) : IProbeVectorStore
    {
        public IReadOnlyList<ReadOnlyMemory<float>>? Stored { get; set; }

        public bool Saves { get; set; } = saves;

        public bool Reads { get; set; } = true;

        public ValueTask<IReadOnlyList<ReadOnlyMemory<float>>?> ReadAsync(string key, CancellationToken cancellationToken = default) =>
            Reads ? new(Stored) : throw new IOException();

        public ValueTask SaveAsync(string key, IReadOnlyList<ReadOnlyMemory<float>> vectors, CancellationToken cancellationToken = default)
        {
            Stored = Saves ? vectors : throw new IOException();
            return ValueTask.CompletedTask;
        }
    }

    private sealed class Policy(IDeviceVectorPolicy inner) : IDeviceVectorPolicy
    {
        public List<DeviceVectorComparison> Asked { get; } = [];

        public ValueTask<DeviceVectorDecision> DecideAsync(DeviceVectorComparison comparison, CancellationToken cancellationToken = default)
        {
            Asked.Add(comparison);
            return inner.DecideAsync(comparison, cancellationToken);
        }
    }

    private sealed class Speeds : ISpeedSampleStore
    {
        public List<SpeedSample> Samples { get; } = [];

        public ValueTask RecordAsync(SpeedSample sample, CancellationToken cancellationToken = default)
        {
            Samples.Add(sample);
            return ValueTask.CompletedTask;
        }

        public ValueTask<IReadOnlyList<SpeedMeasurement>> ReadAsync(CancellationToken cancellationToken = default) => new([]);
    }

    /// <summary>
    /// A device that tells the test when its id is read. The provider reads it while it writes down a loss, under its lock. With a known kind the id is
    /// not read to find out whether the device is the processor.
    /// </summary>
    private sealed class WatchedDevice(SwitchDevice device) : IExecutionProviderModule
    {
        public Action? ReadingId { get; set; }

        public string DeviceId
        {
            get
            {
                ReadingId?.Invoke();
                return device.DeviceId;
            }
        }

        public bool UsesBatches => device.UsesBatches;

        public EmbeddingDeviceInfo Info { get; } = new(EmbeddingDeviceKind.Gpu);

        public void Configure(SessionOptions options) => device.Configure(options);
    }

    private OnnxEmbeddingProvider Provider(OnnxEmbeddingOptions options, EmbeddingDeviceLoss deviceLoss = EmbeddingDeviceLoss.UseNextDevice) =>
        new(TestModel.Definition, _files.Source, options with
        {
            DeviceLoss = deviceLoss, Events = _events,
            OpenSession = (module, path) => OnnxEmbeddingProvider.OpenSession(
                module, module.DeviceId.StartsWith("bad", StringComparison.Ordinal) ? Path.Combine(Path.GetDirectoryName(path)!, "bad.onnx") : path),
        });

    private static async Task<IReadOnlyList<EmbeddingResult>> PassagesAsync(OnnxEmbeddingProvider provider, params string[] texts) =>
        await provider.EmbedAsync(texts, EmbeddingPurpose.Passage, Ct).AsTask().WaitAsync(Limit, Ct);

    private static async Task<EmbeddingResult> QueryAsync(OnnxEmbeddingProvider provider, string text) =>
        (await provider.EmbedAsync([text], EmbeddingPurpose.Query, Ct).AsTask().WaitAsync(Limit, Ct))[0];

    /// <summary>Texts of different lengths: a wrong order of the batches would cut the longer ones.</summary>
    private static string[] Texts(int count) =>
        [.. Enumerable.Range(0, count).Select(i => string.Join(' ', Enumerable.Range(0, 1 + i * 7 % 25).Select(word => (word % 3) switch { 0 => "red", 1 => "blue", _ => "green" })))];

    private static void AssertComputed(IEnumerable<string> texts, IEnumerable<EmbeddingResult> results, string? device = null)
    {
        Assert.All(texts.Zip(results), pair =>
        {
            Assert.Null(pair.Second.Error);
            Assert.All(TestModel.Expected(pair.First).Zip(pair.Second.Vector.ToArray()), values => Assert.Equal(values.First, values.Second, tolerance: 1e-5f));
            if (device is not null)
            {
                Assert.Equal(device, pair.Second.DeviceId);
            }
        });
    }

    private static void AssertFailed(string code, IEnumerable<EmbeddingResult> results) => Assert.All(results, result =>
    {
        Assert.Equal(code, result.Error?.Code);
        Assert.Equal("gpu:0", result.DeviceId);
        Assert.True(result.Vector.IsEmpty);
    });

    private static void AssertDevices(OnnxEmbeddingProvider provider, params (string Id, EmbeddingDeviceState State)[] expected)
    {
        Assert.Equal(expected, provider.Devices.Select(device => (device.DeviceId, device.State)));
        Assert.All(provider.Devices.Where(device => device.State == EmbeddingDeviceState.Lost), device =>
            Assert.Equal(EngineMessageCodes.EmbeddingDeviceLost, device.Error));
    }

    /// <summary>The loads and unloads in order: the outcome of a load, the reason of an unload.</summary>
    private string[] Events() =>
        [.. _events.Events.Select(e => e is ModelLoadMeasured load ? load.Outcome.ToString() : ((ModelUnloaded)e).Reason.ToString())];

    /// <summary>Breaks the first GPU before this inference of the passages.</summary>
    private StepBudget BreakBefore(int inference) => new(step =>
    {
        if (step == inference)
        {
            _gpu.Broken = true;
        }
        return Task.CompletedTask;
    });

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task The_next_device_takes_over_what_is_not_finished(int lostBeforeBatch)
    {
        var speeds = new Speeds();
        await using var provider = Provider(new OnnxEmbeddingOptions
        {
            Devices = [_gpu, ExecutionProviders.Cpu], MaxBatchTokens = 64, SpeedSamples = speeds, Budget = BreakBefore(lostBeforeBatch),
        });
        // Three batches of four texts, one after the other.
        string[] texts = [.. Enumerable.Range(0, 12).Select(i => i % 2 == 0 ? "red green blue" : "blue blue red")];

        var results = await PassagesAsync(provider, texts);

        var finished = (lostBeforeBatch - 1) * 4;
        AssertComputed(texts.Take(finished), results.Take(finished), "gpu:0");
        AssertComputed(texts.Skip(finished), results.Skip(finished), "cpu");
        AssertDevices(provider, ("gpu:0", EmbeddingDeviceState.Lost), ("cpu", EmbeddingDeviceState.Active));
        var next = provider.Devices[1];
        Assert.Equal((DeviceVectorReference.LostDevice, DeviceVectorDecision.Use), (next.Reference, next.Decision));
        Assert.Equal(1, next.StoredCosine!.Value, 6);
        Assert.Equal(["Loaded", "DeviceLost", "Loaded"], Events());
        // The finished batches, the lost one, its first text alone, the probe text, and the other texts one by one on the processor.
        Assert.Equal(lostBeforeBatch - 1 + 3 + 12 - finished, provider.Memory.Entries);
        // The time of this call belongs to neither device.
        Assert.Empty(speeds.Samples);

        // From now on the processor works, and the GPU is left alone.
        AssertComputed(texts, await PassagesAsync(provider, texts), "cpu");
        Assert.Equal("cpu", (await QueryAsync(provider, "red")).DeviceId);
        Assert.Equal(1, _gpu.Opened);
        Assert.Equal("cpu", Assert.Single(speeds.Samples).DeviceId);
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_query_is_taken_over_too()
    {
        await using var provider = Provider(new OnnxEmbeddingOptions { Devices = [_gpu, ExecutionProviders.Cpu] });
        await provider.LoadAsync(Ct);
        _gpu.Broken = true;
        AssertComputed(["red blue"], [await QueryAsync(provider, "red blue")], "cpu");
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task Without_another_device_the_rest_fails_and_nothing_is_added_to_the_list()
    {
        await using var provider = Provider(new OnnxEmbeddingOptions { Devices = [_gpu], MaxBatchTokens = 64, Budget = BreakBefore(2) });
        string[] texts = [.. Enumerable.Repeat("red green blue", 8)];

        var results = await PassagesAsync(provider, texts);

        AssertComputed(texts.Take(4), results.Take(4), "gpu:0");
        AssertFailed(EngineMessageCodes.EmbeddingDeviceLost, results.Skip(4));
        AssertDevices(provider, ("gpu:0", EmbeddingDeviceState.Lost));
        Assert.False(provider.IsLoaded);
        var failure = await Assert.ThrowsAsync<EmbeddingException>(() => PassagesAsync(provider, "red"));
        Assert.Equal(EngineMessageCodes.EmbeddingDeviceLost, failure.ErrorCode);
        Assert.Equal(1, _gpu.Opened);
        AssertDevices(provider, ("gpu:0", EmbeddingDeviceState.Lost));
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task Another_device_that_cannot_be_opened_does_not_hide_the_loss()
    {
        await using var provider = Provider(new OnnxEmbeddingOptions { Devices = [_gpu, _other] });
        await provider.LoadAsync(Ct);
        _gpu.Broken = true;
        _other.Opening = () => throw new NotSupportedException();

        AssertFailed(EngineMessageCodes.EmbeddingDeviceLost, await PassagesAsync(provider, "red"));
        AssertDevices(provider, ("gpu:0", EmbeddingDeviceState.Lost), ("gpu:1", EmbeddingDeviceState.Failed));
        var failure = await Assert.ThrowsAsync<EmbeddingException>(() => provider.LoadAsync(Ct));
        Assert.Equal(EngineMessageCodes.EmbeddingDeviceLost, failure.ErrorCode);
        Assert.IsType<NotSupportedException>(failure.InnerException);
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task Several_devices_can_be_lost_in_one_call()
    {
        await using var provider = Provider(new OnnxEmbeddingOptions
        {
            Devices = [_gpu, _other, ExecutionProviders.Cpu], MaxBatchTokens = 32,
            Budget = new StepBudget(step =>
            {
                _gpu.Broken |= step >= 2;
                _other.Broken |= step >= 5;
                return Task.CompletedTask;
            }),
        });
        string[] texts = [.. Enumerable.Repeat("red green blue", 10)];

        var results = await PassagesAsync(provider, texts);

        AssertComputed(texts, results);
        Assert.Equal(["gpu:0", "gpu:1", "cpu"], results.Select(result => result.DeviceId).Distinct());
        AssertDevices(provider, ("gpu:0", EmbeddingDeviceState.Lost), ("gpu:1", EmbeddingDeviceState.Lost), ("cpu", EmbeddingDeviceState.Active));
        Assert.Equal((1, 1), (_gpu.Opened, _other.Opened));
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_text_the_model_cannot_process_fails_alone_and_loses_no_device()
    {
        await using var provider = Provider(new OnnxEmbeddingOptions { Devices = [_gpu, ExecutionProviders.Cpu] });

        var results = await PassagesAsync(provider, "red", TestModel.FailingWord, "blue");

        AssertComputed(["red", "blue"], [results[0], results[2]], "gpu:0");
        AssertFailed(EngineMessageCodes.EmbeddingTextFailed, [results[1]]);
        AssertDevices(provider, ("gpu:0", EmbeddingDeviceState.Active));

        // Also when the device is lost in the same call: the next device decides about each text again.
        _gpu.Broken = true;
        results = await PassagesAsync(provider, "red", TestModel.FailingWord, "blue");
        AssertComputed(["red", "blue"], [results[0], results[2]], "cpu");
        Assert.Equal((EngineMessageCodes.EmbeddingTextFailed, "cpu"), (results[1].Error?.Code, results[1].DeviceId));
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_lost_device_is_tried_again_only_when_the_application_asks_for_it()
    {
        var time = new ManualTime();
        await using var provider = Provider(new OnnxEmbeddingOptions
        {
            Devices = [_gpu, ExecutionProviders.Cpu], UnloadAfter = TimeSpan.FromMinutes(5), TimeProvider = time,
        });
        await provider.LoadAsync(Ct);
        _gpu.Broken = true;
        await PassagesAsync(provider, "red");
        _gpu.Broken = false;

        time.Advance(TimeSpan.FromMinutes(5));
        Assert.False(provider.IsLoaded);
        AssertComputed(["red"], await PassagesAsync(provider, "red"), "cpu");
        Assert.Equal(1, _gpu.Opened);
        AssertDevices(provider, ("gpu:0", EmbeddingDeviceState.Lost), ("cpu", EmbeddingDeviceState.Active));

        Assert.True(provider.Unload());
        AssertComputed(["red"], await PassagesAsync(provider, "red"), "gpu:0");
        AssertDevices(provider, ("gpu:0", EmbeddingDeviceState.Active));
        Assert.Null(provider.Devices[0].Reference);

        _gpu.Broken = true;
        await PassagesAsync(provider, "red");
        _gpu.Broken = false;
        provider.ChangeDevices([_gpu, ExecutionProviders.Cpu]);
        AssertComputed(["red"], await PassagesAsync(provider, "red"), "gpu:0");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task Two_calls_at_once_go_on_together_with_every_text_once(bool concurrent)
    {
        var opened = await LoseInTwoCallsAsync(concurrent);
        // One load for both: the second one finds the model of the first one.
        Assert.Equal(["Loaded", "DeviceLost", "Loaded", "Disposed"], Events());
        Assert.Equal(concurrent ? 1 : 2, opened);
    }

    /// <summary>
    /// Several inferences find the same loss. One that sees it a moment before the device is taken out must not give its text an error. The moment is short,
    /// so there are many rounds.
    /// </summary>
    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_loss_that_two_calls_find_at_once_gives_no_text_an_error()
    {
        for (var round = 0; round < 30; round++)
        {
            await LoseInTwoCallsAsync(concurrent: false);
        }
    }

    /// <summary>Returns how many sessions the lost device had.</summary>
    private async Task<int> LoseInTwoCallsAsync(bool concurrent)
    {
        using var gpu = new SwitchDevice(concurrent: concurrent);
        var allWait = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var provider = Provider(new OnnxEmbeddingOptions
        {
            Devices = [gpu, ExecutionProviders.Cpu], BatchesPerDevice = 2, MaxBatchTokens = 96,
            Budget = new StepBudget(step =>
            {
                // Each call has two workers. All four wait here, so no inference runs while the device is lost.
                if (step == 4)
                {
                    gpu.Broken = true;
                    allWait.SetResult();
                }
                return allWait.Task;
            }),
        });
        var texts = Texts(40);

        var calls = await Task.WhenAll(PassagesAsync(provider, texts), PassagesAsync(provider, texts));

        Assert.All(calls, results => AssertComputed(texts, results, "cpu"));
        return gpu.Opened;
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task With_several_devices_the_others_go_on_without_a_new_load(int slots)
    {
        await using var provider = Provider(new OnnxEmbeddingOptions
        {
            DeviceUse = EmbeddingDeviceUse.All, Devices = [ExecutionProviders.Cpu, _gpu], Parallelism = 1, BatchesPerDevice = slots, MaxBatchTokens = 64,
        });
        await provider.LoadAsync(Ct);
        _gpu.Broken = true;
        var texts = Texts(40);

        AssertComputed(texts, await PassagesAsync(provider, texts), "cpu");
        AssertComputed(texts, await PassagesAsync(provider, texts), "cpu");
        AssertDevices(provider, ("cpu", EmbeddingDeviceState.Active), ("gpu:0", EmbeddingDeviceState.Lost));
        Assert.True(provider.IsLoaded);
        Assert.Equal(["Loaded"], Events());
    }

    /// <summary>
    /// The first worker is held while it writes down the loss, until the second one has reacted to its own failure: it gave its text an error, or it tried
    /// the probe text and then has to wait for the first one.
    /// </summary>
    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_loss_that_another_worker_is_writing_down_gives_no_text_an_error()
    {
        var bothAsk = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var writing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gpu = new WatchedDevice(_gpu);
        await using var provider = Provider(new OnnxEmbeddingOptions
        {
            Devices = [gpu, ExecutionProviders.Cpu], BatchesPerDevice = 2, MaxBatchTokens = 1,
            Budget = new StepBudget(step =>
            {
                if (step == 2)
                {
                    bothAsk.SetResult();
                }
                return step switch { 1 => bothAsk.Task, 2 => writing.Task, _ => Task.CompletedTask };
            }),
        });
        await provider.LoadAsync(Ct);
        _gpu.Broken = true;
        var reads = 0;
        var reacted = false;
        gpu.ReadingId = () =>
        {
            if (Interlocked.Increment(ref reads) == 1)
            {
                writing.SetResult();
                // A result with an error has the id of the device. Otherwise each worker computes its text and the probe text: four inferences.
                reacted = SpinWait.SpinUntil(() => Volatile.Read(ref reads) > 1 || provider.Memory.Entries >= 4, Limit);
            }
        };

        var results = await PassagesAsync(provider, "red", "blue");

        Assert.True(reacted);
        AssertComputed(["red", "blue"], results, "cpu");
        AssertDevices(provider, ("gpu:0", EmbeddingDeviceState.Lost), ("cpu", EmbeddingDeviceState.Active));
        Assert.Equal(["Loaded", "DeviceLost", "Loaded"], Events());
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_device_with_other_vectors_does_not_take_over_and_the_one_after_it_does()
    {
        var policy = new Policy(DeviceVectorPolicies.Default);
        await using var provider = Provider(new OnnxEmbeddingOptions { Devices = [_gpu, _bad, ExecutionProviders.Cpu], DeviceVectors = policy });
        await provider.LoadAsync(Ct);
        Assert.Empty(policy.Asked);
        _gpu.Broken = true;

        AssertComputed(["red"], await PassagesAsync(provider, "red"), "cpu");
        AssertDevices(
            provider, ("gpu:0", EmbeddingDeviceState.Lost), ("bad:0", EmbeddingDeviceState.Inconsistent), ("cpu", EmbeddingDeviceState.Active));
        Assert.Equal(["bad:0", "cpu"], policy.Asked.Select(comparison => comparison.DeviceId));
        Assert.All(policy.Asked, comparison => Assert.Equal(DeviceVectorReference.LostDevice, comparison.Reference));
    }

    [Theory]
    [InlineData(DeviceVectorDecision.Refuse)]
    [InlineData(DeviceVectorDecision.QueriesOnly)]
    [InlineData(DeviceVectorDecision.UseAndMark)]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task When_only_a_deviating_device_is_left_the_policy_decides(DeviceVectorDecision decision)
    {
        await using var provider = Provider(new OnnxEmbeddingOptions
        {
            Devices = [_gpu, _bad],
            DeviceVectors = decision switch
            {
                DeviceVectorDecision.QueriesOnly => DeviceVectorPolicies.QueriesOnlyBelow(0.99),
                DeviceVectorDecision.UseAndMark => DeviceVectorPolicies.UseAndMarkBelow(0.99),
                _ => DeviceVectorPolicies.Default,
            },
        });
        await provider.LoadAsync(Ct);
        _gpu.Broken = true;

        var passage = (await PassagesAsync(provider, "red"))[0];

        if (decision == DeviceVectorDecision.UseAndMark)
        {
            Assert.Equal((null, "bad:0", true), (passage.Error, passage.DeviceId, passage.Deviates));
            return;
        }
        AssertFailed(EngineMessageCodes.EmbeddingDeviceMismatch, [passage]);
        if (decision == DeviceVectorDecision.QueriesOnly)
        {
            Assert.Equal("bad:0", (await QueryAsync(provider, "red")).DeviceId);
        }
        else
        {
            Assert.Equal(EngineMessageCodes.EmbeddingDeviceMismatch, (await Assert.ThrowsAsync<EmbeddingException>(() => QueryAsync(provider, "red"))).ErrorCode);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task The_stored_vectors_stay_those_of_the_device_that_made_the_index(bool saved)
    {
        var probes = new Probes(saves: saved);
        await using var provider = Provider(new OnnxEmbeddingOptions { Devices = [_gpu, _bad], ProbeVectors = probes, DeviceVectors = DeviceVectorPolicies.UseAndMarkBelow(0.99) });
        await provider.LoadAsync(Ct);
        var original = new Probes();
        await using (var maker = Provider(new OnnxEmbeddingOptions { ProbeVectors = original }))
        {
            await maker.LoadAsync(Ct);
        }
        probes.Saves = true;
        _gpu.Broken = true;

        Assert.True((await PassagesAsync(provider, "red"))[0].Deviates);

        Assert.Equal(saved ? DeviceVectorReference.Stored : DeviceVectorReference.LostDevice, provider.Devices[1].Reference);
        // A deviating device never writes its own vectors; what could not be stored before is stored now.
        Assert.Equal(1, EmbeddingProbes.Compare(original.Stored!, probes.Stored!), 6);
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_failure_while_the_next_device_is_loaded_keeps_the_finished_vectors()
    {
        var probes = new Probes();
        await using var provider = Provider(new OnnxEmbeddingOptions
        {
            Devices = [_gpu, ExecutionProviders.Cpu], ProbeVectors = probes, MaxBatchTokens = 32, Budget = BreakBefore(2),
        });
        await provider.LoadAsync(Ct);
        probes.Reads = false;
        var results = await PassagesAsync(provider, "red", "blue", "green", "red red");
        Assert.Equal(2, results.Count(result => result.Error is null));
        AssertFailed(EngineMessageCodes.EmbeddingDeviceLost, results.Where(result => result.Error is not null));
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task Cancelling_while_the_next_device_is_loaded_ends_the_call()
    {
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        await using var provider = Provider(new OnnxEmbeddingOptions { Devices = [_gpu, _other, ExecutionProviders.Cpu] });
        await provider.LoadAsync(Ct);
        _gpu.Broken = true;
        _other.Opening = cancel.Cancel;
        var failure = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => provider.EmbedAsync(["red"], EmbeddingPurpose.Passage, cancel.Token).AsTask().WaitAsync(Limit, Ct));
        Assert.Equal(cancel.Token, failure.CancellationToken);
        AssertComputed(["red"], await PassagesAsync(provider, "red"));
    }

    /// <summary>What was changed meanwhile was never compared with the lost device, unless both were compared with the stored vectors.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_call_on_replaced_devices_goes_on_only_with_vectors_that_were_compared(bool stored)
    {
        var waits = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var goOn = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var provider = Provider(new OnnxEmbeddingOptions
        {
            Devices = [_gpu, ExecutionProviders.Cpu], ProbeVectors = stored ? new Probes() : null,
            Budget = new StepBudget(_ =>
            {
                waits.TrySetResult();
                return goOn.Task;
            }),
        });
        var old = PassagesAsync(provider, "red", "blue");
        await waits.Task.WaitAsync(Limit, Ct);
        provider.ChangeDevices([_other]);
        await provider.LoadAsync(Ct);
        _gpu.Broken = true;
        goOn.SetResult();

        if (stored)
        {
            AssertComputed(["red", "blue"], await old, "gpu:1");
        }
        else
        {
            AssertFailed(EngineMessageCodes.EmbeddingDeviceLost, await old);
        }
        AssertDevices(provider, ("gpu:1", EmbeddingDeviceState.Active));
        Assert.True(provider.IsLoaded);
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_call_that_loses_its_device_after_the_provider_was_disposed_still_ends()
    {
        var waits = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var goOn = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var provider = Provider(new OnnxEmbeddingOptions
        {
            Devices = [_gpu, ExecutionProviders.Cpu],
            Budget = new StepBudget(_ =>
            {
                waits.TrySetResult();
                return goOn.Task;
            }),
        });
        var call = PassagesAsync(provider, "red");
        await waits.Task.WaitAsync(Limit, Ct);
        await provider.DisposeAsync();
        _gpu.Broken = true;
        goOn.SetResult();
        AssertFailed(EngineMessageCodes.EmbeddingDeviceLost, await call);
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task An_index_run_finishes_on_the_next_device()
    {
        var store = await OpenStoreAsync();
        await WriteAsync(store, Doc("red", "red red"), Doc("green", "green green"), Doc("blue", "blue"));
        await using var provider = Provider(new OnnxEmbeddingOptions { Devices = [_gpu, ExecutionProviders.Cpu], ProbeVectors = new StoreProbeVectors(store) });
        await provider.LoadAsync(Ct);
        _gpu.Broken = true;

        var run = await new CollectionEmbedder(store, provider).RunAsync(CollectionA, cancellationToken: Ct);

        Assert.Equal((3L, 0L), (run.Embedded, run.Failed));
        Assert.Equal(DeviceVectorReference.Stored, provider.Devices[1].Reference);
    }

    [Fact]
    public void The_call_fails_by_default_and_an_unknown_choice_is_refused()
    {
        Assert.Equal(EmbeddingDeviceLoss.Fail, new OnnxEmbeddingOptions().DeviceLoss);
        Assert.Throws<ArgumentOutOfRangeException>("options", () => new OnnxEmbeddingProvider(
            TestModel.Definition, _files.Source, new OnnxEmbeddingOptions { DeviceLoss = (EmbeddingDeviceLoss)7 }));
    }

    [Fact]
    public async Task MaxProcessThreads_is_not_limited_by_default_and_must_be_at_least_one()
    {
        Assert.Null(new OnnxEmbeddingOptions().MaxProcessThreads);
        Assert.Throws<ArgumentOutOfRangeException>("options", () => new OnnxEmbeddingProvider(
            TestModel.Definition, _files.Source, new OnnxEmbeddingOptions { MaxProcessThreads = 0 }));
        await using var provider = new OnnxEmbeddingProvider(TestModel.Definition, _files.Source, new OnnxEmbeddingOptions { MaxProcessThreads = 1 });
    }

    /// <summary>Q7b.</summary>
    [Fact]
    public async Task MaxPassageInferenceThreads_is_not_limited_by_default_and_must_be_at_least_one()
    {
        Assert.Null(new OnnxEmbeddingOptions().MaxPassageInferenceThreads);
        Assert.Throws<ArgumentOutOfRangeException>("options", () => new OnnxEmbeddingProvider(
            TestModel.Definition, _files.Source, new OnnxEmbeddingOptions { MaxPassageInferenceThreads = 0 }));
        await using var provider = new OnnxEmbeddingProvider(
            TestModel.Definition, _files.Source, new OnnxEmbeddingOptions { MaxPassageInferenceThreads = 1 });
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task With_Fail_the_whole_call_ends_at_the_first_device_error()
    {
        await using var provider = Provider(
            new OnnxEmbeddingOptions { Devices = [_gpu, ExecutionProviders.Cpu], MaxBatchTokens = 64, Budget = BreakBefore(2) },
            EmbeddingDeviceLoss.Fail);
        // Three batches of four texts, one after the other: the second one fails, the third is never tried.
        string[] texts = [.. Enumerable.Repeat("red green blue", 12)];

        var results = await PassagesAsync(provider, texts);

        AssertComputed(texts.Take(4), results.Take(4), "gpu:0");
        // The batch that failed: each of its own texts was tried alone and failed again.
        AssertFailed(EngineMessageCodes.EmbeddingTextFailed, results.Skip(4).Take(4));
        // The whole call ends there: the third batch is never tried.
        AssertFailed(EngineMessageCodes.EmbeddingDeviceLost, results.Skip(8));
        AssertDevices(provider, ("gpu:0", EmbeddingDeviceState.Lost));
        // The device was not removed: a later call tries it again, and it fails each of its texts on its own.
        Assert.True(provider.IsLoaded);
        _gpu.Broken = false;
        AssertComputed(["red"], await PassagesAsync(provider, "red"), "gpu:0");
        AssertDevices(provider, ("gpu:0", EmbeddingDeviceState.Active));
        Assert.Equal(1, _gpu.Opened);
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task With_UseCpuAtOnce_the_processor_takes_over_without_trying_another_GPU_first()
    {
        await using var provider = Provider(
            new OnnxEmbeddingOptions { Devices = [_gpu, _other, ExecutionProviders.Cpu], MaxBatchTokens = 64, Budget = BreakBefore(2) },
            EmbeddingDeviceLoss.UseCpuAtOnce);
        string[] texts = [.. Enumerable.Repeat("red green blue", 8)];

        var results = await PassagesAsync(provider, texts);

        AssertComputed(texts.Take(4), results.Take(4), "gpu:0");
        AssertComputed(texts.Skip(4), results.Skip(4), "cpu");
        AssertDevices(provider, ("gpu:0", EmbeddingDeviceState.Lost), ("gpu:1", EmbeddingDeviceState.Lost), ("cpu", EmbeddingDeviceState.Active));
        Assert.Equal(0, _other.Opened);

        // From now on the processor works, and both GPUs are left alone.
        AssertComputed(texts, await PassagesAsync(provider, texts), "cpu");
        Assert.Equal((1, 0), (_gpu.Opened, _other.Opened));
    }
}
