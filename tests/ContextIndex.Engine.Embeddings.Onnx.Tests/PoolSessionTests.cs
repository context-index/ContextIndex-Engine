// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Resources;
using ContextIndex.Engine.Testing;

namespace ContextIndex.Engine.Embeddings.Onnx.Tests;

/// <summary>
/// How long the sessions of a pool live: each device has one session for the pool and the provider together, it is freed once, a lost device frees
/// it at once, and the devices of a finished run wait for the next one.
/// </summary>
public sealed class PoolSessionTests : PoolTestBase
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task The_provider_and_a_pool_share_the_session_of_a_device(bool providerFirst)
    {
        var gpu = Device();
        await using var provider = Provider(gpu, ExecutionProviders.Cpu);
        if (providerFirst)
        {
            await provider.LoadAsync(Ct);
        }
        var pool = await OpenAsync(provider, "gpu:0", "cpu");
        AssertComputed(["red"], [await QueryAsync(provider, "red")], "gpu:0");
        await SettledAsync(pool);
        Assert.Equal((1, 0), (gpu.Opened, gpu.Freed));

        // Neither of the two takes it away from the other one.
        Assert.True(provider.Unload());
        AssertComputed(["blue"], await EmbedAsync(On(pool, "gpu:0"), "blue"), "gpu:0");
        Assert.Equal(0, gpu.Freed);
        // The next load belongs to the time after the unload, so it opens the device anew.
        AssertComputed(["red"], [await QueryAsync(provider, "red")], "gpu:0");
        Assert.Equal((2, 0), (gpu.Opened, gpu.Freed));

        await pool.DisposeAsync();
        Assert.Equal(1, gpu.Freed);
        AssertComputed(["red"], [await QueryAsync(provider, "red")], "gpu:0");
        provider.Unload();
        Assert.Equal((2, 2), (gpu.Opened, gpu.Freed));
        Assert.Equal(Loads().Count(e => e == "Loaded"), Loads().Count(e => e != "Loaded"));
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_session_that_runs_one_inference_at_a_time_does_so_for_all_its_users()
    {
        var gpu = Device(concurrent: false);
        await using (var provider = Provider(new OnnxEmbeddingOptions { Devices = [gpu], BatchesPerDevice = 1, MaxBatchTokens = 32 }))
        {
            await provider.LoadAsync(Ct);
            await using var pool = await OpenAsync(provider, "gpu:0");
            Assert.Equal(1, gpu.Opened);
            var texts = Texts(200);
            var calls = await Task.WhenAll(
                EmbedAsync(pool.Executors[0], texts), EmbedAsync(pool.Executors[0], texts),
                Task.Run(async () => await provider.EmbedAsync(texts, EmbeddingPurpose.Query, Ct), Ct), Task.Run(async () => await provider.EmbedAsync(texts, EmbeddingPurpose.Passage, Ct), Ct));
            Assert.All(calls, results => AssertComputed(texts, results, "gpu:0"));
        }
        Assert.All(gpu.Runs, runs => Assert.False(ProfiledDevice.Overlaps(runs)));
        Assert.True(Assert.Single(gpu.Runs).Count > 100);
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task Every_slot_of_a_device_without_parallel_inferences_has_a_session_and_all_are_freed()
    {
        var gpu = Device(concurrent: false);
        await using var provider = Provider(new OnnxEmbeddingOptions { Devices = [gpu], BatchesPerDevice = 3 });
        await provider.LoadAsync(Ct);
        var pool = await OpenAsync(provider, "gpu:0");
        Assert.Equal((3, 4), (gpu.Opened, pool.Executors[0].MaxConcurrentBatches));
        await pool.DisposeAsync();
        Assert.Equal(0, gpu.Freed);
        provider.Unload();
        Assert.Equal((3, 3), (gpu.Opened, gpu.Freed));
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_shared_session_that_does_not_compute_any_more_is_replaced()
    {
        var gpu = Device();
        await using var provider = Provider(gpu);
        await provider.LoadAsync(Ct);
        // The driver was reset: the open session is of no use, and a new one works.
        gpu.Broken = true;
        gpu.Opening = () => gpu.Broken = false;

        await using var pool = await OpenAsync(provider, "gpu:0");

        Assert.Equal(2, gpu.Opened);
        AssertComputed(["red"], await EmbedAsync(pool.Executors[0], "red"), "gpu:0");
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task The_devices_of_a_run_wait_for_the_next_one()
    {
        var (gpu, other) = (Device(), Device("gpu:1"));
        await using var provider = Provider(gpu, other, ExecutionProviders.Cpu);
        for (var run = 0; run < 3; run++)
        {
            await using var pool = await OpenAsync(provider, "gpu:0", "gpu:1", "cpu");
            await HasAsync(pool, "gpu:0", "gpu:1", "cpu");
            AssertComputed(["red"], await EmbedAsync(On(pool, "gpu:1"), "red"), "gpu:1");
        }
        Assert.True(provider.IsLoaded);
        Assert.Equal((1, 1), (gpu.Opened, other.Opened));
        Assert.Equal(["Loaded"], Loads());

        // One the next plan does not name is closed.
        await using (var pool = await OpenAsync(provider, "gpu:0"))
        {
            await SettledAsync(pool);
            Assert.Equal((0, 1), (gpu.Freed, other.Freed));
        }
        Assert.True(provider.Unload());
        Assert.Equal((1, 1), (gpu.Freed, other.Freed));
        Assert.False(provider.IsLoaded);
        Assert.False(provider.Unload());
        Assert.Equal(["Loaded", "Requested"], Loads());
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_kept_device_is_opened_again_for_another_number_of_batches()
    {
        var gpu = Device();
        await using var provider = Provider(gpu);
        await using (await OpenAsync(provider, [new EmbeddingPoolDeviceUse("gpu:0") { ParallelBatches = 1 }]))
        {
        }
        await using var pool = await OpenAsync(provider, [new EmbeddingPoolDeviceUse("gpu:0") { ParallelBatches = 3 }]);
        Assert.Equal((4, 2, 1), (pool.Executors[0].MaxConcurrentBatches, gpu.Opened, gpu.Freed));
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task What_did_not_work_is_not_tried_again_before_an_unload()
    {
        var (gpu, bad) = (Device(), Device("bad:0"));
        await using var provider = Provider(gpu, bad, ExecutionProviders.Cpu);
        for (var run = 0; run < 2; run++)
        {
            await using var pool = await OpenAsync(provider, "gpu:0", "bad:0", "cpu");
            await SettledAsync(pool);
            AssertDevices(pool, ("gpu:0", EmbeddingDeviceState.Active), ("bad:0", EmbeddingDeviceState.Inconsistent), ("cpu", EmbeddingDeviceState.Active));
        }
        Assert.Equal((1, 1), (gpu.Opened, bad.Opened));
        provider.Unload();
        await using (var pool = await OpenAsync(provider, "gpu:0", "bad:0", "cpu"))
        {
            await SettledAsync(pool);
        }
        Assert.Equal((2, 2), (gpu.Opened, bad.Opened));
    }

    [Theory]
    [InlineData("Unload")]
    [InlineData("ChangeDevices")]
    [InlineData("Dispose")]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task An_open_pool_goes_on_and_is_not_kept_after(string what)
    {
        var gpu = Device();
        await using var provider = Provider(gpu, ExecutionProviders.Cpu);
        var pool = await OpenAsync(provider, "gpu:0", "cpu");
        await SettledAsync(pool);
        switch (what)
        {
            case "Unload":
                Assert.True(provider.Unload());
                break;
            case "ChangeDevices":
                provider.ChangeDevices([gpu]);
                break;
            default:
                await provider.DisposeAsync();
                break;
        }
        Assert.Equal(0, gpu.Freed);
        Assert.Equal(2, pool.Executors.Count);
        AssertComputed(["red"], await EmbedAsync(On(pool, "gpu:0"), "red"), "gpu:0");

        await pool.DisposeAsync();

        Assert.Equal((1, 1), (gpu.Opened, gpu.Freed));
        Assert.False(provider.IsLoaded);
        Assert.Equal(["Loaded", what == "Dispose" ? "Disposed" : "Requested"], Loads());
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task Kept_devices_leave_after_the_idle_time_and_an_open_pool_is_not_idle()
    {
        var time = new ManualTime();
        var gpu = Device();
        await using var provider = Provider(new OnnxEmbeddingOptions { Devices = [gpu], UnloadAfter = TimeSpan.FromMinutes(5), TimeProvider = time });
        await provider.LoadAsync(Ct);
        var pool = await OpenAsync(provider, "gpu:0");
        await SettledAsync(pool);
        time.Advance(TimeSpan.FromMinutes(20));
        Assert.True(provider.IsLoaded);
        AssertComputed(["red"], await EmbedAsync(pool.Executors[0], "red"), "gpu:0");

        await pool.DisposeAsync();
        time.Advance(TimeSpan.FromMinutes(4));
        Assert.Equal((true, 0), (provider.IsLoaded, gpu.Freed));
        time.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal((false, 1), (provider.IsLoaded, gpu.Freed));
        Assert.Equal(["Loaded", "Loaded", "Idle", "Idle"], Loads());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_kept_device_that_died_meanwhile_is_opened_again(bool worksAgain)
    {
        var gpu = Device();
        await using var provider = Provider(gpu, ExecutionProviders.Cpu);
        await using (var before = await OpenAsync(provider, "gpu:0", "cpu"))
        {
            await SettledAsync(before);
        }
        gpu.Broken = true;
        gpu.Opening = worksAgain ? () => gpu.Broken = false : null;

        await using var pool = await OpenAsync(provider, "gpu:0", "cpu");
        await SettledAsync(pool);

        Assert.Equal(worksAgain ? ["cpu", "gpu:0"] : ["cpu"], pool.Executors.Select(executor => executor.DeviceId).Order());
        Assert.Equal((2, worksAgain ? 1 : 2), (gpu.Opened, gpu.Freed));
        Assert.Equal(worksAgain ? EmbeddingDeviceState.Active : EmbeddingDeviceState.Failed, pool.Devices[0].State);
    }

    [Theory]
    [InlineData(EmbeddingDeviceLoss.Fail)]
    [InlineData(EmbeddingDeviceLoss.UseNextDevice)]
    [InlineData(EmbeddingDeviceLoss.UseCpuAtOnce)]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_lost_device_leaves_the_pool_and_frees_its_session(EmbeddingDeviceLoss loss)
    {
        var gpu = Device();
        await using var provider = Provider(new OnnxEmbeddingOptions { Devices = [gpu, ExecutionProviders.Cpu], DeviceLoss = loss });
        await provider.LoadAsync(Ct);
        var pool = await OpenAsync(provider, "gpu:0", "cpu");
        await SettledAsync(pool);
        var lost = On(pool, "gpu:0");
        gpu.Broken = true;

        await LostAsync(() => EmbedAsync(lost, Texts(20)));

        Assert.Equal("cpu", Assert.Single(pool.Executors).DeviceId);
        AssertDevices(pool, ("gpu:0", EmbeddingDeviceState.Lost), ("cpu", EmbeddingDeviceState.Active));
        Assert.Equal(EngineMessageCodes.EmbeddingDeviceLost, pool.Devices[0].Error);
        Assert.False(await pool.WaitForChangeAsync(Ct));
        // The provider had the same session and has given it up too.
        Assert.Equal((1, 1), (gpu.Opened, gpu.Freed));
        Assert.Equal(EmbeddingDeviceState.Lost, provider.Devices[0].State);
        Assert.Equal(["Loaded", "Loaded", "DeviceLost"], Loads());
        await LostAsync(() => EmbedAsync(lost, "red"));
        AssertComputed(["red"], await EmbedAsync(pool.Executors[0], "red"), "cpu");
        await pool.DisposeAsync();
        Assert.Equal(["Loaded", "Loaded", "DeviceLost", "DeviceLost"], Loads());

        // The option decides whether it is tried again.
        gpu.Broken = false;
        var triesAgain = loss == EmbeddingDeviceLoss.Fail;
        Assert.Equal(!triesAgain, (await provider.ListPoolDevicesAsync(Ct))[0].Problem?.Code == EngineMessageCodes.EmbeddingDeviceLost);
        await using (var next = await OpenAsync(provider, "gpu:0", "cpu"))
        {
            await SettledAsync(next);
            Assert.Equal(triesAgain ? ["cpu", "gpu:0"] : ["cpu"], next.Executors.Select(executor => executor.DeviceId).Order());
        }
        AssertComputed(["red"], [await QueryAsync(provider, "red")], triesAgain ? "gpu:0" : "cpu");
        Assert.Equal(triesAgain ? 2 : 1, gpu.Opened);
        provider.Unload();
        Assert.Equal(gpu.Opened, gpu.Freed);
        Assert.Null((await provider.ListPoolDevicesAsync(Ct))[0].Problem);
    }

    /// <summary>Q9: the pool path used to call <c>DeviceChoice.Lose</c> only for <see cref="EmbeddingDeviceLoss.UseNextDevice"/>, never for
    /// <see cref="EmbeddingDeviceLoss.UseCpuAtOnce"/>, so a pool kept retrying a GPU known to be lost, and <see cref="EmbeddingPoolDevice.Problem"/>
    /// never said so, unlike a provider that is not a pool.</summary>
    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task With_UseCpuAtOnce_a_lost_device_in_a_pool_leaves_every_GPU_out_of_the_next_pool_too()
    {
        var gpu = Device("gpu:0");
        var other = Device("gpu:1");
        await using var provider = Provider(
            new OnnxEmbeddingOptions { Devices = [gpu, other, ExecutionProviders.Cpu], DeviceLoss = EmbeddingDeviceLoss.UseCpuAtOnce });
        var pool = await OpenAsync(provider, "gpu:0", "gpu:1", "cpu");
        await SettledAsync(pool);
        var lost = On(pool, "gpu:0");
        gpu.Broken = true;

        await LostAsync(() => EmbedAsync(lost, Texts(20)));
        await pool.DisposeAsync();

        gpu.Broken = false;
        var devices = (await provider.ListPoolDevicesAsync(Ct)).ToDictionary(device => device.DeviceId, StringComparer.Ordinal);
        Assert.Equal(EngineMessageCodes.EmbeddingDeviceLost, devices["gpu:0"].Problem?.Code);
        Assert.Equal(EngineMessageCodes.EmbeddingDeviceLost, devices["gpu:1"].Problem?.Code);
        Assert.Null(devices["cpu"].Problem);

        var openedBefore = other.Opened;
        await using (var next = await OpenAsync(provider, "gpu:0", "gpu:1", "cpu"))
        {
            await SettledAsync(next);
            Assert.Equal(["cpu"], next.Executors.Select(executor => executor.DeviceId));
        }
        Assert.Equal(openedBefore, other.Opened);
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_pool_with_only_a_lost_device_says_so()
    {
        var gpu = Device();
        await using var provider = Provider(new OnnxEmbeddingOptions { Devices = [gpu], DeviceLoss = EmbeddingDeviceLoss.UseNextDevice });
        await using (var pool = await OpenAsync(provider, "gpu:0"))
        {
            gpu.Broken = true;
            await LostAsync(() => EmbedAsync(pool.Executors[0], "red"));
            Assert.Empty(pool.Executors);
            Assert.False(await pool.WaitForChangeAsync(Ct));
        }
        await LostAsync(() => OpenAsync(provider, "gpu:0"));
        Assert.Equal((1, 1), (gpu.Opened, gpu.Freed));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(20)]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task Calls_on_a_device_that_is_lost_all_say_so_and_none_gives_a_text_an_error(int calls)
    {
        var gpu = Device();
        var budget = new SwitchBudget();
        await using var provider = Provider(new OnnxEmbeddingOptions { Devices = [gpu, ExecutionProviders.Cpu], BatchesPerDevice = 2, MaxBatchTokens = 64, Budget = budget });
        await using var pool = await OpenAsync(provider, "gpu:0");
        gpu.Broken = true;
        await Task.WhenAll(Enumerable.Range(0, calls).Select(_ => LostAsync(() => EmbedAsync(pool.Executors is [var first, ..] ? first : throw TestLost(), Texts(12)))));
        Assert.Equal((1, 1), (gpu.Opened, gpu.Freed));

        static EmbeddingException TestLost() => new(new EngineMessage(EngineMessageCodes.EmbeddingDeviceLost));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_device_that_is_lost_while_its_load_still_ends_is_not_opened_again(bool worksAgain)
    {
        var gpu = Device();
        var profiles = new HeldProfiles();
        await using var provider = Provider(new OnnxEmbeddingOptions { Devices = [gpu, ExecutionProviders.Cpu], HardwareProfiles = profiles });
        // The pool has the device and computes, and the load that opened it has yet to say for the last time what became of its devices.
        await using var pool = await OpenAsync(provider, "gpu:0");
        await profiles.Asked.Task.WaitAsync(Limit, Ct);
        gpu.Broken = true;
        await LostAsync(() => EmbedAsync(pool.Executors[0], "red"));
        Assert.Equal((1, 1), (gpu.Opened, gpu.Freed));

        // A second session would bring the device back into the pool, or fail at once and be freed too.
        gpu.Broken = !worksAgain;
        profiles.Go.SetResult();
        await SettledAsync(pool);

        Assert.Equal((1, 1), (gpu.Opened, gpu.Freed));
        Assert.Empty(pool.Executors);
        AssertDevices(pool, ("gpu:0", EmbeddingDeviceState.Lost));
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_device_that_is_lost_while_the_next_one_opens_is_not_opened_again()
    {
        using var wait = new ManualResetEventSlim();
        var (gpu, slow) = (Device(), Device("gpu:1"));
        slow.Opening = () => wait.Wait(Limit, Ct);
        await using var provider = Provider(gpu, slow, ExecutionProviders.Cpu);
        await using var pool = await OpenAsync(provider, "gpu:0", "gpu:1");
        gpu.Broken = true;
        await LostAsync(() => EmbedAsync(On(pool, "gpu:0"), "red"));

        gpu.Broken = false;
        wait.Set();
        await SettledAsync(pool);

        Assert.Equal("gpu:1", Assert.Single(pool.Executors).DeviceId);
        AssertDevices(pool, ("gpu:0", EmbeddingDeviceState.Lost), ("gpu:1", EmbeddingDeviceState.Active));
        Assert.Equal((1, 1), (gpu.Opened, gpu.Freed));
        Assert.Equal((1, 0), (slow.Opened, slow.Freed));
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task The_processor_is_never_lost()
    {
        var processor = Device("cpu", EmbeddingDeviceKind.Cpu, batches: false);
        await using var provider = Provider(processor);
        await using var pool = await OpenAsync(provider, "cpu");
        processor.Broken = true;
        Assert.All(await EmbedAsync(pool.Executors[0], "red", "blue"), result => Assert.Equal(EngineMessageCodes.EmbeddingTextFailed, result.Error?.Code));
        processor.Broken = false;
        AssertComputed(["red"], await EmbedAsync(Assert.Single(pool.Executors), "red"), "cpu");
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task Two_pools_at_once_share_their_devices()
    {
        var gpu = Device();
        await using var provider = Provider(gpu, ExecutionProviders.Cpu);
        var first = await OpenAsync(provider, "gpu:0", "cpu");
        await SettledAsync(first);
        var second = await OpenAsync(provider, "cpu", "gpu:0");
        await HasAsync(second, "cpu", "gpu:0");
        Assert.Equal(1, gpu.Opened);

        await first.DisposeAsync();
        AssertComputed(["red"], await EmbedAsync(On(second, "gpu:0"), "red"), "gpu:0");
        await second.DisposeAsync();
        await using (var third = await OpenAsync(provider, "gpu:0", "cpu"))
        {
            await HasAsync(third, "cpu", "gpu:0");
        }
        Assert.Equal((1, 0), (gpu.Opened, gpu.Freed));
        provider.Unload();
        Assert.Equal((1, 1), (gpu.Opened, gpu.Freed));
        Assert.Equal(Loads().Count(e => e == "Loaded"), Loads().Count(e => e != "Loaded"));
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_running_call_finishes_when_the_pool_ends()
    {
        var gpu = Device();
        var (started, go) = (new TaskCompletionSource(), new TaskCompletionSource());
        var budget = new SwitchBudget
        {
            Before = () =>
            {
                started.TrySetResult();
                return go.Task;
            },
        };
        await using var provider = Provider(new OnnxEmbeddingOptions { Devices = [gpu], Budget = budget });
        var pool = await OpenAsync(provider, "gpu:0");
        var executor = pool.Executors[0];
        var call = EmbedAsync(executor, "red", "blue");
        await started.Task.WaitAsync(Limit, Ct);
        provider.Unload();
        await pool.DisposeAsync();
        Assert.Equal(0, gpu.Freed);
        go.SetResult();
        AssertComputed(["red", "blue"], await call, "gpu:0");
        Assert.Equal(1, gpu.Freed);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => EmbedAsync(executor, "red"));
    }

    /// <summary>Holds the end of a load: it saves the profile after the pool got its devices.</summary>
    private sealed class HeldProfiles : IHardwareProfileStore
    {
        public TaskCompletionSource Asked { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Go { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async ValueTask SaveAsync(HardwareProfile profile, CancellationToken cancellationToken = default)
        {
            Asked.TrySetResult();
            await Go.Task.WaitAsync(Limit, cancellationToken);
        }

        public ValueTask<IReadOnlyList<HardwareProfile>> ReadAsync(CancellationToken cancellationToken = default) => new([]);
    }
}
