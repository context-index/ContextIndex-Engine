// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Events;
using ContextIndex.Engine.Resources;
using ContextIndex.Engine.Testing;

namespace ContextIndex.Engine.Embeddings.Onnx.Tests;

/// <summary><see cref="OnnxEmbeddingProvider.ChangeDevices"/>, with stand-ins on the processor.</summary>
public sealed class ChangeDevicesTests : IDisposable
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(30);

    private readonly TestModel _files = new(TestGraph.Switchable);
    private readonly SwitchDevice _first = new("gpu:1");
    private readonly SwitchDevice _second = new("gpu:2");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _first.Dispose();
        _second.Dispose();
        _files.Dispose();
    }

    private OnnxEmbeddingProvider Provider(OnnxEmbeddingOptions options) => new(TestModel.Definition, _files.Source, options);

    private static async Task<IReadOnlyList<EmbeddingResult>> PassagesAsync(OnnxEmbeddingProvider provider, params string[] texts) =>
        await provider.EmbedAsync(texts, EmbeddingPurpose.Passage, Ct).AsTask().WaitAsync(Limit, Ct);

    private static void AssertFrom(string device, IReadOnlyList<EmbeddingResult> results) => Assert.All(results, result =>
    {
        Assert.Null(result.Error);
        Assert.Equal(device, result.DeviceId);
    });

    private static string[] Names(OnnxEmbeddingProvider provider) => [.. provider.Devices.Select(device => device.DeviceId)];

    /// <summary>The loads and unloads in order: the outcome of a load, the reason of an unload.</summary>
    private static string[] Names(RecordingEventSink events) =>
        [.. events.Events.Select(e => e is ModelLoadMeasured load ? load.Outcome.ToString() : ((ModelUnloaded)e).Reason.ToString())];

    private sealed class Probes : IProbeVectorStore
    {
        public List<IReadOnlyList<ReadOnlyMemory<float>>> Saved { get; } = [];

        public Action? Saving { get; init; }

        public ValueTask<IReadOnlyList<ReadOnlyMemory<float>>?> ReadAsync(string key, CancellationToken cancellationToken = default) => new(Saved.LastOrDefault());

        public ValueTask SaveAsync(string key, IReadOnlyList<ReadOnlyMemory<float>> vectors, CancellationToken cancellationToken = default)
        {
            Saved.Add(vectors);
            Saving?.Invoke();
            return ValueTask.CompletedTask;
        }
    }

    private sealed class Profiles : IHardwareProfileStore
    {
        public List<HardwareProfile> Saved { get; } = [];

        public ValueTask SaveAsync(HardwareProfile profile, CancellationToken cancellationToken = default)
        {
            Saved.Add(profile);
            return ValueTask.CompletedTask;
        }

        public ValueTask<IReadOnlyList<HardwareProfile>> ReadAsync(CancellationToken cancellationToken = default) => new(Saved);
    }

    /// <summary>Accepts every device, after the test has acted.</summary>
    private sealed class Policy(Action<DeviceVectorComparison> asked) : IDeviceVectorPolicy
    {
        public ValueTask<DeviceVectorDecision> DecideAsync(DeviceVectorComparison comparison, CancellationToken cancellationToken = default)
        {
            asked(comparison);
            return ValueTask.FromResult(DeviceVectorDecision.Use);
        }
    }

    /// <summary>A stored index stays valid: other devices change neither the ids nor a single bit of the vectors.</summary>
    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task The_next_call_uses_the_new_devices_with_the_same_space_and_the_same_vectors()
    {
        var events = new RecordingEventSink();
        await using var provider = Provider(new OnnxEmbeddingOptions { Devices = [_first], Events = events });
        string[] texts = ["red", "blue green red blue", "green blue"];
        var (space, key) = (provider.Space.Id, provider.ProbeKey);
        var before = await PassagesAsync(provider, texts);

        provider.ChangeDevices([_second, ExecutionProviders.Cpu]);

        Assert.False(provider.IsLoaded);
        // What the last load found stays until the next one.
        Assert.Equal(["gpu:1"], Names(provider));
        var after = await PassagesAsync(provider, texts);
        Assert.Equal(["gpu:2"], Names(provider));
        AssertFrom("gpu:1", before);
        AssertFrom("gpu:2", after);
        Assert.All(before.Zip(after), pair => Assert.True(pair.First.Vector.Span.SequenceEqual(pair.Second.Vector.Span)));
        Assert.Equal((space, key), (provider.Space.Id, provider.ProbeKey));
        Assert.Equal(["Loaded", "Requested", "Loaded"], Names(events));
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task Before_the_first_load_nothing_is_unloaded_and_only_the_new_devices_are_opened()
    {
        var events = new RecordingEventSink();
        await using var provider = Provider(new OnnxEmbeddingOptions { Devices = [_first], Events = events });
        provider.ChangeDevices([_second]);
        Assert.Empty(events.Events);
        AssertFrom("gpu:2", await PassagesAsync(provider, "red"));
        Assert.Equal((0, 1), (_first.Opened, _second.Opened));
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task The_same_devices_are_loaded_again()
    {
        IExecutionProviderModule[] devices = [_first];
        await using var provider = Provider(new OnnxEmbeddingOptions { Devices = [_first] });
        await provider.LoadAsync(Ct);
        provider.ChangeDevices(devices);
        // The list was copied.
        devices[0] = _second;
        await provider.LoadAsync(Ct);
        Assert.Equal((2, 0), (_first.Opened, _second.Opened));
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_running_call_finishes_on_the_old_devices()
    {
        var waits = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var goOn = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var provider = Provider(new OnnxEmbeddingOptions
        {
            Devices = [_first], MaxBatchTokens = 16,
            // The first batch is computed, the second one waits.
            Budget = new StepBudget(step =>
            {
                if (step != 2)
                {
                    return Task.CompletedTask;
                }
                waits.SetResult();
                return goOn.Task;
            }),
        });
        var old = PassagesAsync(provider, "red", "blue", "green");
        await waits.Task.WaitAsync(Limit, Ct);

        provider.ChangeDevices([_second]);
        AssertFrom("gpu:2", await PassagesAsync(provider, "red"));
        Assert.False(old.IsCompleted);
        goOn.SetResult();

        AssertFrom("gpu:1", await old);
        Assert.Equal(["gpu:2"], Names(provider));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_load_for_the_old_devices_is_discarded_whatever_becomes_of_it(bool fails)
    {
        using var opening = new ManualResetEventSlim();
        using var goOn = new ManualResetEventSlim();
        _first.Opening = () =>
        {
            opening.Set();
            Assert.True(goOn.Wait(Limit));
            if (fails)
            {
                throw new NotSupportedException();
            }
        };
        var events = new RecordingEventSink();
        var probes = new Probes();
        var profiles = new Profiles();
        await using var provider = Provider(new OnnxEmbeddingOptions
        {
            Devices = [_first], Events = events, ProbeVectors = probes, HardwareProfiles = profiles,
        });
        // One call loads, the other one waits for it.
        var calls = Enumerable.Range(0, 2).Select(_ => PassagesAsync(provider, "red")).ToArray();
        Assert.True(await Task.Run(() => opening.Wait(Limit), Ct));

        provider.ChangeDevices([_second]);
        goOn.Set();

        Assert.All(await Task.WhenAll(calls), results => AssertFrom("gpu:2", results));
        Assert.Equal((1, 1), (_first.Opened, _second.Opened));
        Assert.Equal(["gpu:2"], Names(provider));
        Assert.Equal(["Cancelled", "Loaded"], Names(events));
        // Neither the vectors nor the devices of the discarded load were stored.
        Assert.Single(probes.Saved);
        Assert.Equal("gpu:2", Assert.Single(Assert.Single(profiles.Saved).Devices).DeviceId);
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_change_in_the_last_moment_of_a_load_frees_its_session()
    {
        var profiled = new ProfiledDevice(Directory.CreateDirectory(Path.Combine(_files.Root, "profiles")).FullName, concurrent: true);
        OnnxEmbeddingProvider? provider = null;
        var events = new RecordingEventSink();
        var probes = new Probes
        {
            // The last step of a load: the session is open and every check is done.
            Saving = () => provider!.ChangeDevices([_second]),
        };
        provider = Provider(new OnnxEmbeddingOptions { Devices = [profiled], ProbeVectors = probes, Events = events });
        await using (provider)
        {
            AssertFrom("gpu:2", await PassagesAsync(provider, "red"));
            Assert.Equal(["Cancelled", "Loaded"], Names(events));
            Assert.Equal(1, profiled.Sessions);
            Assert.Single(profiled.FreedSessions());
            Assert.Equal(DeviceVectorDecision.Use, Assert.Single(provider.Devices).Decision);
        }
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_change_during_the_last_check_of_a_load_leaves_no_trace_of_it()
    {
        var profiles = new Profiles();
        var probes = new Probes();
        using var single = new SwitchDevice("gpu:3", batches: false);
        OnnxEmbeddingProvider? provider = null;
        provider = Provider(new OnnxEmbeddingOptions
        {
            Devices = [_first], ProbeVectors = probes, HardwareProfiles = profiles,
            // Asked after the last inference of the check: nothing of the load looks at a cancellation any more.
            DeviceVectors = new Policy(comparison =>
            {
                if (comparison.DeviceId == "gpu:3")
                {
                    provider!.ChangeDevices([_second]);
                }
            }),
        });
        await using (provider)
        {
            await provider.LoadAsync(Ct);
            provider.ChangeDevices([single]);
            AssertFrom("gpu:2", await PassagesAsync(provider, "red"));
            Assert.Equal(1, single.Opened);
            Assert.Equal(["gpu:1", "gpu:2"], profiles.Saved.Select(profile => Assert.Single(profile.Devices).DeviceId));
        }
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task Cancelling_a_call_during_its_load_reports_the_token_of_the_caller()
    {
        using var opening = new ManualResetEventSlim();
        using var goOn = new ManualResetEventSlim();
        _first.Opening = () =>
        {
            opening.Set();
            Assert.True(goOn.Wait(Limit));
        };
        await using var provider = Provider(new OnnxEmbeddingOptions { Devices = [_first] });
        using var cancel = new CancellationTokenSource();
        var call = provider.LoadAsync(cancel.Token);
        Assert.True(await Task.Run(() => opening.Wait(Limit), Ct));
        await cancel.CancelAsync();
        provider.ChangeDevices([_second]);
        goOn.Set();

        var exception = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call.WaitAsync(Limit, Ct));
        Assert.Equal(cancel.Token, exception.CancellationToken);
        Assert.Equal(0, _second.Opened);
        AssertFrom("gpu:2", await PassagesAsync(provider, "red"));
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task New_devices_are_checked_against_the_stored_vectors()
    {
        _files.WriteGraph("other.onnx", TestGraph.Switchable, seed: 2);
        var probes = new Probes();
        await using var provider = Provider(new OnnxEmbeddingOptions
        {
            Devices = [_first], ProbeVectors = probes,
            OpenSession = (module, path) => OnnxEmbeddingProvider.OpenSession(
                module, module.DeviceId == "gpu:2" ? Path.Combine(Path.GetDirectoryName(path)!, "other.onnx") : path),
        });
        await provider.LoadAsync(Ct);

        provider.ChangeDevices([_second]);
        var refused = await Assert.ThrowsAsync<EmbeddingException>(() => provider.LoadAsync(Ct));
        Assert.Equal(EngineMessageCodes.EmbeddingDeviceMismatch, refused.ErrorCode);

        provider.ChangeDevices([_second, _first]);
        AssertFrom("gpu:1", await PassagesAsync(provider, "red"));
        Assert.Equal([EmbeddingDeviceState.Inconsistent, EmbeddingDeviceState.Active], provider.Devices.Select(device => device.State));
        Assert.Single(probes.Saved);
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task The_resource_budget_counts_the_new_devices()
    {
        var budget = new ResourceBudget();
        budget.SetLimits(WorkKind.Embedding, new ResourceLimits { AllowGpu = false });
        await using var provider = Provider(new OnnxEmbeddingOptions { Budget = budget });
        await provider.LoadAsync(Ct);
        Assert.Equal(["cpu"], Names(provider));

        provider.ChangeDevices([_first]);
        await provider.LoadAsync(Ct);
        Assert.Equal(["cpu"], Names(provider));
        budget.SetLimits(WorkKind.Embedding, ResourceLimits.None);
        await provider.LoadAsync(Ct);
        Assert.Equal(["gpu:1"], Names(provider));

        // With the processor only there is no GPU to forbid: the model stays.
        provider.ChangeDevices([ExecutionProviders.Cpu]);
        await provider.LoadAsync(Ct);
        var loaded = provider.Devices;
        budget.SetLimits(WorkKind.Embedding, new ResourceLimits { AllowGpu = false });
        await provider.LoadAsync(Ct);
        Assert.Same(loaded, provider.Devices);
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task Changes_during_many_calls_cost_no_text()
    {
        await using var provider = Provider(new OnnxEmbeddingOptions { Devices = [_first] });
        string[] texts = [.. Enumerable.Repeat("red green blue", 200)];
        var expected = TestModel.Expected(texts[0]);
        await Task.WhenAll(Enumerable.Range(0, 4).Select(call => Task.Run(async () =>
        {
            for (var i = 0; i < 20; i++)
            {
                // The other calls are anywhere: waiting for a load, loading, or between two batches.
                provider.ChangeDevices((call + i) % 2 == 0 ? [_second] : [_first, ExecutionProviders.Cpu]);
                foreach (var result in await PassagesAsync(provider, texts))
                {
                    Assert.Null(result.Error);
                    Assert.Equal(expected[0], result.Vector.Span[0], tolerance: 1e-5f);
                }
            }
        }, Ct)));
        Assert.True(_first.Opened > 0 && _second.Opened > 0);
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task Wrong_arguments_change_nothing_and_a_disposed_provider_refuses()
    {
        var provider = Provider(new OnnxEmbeddingOptions { Devices = [_first] });
        await provider.LoadAsync(Ct);
        Assert.Throws<ArgumentNullException>("devices", () => provider.ChangeDevices(null!));
        Assert.Throws<ArgumentException>("devices", () => provider.ChangeDevices([]));
        Assert.Throws<ArgumentException>("devices", () => provider.ChangeDevices([_second, null!]));
        Assert.True(provider.IsLoaded);
        AssertFrom("gpu:1", await PassagesAsync(provider, "red"));

        await provider.DisposeAsync();
        Assert.Throws<ObjectDisposedException>(() => provider.ChangeDevices([_second]));
    }
}
