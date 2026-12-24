// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Resources;
using ContextIndex.Engine.Testing;

namespace ContextIndex.Engine.Embeddings.Onnx.Tests;

/// <summary>The devices a provider has for a pool, and how they are opened and checked.</summary>
public sealed class PoolOpeningTests : PoolTestBase
{
    private static EmbeddingPoolDeviceUse Use(string id, int? batches = null) => new(id) { ParallelBatches = batches };

    private static SpeedMeasurement Speed(string device, int threads, double seconds, int day, string model = TestModel.Id) =>
        new(model, device, threads) { Chunks = 100, Tokens = 1_000, Seconds = seconds, UpdatedAt = DateTimeOffset.UnixEpoch.AddDays(day) };

    /// <summary>A GPU with one short fixed shape.</summary>
    private sealed class ShortDevice : IExecutionProviderModule
    {
        public string DeviceId => "npu:short";

        public bool UsesBatches => true;

        public EmbeddingDeviceInfo Info => new(EmbeddingDeviceKind.Npu);

        public IReadOnlyList<EmbeddingInputShape> Shapes => [new EmbeddingInputShape(1, 8)];

        public void Configure(Microsoft.ML.OnnxRuntime.SessionOptions options) => throw new NotSupportedException();
    }

    [Fact]
    public async Task The_devices_are_listed_in_their_order_without_opening_one()
    {
        var gpu = Device();
        var unknown = Device("other", EmbeddingDeviceKind.Unknown);
        await using var provider = Provider(gpu, new ShortDevice(), unknown, ExecutionProviders.Cpu);

        var devices = await provider.ListPoolDevicesAsync(Ct);

        Assert.Equal(["gpu:0", "npu:short", "other", "cpu"], devices.Select(device => device.DeviceId));
        Assert.Equal(
            [EmbeddingDeviceKind.Gpu, EmbeddingDeviceKind.Npu, EmbeddingDeviceKind.Unknown, EmbeddingDeviceKind.Cpu], devices.Select(device => device.Info.Kind));
        Assert.NotNull(devices[1].Problem);
        Assert.All([devices[0], devices[2], devices[3]], device => Assert.Null(device.Problem));
        Assert.All(devices, device => Assert.Null(device.PassagesPerSecond));
        Assert.Equal((0, 0), (gpu.Opened, unknown.Opened));
        Assert.False(provider.IsLoaded);

        provider.ChangeDevices([ExecutionProviders.Cpu]);
        Assert.Equal("cpu", Assert.Single(await provider.ListPoolDevicesAsync(Ct)).DeviceId);
    }

    [Fact]
    public async Task The_speed_of_a_device_is_that_of_its_parallel_batches_or_the_newest()
    {
        await using var provider = Provider(new OnnxEmbeddingOptions
        {
            Devices = [Device(), Device("gpu:1"), Device("gpu:2", tuning: new EmbeddingDeviceTuning { ParallelBatches = 5 }), ExecutionProviders.Cpu],
            SpeedSamples = Speeds, BatchesPerDevice = 2, Parallelism = 3,
        });
        Speeds.Known.AddRange(
        [
            Speed("gpu:0", threads: 2, seconds: 1, day: 1), Speed("gpu:0", threads: 7, seconds: 4, day: 9), Speed("gpu:0", threads: 2, seconds: 5, day: 9, model: "other"),
            Speed("gpu:1", threads: 8, seconds: 4, day: 1), Speed("gpu:1", threads: 9, seconds: 2, day: 2),
            Speed("gpu:2", threads: 5, seconds: 10, day: 1), Speed("gpu:2", threads: 2, seconds: 1, day: 2),
        ]);
        Assert.Equal([100.0, 50.0, 10.0, null], (await provider.ListPoolDevicesAsync(Ct)).Select(device => device.PassagesPerSecond));

        // Without the measurements the scheduler decides with less.
        Speeds.Fails = true;
        Assert.All(await provider.ListPoolDevicesAsync(Ct), device => Assert.Null(device.PassagesPerSecond));
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task The_pool_begins_with_the_first_device_and_the_others_join()
    {
        using var wait = new ManualResetEventSlim();
        var (first, second) = (Device(), Device("gpu:1"));
        second.Opening = () => wait.Wait(Limit, Ct);
        await using var provider = Provider(new OnnxEmbeddingOptions { Devices = [ExecutionProviders.Cpu, second, first], ProbeVectors = Probes, HardwareProfiles = Probes });

        await using var pool = await OpenAsync(provider, "gpu:0", "gpu:1", "cpu");

        Assert.Equal("gpu:0", Assert.Single(pool.Executors).DeviceId);
        // Before the first passage: later nothing would tell which device has made the index.
        Assert.NotNull(Probes.Stored);
        string[] texts = Texts(30);
        AssertComputed(texts, await EmbedAsync(pool.Executors[0], texts), "gpu:0");

        var change = pool.WaitForChangeAsync(Ct).AsTask();
        Assert.False(change.IsCompleted);
        wait.Set();
        // It says false when the last device has joined meanwhile too.
        await change.WaitAsync(Limit, Ct);
        Assert.True(pool.Executors.Count > 1);
        await HasAsync(pool, "gpu:0", "gpu:1", "cpu");
        await SettledAsync(pool);
        AssertDevices(pool, ("gpu:0", EmbeddingDeviceState.Active), ("gpu:1", EmbeddingDeviceState.Active), ("cpu", EmbeddingDeviceState.Active));
        foreach (var executor in pool.Executors)
        {
            AssertComputed(texts, await EmbedAsync(executor, texts), executor.DeviceId);
        }
        Assert.Equal(["Loaded"], Loads());
        var load = Assert.Single(Events.Events.OfType<Engine.Events.ModelLoadMeasured>());
        Assert.Equal((3, true), (load.Devices, load.UsesGpu));
        Assert.Equal(["gpu:0", "gpu:1", "cpu"], Assert.Single(Probes.Profiles).Devices.Select(device => device.DeviceId));
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task An_executor_says_what_it_is_and_how_much_it_takes()
    {
        await using var provider = Provider(new OnnxEmbeddingOptions
        {
            Devices = [Device(), Device("gpu:1", tuning: new EmbeddingDeviceTuning { ParallelBatches = 4 }), ExecutionProviders.Cpu], BatchesPerDevice = 2, Parallelism = 6,
        });
        await using var pool = await OpenAsync(provider, [Use("gpu:0"), Use("gpu:1"), Use("cpu")]);
        await SettledAsync(pool);
        // One more than it computes at once. The processor spreads one call over all its slots.
        Assert.Equal([3, 5, 2], pool.Executors.Select(executor => executor.MaxConcurrentBatches));
        Assert.Equal([EmbeddingDeviceKind.Gpu, EmbeddingDeviceKind.Gpu, EmbeddingDeviceKind.Cpu], pool.Executors.Select(executor => executor.Info.Kind));

        await using var other = await OpenAsync(provider, [Use("gpu:1", batches: 1)]);
        Assert.Equal(2, other.Executors[0].MaxConcurrentBatches);

        Assert.Empty(await EmbedAsync(pool.Executors[0]));
        await Assert.ThrowsAsync<ArgumentNullException>(() => pool.Executors[0].EmbedPassagesAsync(null!, Ct).AsTask());
        await Assert.ThrowsAsync<ArgumentException>(() => EmbedAsync(pool.Executors[0], "red", null!));
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task Wrong_devices_are_refused_and_a_repeated_one_counts_once()
    {
        var gpu = Device();
        var provider = Provider(gpu, ExecutionProviders.Cpu);
        await Assert.ThrowsAsync<ArgumentNullException>(() => provider.OpenPoolAsync(null!, Ct).AsTask());
        EmbeddingPoolDeviceUse[][] wrong = [[], [null!], [Use("")], [Use("gpu:0", batches: 0)]];
        foreach (var uses in wrong)
        {
            await Assert.ThrowsAsync<ArgumentException>(() => OpenAsync(provider, uses));
        }
        Assert.Equal(0, gpu.Opened);

        await using (var pool = await OpenAsync(provider, [Use("gpu:0", batches: 1), Use("gpu:0", batches: 3)]))
        {
            await SettledAsync(pool);
            Assert.Equal(2, Assert.Single(pool.Executors).MaxConcurrentBatches);
        }
        await provider.DisposeAsync();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => OpenAsync(provider, "gpu:0"));
        await Assert.ThrowsAsync<ObjectDisposedException>(() => provider.ListPoolDevicesAsync(Ct).AsTask());
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task An_unknown_device_is_left_out()
    {
        await using var provider = Provider(ExecutionProviders.Cpu);
        await using (var pool = await OpenAsync(provider, "none", "cpu"))
        {
            await SettledAsync(pool);
            AssertDevices(pool, ("none", EmbeddingDeviceState.Failed), ("cpu", EmbeddingDeviceState.Active));
            Assert.Equal(EngineMessageCodes.EmbeddingDeviceUnavailable, pool.Devices[0].Error);
        }
        var failure = await Assert.ThrowsAsync<EmbeddingException>(() => OpenAsync(provider, "none"));
        Assert.Equal(EngineMessageCodes.EmbeddingDeviceUnavailable, failure.ErrorCode);
    }

    [Theory]
    [InlineData("gpu:0", "cpu")]
    [InlineData("cpu", "gpu:0")]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_device_that_cannot_be_opened_is_left_out(string first, string second)
    {
        var gpu = Device();
        gpu.Opening = () => throw new NotSupportedException();
        await using var provider = Provider(gpu, ExecutionProviders.Cpu);
        await using var pool = await OpenAsync(provider, first, second);
        await SettledAsync(pool);
        Assert.Equal("cpu", Assert.Single(pool.Executors).DeviceId);
        var failed = pool.Devices.Single(device => device.DeviceId == "gpu:0");
        Assert.Equal((EmbeddingDeviceState.Failed, nameof(NotSupportedException)), (failed.State, failed.Error));
        Assert.Equal(["Loaded"], Loads());
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task Without_a_device_that_works_the_pool_does_not_open()
    {
        var (gpu, other) = (Device(), Device("gpu:1"));
        gpu.Opening = other.Opening = () => throw new NotSupportedException();
        await using var provider = Provider(gpu, other);

        var failure = await Assert.ThrowsAsync<EmbeddingException>(() => OpenAsync(provider, "gpu:0", "gpu:1"));

        Assert.Equal(EngineMessageCodes.EmbeddingDeviceUnavailable, failure.ErrorCode);
        Assert.IsType<NotSupportedException>(failure.InnerException);
        Assert.False(provider.IsLoaded);
        Assert.Equal(["Failed"], Loads());

        // Nothing of the failure is kept.
        gpu.Opening = null;
        await using var pool = await OpenAsync(provider, "gpu:0");
        Assert.Equal("gpu:0", pool.Executors[0].DeviceId);
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_device_with_other_vectors_than_the_first_one_is_left_out()
    {
        var bad = Device("bad:0");
        await using var provider = Provider(Device(), bad, ExecutionProviders.Cpu);
        await using (var pool = await OpenAsync(provider, "gpu:0", "bad:0", "cpu"))
        {
            await SettledAsync(pool);
            Assert.Equal(["gpu:0", "cpu"], pool.Executors.Select(executor => executor.DeviceId));
            AssertDevices(pool, ("gpu:0", EmbeddingDeviceState.Active), ("bad:0", EmbeddingDeviceState.Inconsistent), ("cpu", EmbeddingDeviceState.Active));
            Assert.Equal(1, bad.Freed);
        }
        // The first one decides, whichever it is.
        provider.Unload();
        await using var turned = await OpenAsync(provider, "bad:0", "cpu");
        await SettledAsync(turned);
        Assert.Equal("bad:0", Assert.Single(turned.Executors).DeviceId);
    }

    [Theory]
    [InlineData(DeviceVectorDecision.Refuse)]
    [InlineData(DeviceVectorDecision.QueriesOnly)]
    [InlineData(DeviceVectorDecision.UseAndMark)]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task The_vectors_of_the_index_decide_before_those_of_the_first_device(DeviceVectorDecision decision)
    {
        await using (var maker = Provider(new OnnxEmbeddingOptions { Devices = [ExecutionProviders.Cpu], ProbeVectors = Probes }))
        {
            await maker.LoadAsync(Ct);
        }
        var stored = Probes.Stored;
        await using var provider = Provider(new OnnxEmbeddingOptions
        {
            Devices = [Device("bad:0"), Device(), ExecutionProviders.Cpu], ProbeVectors = Probes,
            DeviceVectors = decision switch
            {
                DeviceVectorDecision.Refuse => DeviceVectorPolicies.RefuseBelow(0.99),
                DeviceVectorDecision.QueriesOnly => DeviceVectorPolicies.QueriesOnlyBelow(0.99),
                _ => DeviceVectorPolicies.UseAndMarkBelow(0.99),
            },
        });

        // It never works beside a device that fits, whatever the order.
        foreach (var ids in new[] { new[] { "bad:0", "gpu:0", "cpu" }, ["gpu:0", "bad:0", "cpu"] })
        {
            await using var pool = await OpenAsync(provider, ids);
            await SettledAsync(pool);
            Assert.Equal(["gpu:0", "cpu"], pool.Executors.Select(executor => executor.DeviceId));
            Assert.Equal(EmbeddingDeviceState.Inconsistent, pool.Devices.Single(device => device.DeviceId == "bad:0").State);
        }
        provider.Unload();

        if (decision == DeviceVectorDecision.UseAndMark)
        {
            await using var alone = await OpenAsync(provider, "bad:0");
            await SettledAsync(alone);
            Assert.All(await EmbedAsync(Assert.Single(alone.Executors), "red", "blue"), result => Assert.True(result.Deviates));
        }
        else
        {
            var failure = await Assert.ThrowsAsync<EmbeddingException>(() => OpenAsync(provider, "bad:0"));
            Assert.Equal(EngineMessageCodes.EmbeddingDeviceMismatch, failure.ErrorCode);
        }
        Assert.Same(stored, Probes.Stored);
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_text_that_fails_does_not_cost_the_device()
    {
        await using var provider = Provider(Device(), ExecutionProviders.Cpu);
        await using var pool = await OpenAsync(provider, "gpu:0", "cpu");
        await SettledAsync(pool);
        foreach (var executor in pool.Executors)
        {
            var results = await EmbedAsync(executor, "red", TestModel.FailingWord, "blue");
            AssertComputed(["red", "blue"], [results[0], results[2]], executor.DeviceId);
            Assert.Equal((EngineMessageCodes.EmbeddingTextFailed, executor.DeviceId), (results[1].Error?.Code, results[1].DeviceId));
        }
        Assert.Equal(2, pool.Executors.Count);
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_cancelled_opening_leaves_nothing_behind()
    {
        using var cancel = new CancellationTokenSource();
        using var wait = new ManualResetEventSlim();
        var gpu = Device();
        gpu.Opening = () =>
        {
            wait.Wait(Limit, Ct);
            cancel.Cancel();
        };
        await using var provider = Provider(gpu, ExecutionProviders.Cpu);

        // The call comes back when it waits for the first device. Cancelled before that, it could find the device open and succeed.
        var opening = provider.OpenPoolAsync([Use("gpu:0"), Use("cpu")], cancel.Token).AsTask();
        wait.Set();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => opening.WaitAsync(Limit, Ct));

        Assert.False(provider.IsLoaded);
        Assert.Equal((1, 1), (gpu.Opened, gpu.Freed));
        gpu.Opening = null;
        await using var pool = await OpenAsync(provider, "gpu:0");
        AssertComputed(["red"], await EmbedAsync(pool.Executors[0], "red"), "gpu:0");
    }

    /// <summary>The cancellation comes when the device already works. The wait of the caller has not seen it yet.</summary>
    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_device_that_opened_before_the_cancellation_was_seen_is_not_kept()
    {
        for (var round = 0; round < 30; round++)
        {
            using var cancel = new CancellationTokenSource();
            var gpu = Device();
            await using var provider = Provider(new OnnxEmbeddingOptions { Devices = [gpu], ProbeVectors = new CancellingStore(cancel) });
            try
            {
                await using var pool = await provider.OpenPoolAsync([Use("gpu:0")], cancel.Token).AsTask().WaitAsync(Limit, Ct);
                Assert.Single(pool.Executors);
            }
            catch (OperationCanceledException)
            {
                Assert.False(provider.IsLoaded);
                Assert.Equal(gpu.Opened, gpu.Freed);
            }
        }
    }

    /// <summary>Cancels when the vectors of the first device are stored, the last step before it joins the pool.</summary>
    private sealed class CancellingStore(CancellationTokenSource cancel) : IProbeVectorStore
    {
        public ValueTask<IReadOnlyList<ReadOnlyMemory<float>>?> ReadAsync(string key, CancellationToken cancellationToken = default) =>
            new((IReadOnlyList<ReadOnlyMemory<float>>?)null);

        public ValueTask SaveAsync(string key, IReadOnlyList<ReadOnlyMemory<float>> vectors, CancellationToken cancellationToken = default)
        {
            _ = cancel.CancelAsync();
            return ValueTask.CompletedTask;
        }
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task The_end_of_a_run_does_not_leave_a_device_behind_that_is_being_opened()
    {
        using var wait = new ManualResetEventSlim();
        var begun = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var slow = Device("gpu:1");
        slow.Opening = () =>
        {
            begun.TrySetResult();
            wait.Wait(Limit, Ct);
        };
        await using var provider = Provider(new OnnxEmbeddingOptions { Devices = [Device(), slow], ProbeVectors = Probes });
        var pool = await OpenAsync(provider, "gpu:0", "gpu:1");
        await begun.Task.WaitAsync(Limit, Ct);

        var end = pool.DisposeAsync().AsTask();
        Assert.False(end.IsCompleted);
        // A device that works before the load knows of the end joins the pool, and the provider keeps it with the others for the next one.
        await Probes.LoadStoppedAsync();
        wait.Set();
        await end.WaitAsync(Limit, Ct);

        Assert.Equal(1, slow.Freed);
        Assert.Empty(pool.Executors);
        Assert.False(await pool.WaitForChangeAsync(Ct));
        await pool.DisposeAsync();
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task Devices_that_are_changed_during_the_opening_replace_the_old_ones()
    {
        var (old, replacement) = (Device(), Device());
        OnnxEmbeddingProvider provider = null!;
        old.Opening = () => provider.ChangeDevices([replacement]);
        await using (provider = Provider(old))
        {
            await using var pool = await OpenAsync(provider, "gpu:0");
            await SettledAsync(pool);
            AssertComputed(["red"], await EmbedAsync(pool.Executors[0], "red"), "gpu:0");
            Assert.Equal((1, 1), (old.Opened, replacement.Opened));
            Assert.Equal(1, old.Freed);
        }
        Assert.Equal(1, replacement.Freed);
    }
}
