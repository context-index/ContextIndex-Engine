// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Events;
using ContextIndex.Engine.Resources;

using ContextIndex.Engine.Storage;
using ContextIndex.Engine.Testing;

namespace ContextIndex.Engine.Embeddings.Onnx.Tests;

/// <summary>What the resource budget does to a pool, the speed of each device, and whole index runs.</summary>
public sealed class PoolRunTests : PoolTestBase
{
    private static readonly ResourceLimits NoGpu = new() { AllowGpu = false };

    private readonly SwitchBudget _budget = new();

    private OnnxEmbeddingProvider Limited(params IExecutionProviderModule[] devices) => Provider(new OnnxEmbeddingOptions
    {
        Devices = devices, Budget = _budget, PoolLimitCheck = TimeSpan.FromMilliseconds(5), SpeedSamples = Speeds,
    });

    [Theory]
    [InlineData(EmbeddingDeviceKind.Gpu)]
    [InlineData(EmbeddingDeviceKind.Npu)]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_forbidden_device_leaves_and_comes_back(EmbeddingDeviceKind kind)
    {
        var device = Device("one", kind);
        var other = Device("two", kind == EmbeddingDeviceKind.Gpu ? EmbeddingDeviceKind.Npu : EmbeddingDeviceKind.Gpu);
        await using var provider = Limited(device, other, ExecutionProviders.Cpu);
        await using var pool = await OpenAsync(provider, "one", "two", "cpu");
        await HasAsync(pool, "one", "two", "cpu");
        var executor = On(pool, "one");

        _budget.Limits = kind == EmbeddingDeviceKind.Gpu ? new ResourceLimits { AllowGpu = false, AllowNpu = true } : new ResourceLimits { AllowNpu = false };
        Assert.Equal(0, executor.MaxConcurrentBatches);
        await HasAsync(pool, "two", "cpu");
        await UntilAsync(() => device.Freed == 1);
        // A limit is no loss: the device can come back, so a run without another device would wait.
        Assert.Equal(EmbeddingDeviceState.Active, pool.Devices[0].State);
        // A call that was too late for the change is computed by another device.
        AssertComputed(["red"], await EmbedAsync(executor, "red"));

        _budget.Limits = ResourceLimits.None;
        await HasAsync(pool, "one", "two", "cpu");
        AssertComputed(["red"], await EmbedAsync(On(pool, "one"), "red"), "one");
        Assert.Equal((2, 1), (device.Opened, other.Opened));
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task While_every_device_of_the_plan_is_forbidden_the_processor_stands_in()
    {
        var gpu = Device();
        await using var provider = Limited(gpu);
        await using var pool = await OpenAsync(provider, "gpu:0");
        await HasAsync(pool, "gpu:0");

        _budget.Limits = NoGpu;
        await HasAsync(pool, "cpu");
        AssertComputed(["red", "blue"], await EmbedAsync(pool.Executors[0], "red", "blue"), "cpu");
        var standIn = pool.Executors[0];

        _budget.Limits = ResourceLimits.None;
        await HasAsync(pool, "gpu:0");
        Assert.Equal(2, gpu.Opened);
        AssertComputed(["red"], await EmbedAsync(standIn, "red"), "gpu:0");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_device_that_is_forbidden_from_the_start_is_not_opened(bool planHasProcessor)
    {
        _budget.Limits = NoGpu;
        var gpu = Device();
        await using var provider = Limited(gpu, ExecutionProviders.Cpu);
        Assert.Null((await provider.ListPoolDevicesAsync(Ct))[0].Problem);
        await using var pool = await OpenAsync(provider, planHasProcessor ? ["gpu:0", "cpu"] : ["gpu:0"]);
        await HasAsync(pool, "cpu");
        Assert.Equal(0, gpu.Opened);
        _budget.Limits = ResourceLimits.None;
        await HasAsync(pool, planHasProcessor ? ["gpu:0", "cpu"] : ["gpu:0"]);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_device_that_comes_later_is_compared_with_the_first_one_too(bool inTheSamePool, bool mayDeviateAlone)
    {
        var bad = Device("bad:0");
        await using var provider = Provider(new OnnxEmbeddingOptions
        {
            Devices = [bad, ExecutionProviders.Cpu], Budget = _budget, PoolLimitCheck = TimeSpan.FromMilliseconds(5),
            ProbeVectors = mayDeviateAlone ? Probes : null, DeviceVectors = DeviceVectorPolicies.UseAndMarkBelow(0.99),
        });
        _budget.Limits = NoGpu;
        await using (var before = await OpenAsync(provider, "cpu", "bad:0"))
        {
            await HasAsync(before, "cpu");
            if (inTheSamePool)
            {
                _budget.Limits = ResourceLimits.None;
                await UntilAsync(() => bad.Freed == 1);
                await SettledAsync(before);
                AssertDevices(before, ("cpu", EmbeddingDeviceState.Active), ("bad:0", EmbeddingDeviceState.Inconsistent));
                return;
            }
        }
        // The processor was kept from the last run.
        _budget.Limits = ResourceLimits.None;
        await using var pool = await OpenAsync(provider, "cpu", "bad:0");
        await SettledAsync(pool);
        AssertDevices(pool, ("cpu", EmbeddingDeviceState.Active), ("bad:0", EmbeddingDeviceState.Inconsistent));
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task Kept_devices_a_limit_forbids_are_closed_by_the_next_pool()
    {
        var gpu = Device();
        await using var provider = Limited(gpu, ExecutionProviders.Cpu);
        await using (var before = await OpenAsync(provider, "gpu:0", "cpu"))
        {
            await HasAsync(before, "gpu:0", "cpu");
        }
        _budget.Limits = NoGpu;
        await using var pool = await OpenAsync(provider, "gpu:0", "cpu");
        await HasAsync(pool, "cpu");
        await UntilAsync(() => gpu.Freed == 1);
        Assert.Equal(1, gpu.Opened);
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task The_thread_limit_holds_for_all_devices_together()
    {
        await using var provider = Provider(new OnnxEmbeddingOptions
        {
            Devices = [Device(), Device("gpu:1")], BatchesPerDevice = 2, MaxBatchTokens = 32, Budget = _budget,
        });
        await using var pool = await OpenAsync(provider, "gpu:0", "gpu:1");
        await HasAsync(pool, "gpu:0", "gpu:1");
        _budget.Limits = new ResourceLimits { MaxThreads = 1 };
        var texts = Texts(200);
        Assert.All(
            await Task.WhenAll(pool.Executors.Concat(pool.Executors).Select(executor => EmbedAsync(executor, texts))), results => AssertComputed(texts, results));
        Assert.Equal(1, pool.Threads.Peak);
        Assert.True(pool.Threads.Entries >= 200);
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task Each_device_has_one_speed_sample_per_run()
    {
        var time = new ClockTime();
        _budget.Before = () =>
        {
            time.Advance(TimeSpan.FromSeconds(1));
            return Task.CompletedTask;
        };
        await using var provider = Provider(new OnnxEmbeddingOptions
        {
            Devices = [Device(), Device("gpu:1"), Device("gpu:2"), Device("gpu:3")], BatchesPerDevice = 1, Budget = _budget, SpeedSamples = Speeds, TimeProvider = time,
            // Only the events of this test move the clock, so the pool never looks again.
            PoolLimitCheck = TimeSpan.FromDays(1),
        });
        string[] texts = [.. Enumerable.Repeat("red", 10)];
        await using (var pool = await OpenAsync(provider, "gpu:0", "gpu:1", "gpu:2", "gpu:3"))
        {
            await HasAsync(pool, "gpu:0", "gpu:1", "gpu:2", "gpu:3");
            await EmbedAsync(On(pool, "gpu:0"), texts);
            // The time without a call is not the time of the device.
            time.Advance(TimeSpan.FromMinutes(1));
            await EmbedAsync(On(pool, "gpu:0"), [.. texts, TestModel.FailingWord]);
            await EmbedAsync(On(pool, "gpu:1"), texts);
            // Too few.
            await EmbedAsync(On(pool, "gpu:2"), texts[..7]);
            Assert.Empty(Speeds.Samples);
        }
        Assert.Equal(["gpu:0", "gpu:1"], Speeds.Samples.Select(sample => sample.DeviceId));
        Assert.Equal((TestModel.Id, 1, 20, TimeSpan.FromSeconds(2)), (Speeds.Samples[0].ModelId, Speeds.Samples[0].Threads, Speeds.Samples[0].Chunks, Speeds.Samples[0].Duration));
        Assert.Equal((10, TimeSpan.FromSeconds(1)), (Speeds.Samples[1].Chunks, Speeds.Samples[1].Duration));
        // The next run starts at zero.
        Speeds.Samples.Clear();
        await using (await OpenAsync(provider, "gpu:0", "gpu:1", "gpu:2", "gpu:3"))
        {
        }
        Assert.Empty(Speeds.Samples);
    }

    [Theory]
    [InlineData("paused")]
    [InlineData("lost")]
    [InlineData("cancelled")]
    [InlineData("store")]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_run_that_says_nothing_about_the_speed_gives_no_sample(string why)
    {
        var gpu = Device();
        await using var provider = Provider(new OnnxEmbeddingOptions { Devices = [gpu], Budget = _budget, SpeedSamples = Speeds, PoolLimitCheck = TimeSpan.FromMinutes(1) });
        string[] texts = [.. Enumerable.Repeat("red", 10)];
        await using (var pool = await OpenAsync(provider, "gpu:0"))
        {
            switch (why)
            {
                case "paused":
                    var pause = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    var asked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    _budget.Before = () =>
                    {
                        asked.TrySetResult();
                        return pause.Task;
                    };
                    var call = EmbedAsync(pool.Executors[0], texts);
                    await asked.Task.WaitAsync(Limit, Ct);
                    // The answer of the budget is seen as a pause before it completes.
                    await Task.Delay(50, Ct);
                    Assert.False(call.IsCompleted);
                    pause.SetResult();
                    AssertComputed(texts, await call, "gpu:0");
                    break;
                case "lost":
                    await EmbedAsync(pool.Executors[0], texts);
                    gpu.Broken = true;
                    await LostAsync(() => EmbedAsync(pool.Executors[0], texts));
                    break;
                case "cancelled":
                    using (var cancel = new CancellationTokenSource())
                    {
                        _budget.Before = () => cancel.CancelAsync();
                        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pool.Executors[0].EmbedPassagesAsync(texts, cancel.Token).AsTask());
                    }
                    break;
                default:
                    Speeds.Fails = true;
                    await EmbedAsync(pool.Executors[0], texts);
                    break;
            }
        }
        Assert.Equal(why == "store" ? 1 : 0, Speeds.Samples.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_pool_stores_the_same_passages_as_one_device(bool losesOne)
    {
        var words = Texts(300).Select((text, i) => $"{text} {(i % 2 == 0 ? "red" : "blue")}").Distinct().ToArray();
        var expected = await OpenStoreAsync("one");
        var actual = await OpenStoreAsync("pool");
        await WriteAsync(expected, Doc("a", [.. words, TestModel.FailingWord]));
        await WriteAsync(actual, Doc("a", [.. words, TestModel.FailingWord]));
        await using (var alone = Provider(ExecutionProviders.Cpu))
        {
            await new CollectionEmbedder(expected, alone).RunAsync(CollectionA, cancellationToken: Ct);
        }
        var gpu = Device();
        if (losesOne)
        {
            var asked = 0;
            _budget.Before = () =>
            {
                if (Interlocked.Increment(ref asked) == 3)
                {
                    gpu.Broken = true;
                }
                return Task.CompletedTask;
            };
        }
        // The stand-in reads its rows from memory of the test, so with a loss only one inference at a time may run on it.
        await using var provider = Provider(new OnnxEmbeddingOptions
        {
            Devices = [gpu, Device("gpu:1"), ExecutionProviders.Cpu], MaxBatchTokens = 128, Budget = _budget, SpeedSamples = Speeds,
        });

        var run = await new CollectionEmbedder(actual, provider, new CollectionEmbedderOptions { Scheduler = EmbeddingSchedulers.AllDevices })
            .RunAsync(CollectionA, cancellationToken: Ct).WaitAsync(Limit, Ct);

        Assert.Equal((words.Length, 1L), (run.Embedded, run.Failed));
        Assert.Equal(words.Length, run.Devices.Sum(device => device.Passages));
        // The run can end before the last device is open.
        Assert.Equal(new[] { "gpu:0", "gpu:1", "cpu" }.Take(run.Devices.Count), run.Devices.Select(device => device.DeviceId));
        var (one, pool) = (await VectorsAsync(expected, provider), await VectorsAsync(actual, provider));
        Assert.Equal(words.Length, pool.Count);
        Assert.Equal(one.Keys.Order(), pool.Keys.Order());
        Assert.All(one, pair => Assert.All(pair.Value.Zip(pool[pair.Key]), values => Assert.Equal(values.First, values.Second, tolerance: 1e-5f)));

        // A second run finds only the text that fails.
        var again = await new CollectionEmbedder(actual, provider, new CollectionEmbedderOptions { Scheduler = EmbeddingSchedulers.AllDevices })
            .RunAsync(CollectionA, cancellationToken: Ct);
        Assert.Equal((0L, 1L), (again.Embedded, again.Failed));
    }

    private static async Task<Dictionary<long, float[]>> VectorsAsync(IndexStoreBase store, OnnxEmbeddingProvider provider)
    {
        var vectors = new Dictionary<long, float[]>();
        long? cursor = null;
        do
        {
            var page = await store.ReadVectorsAsync(CollectionA, provider.Space.Id, cursor, 100, Ct);
            foreach (var item in page.Items)
            {
                vectors.Add(item.ChunkId, item.Vector.ToArray());
            }
            cursor = page.NextCursor;
        }
        while (cursor is not null);
        return vectors;
    }

    /// <summary>A clock only the test moves. Its timers never fire.</summary>
    private sealed class ClockTime : TimeProvider
    {
        private long _now;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => Interlocked.Read(ref _now);

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
            System.CreateTimer(callback, state, dueTime, period);

        public void Advance(TimeSpan time) => Interlocked.Add(ref _now, time.Ticks);
    }
}
