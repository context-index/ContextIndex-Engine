// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Events;
using ContextIndex.Engine.Hardware;
using ContextIndex.Engine.Searching;
using ContextIndex.Engine.Storage;
using ContextIndex.Engine.Testing;
using Microsoft.ML.OnnxRuntime;

namespace ContextIndex.Engine.Embeddings.Onnx.Tests;

/// <summary>
/// A device that stops working after the model was loaded: its texts fail, no other device takes over by itself, and the provider says which
/// device was lost. The devices are stand-ins on the processor.
/// </summary>
public sealed class DeviceLossTests : StoreTestBase<InMemoryStoreFactory>, IAsyncDisposable
{
    private readonly TestModel _files = new(TestGraph.Switchable);
    private readonly SwitchDevice _gpu = new();

    public new async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        _gpu.Dispose();
        _files.Dispose();
    }

    private OnnxEmbeddingProvider Provider(OnnxEmbeddingOptions options) => new(TestModel.Definition, _files.Source, options);

    private static async Task<IReadOnlyList<EmbeddingResult>> PassagesAsync(OnnxEmbeddingProvider provider, params string[] texts) =>
        await provider.EmbedAsync(texts, EmbeddingPurpose.Passage, Ct);

    private static string[] Texts(int count) => [.. Enumerable.Range(0, count).Select(i => i % 2 == 0 ? "red green blue" : "blue blue red")];

    private static void AssertComputed(string text, EmbeddingResult result)
    {
        Assert.Null(result.Error);
        Assert.All(TestModel.Expected(text).Zip(result.Vector.ToArray()), pair => Assert.Equal(pair.First, pair.Second, tolerance: 1e-5f));
    }

    private static void AssertFailed(EmbeddingResult result, string device = "gpu:0")
    {
        Assert.Equal(EngineMessageCodes.EmbeddingTextFailed, result.Error?.Code);
        Assert.Equal(nameof(OnnxRuntimeException), result.Error!.Args["Error"]);
        Assert.Equal(device, result.DeviceId);
        Assert.True(result.Vector.IsEmpty);
    }

    private static void AssertDevice(OnnxEmbeddingProvider provider, EmbeddingDeviceState state, string device = "gpu:0") =>
        AssertStatus(Assert.Single(provider.Devices), state, device);

    private static void AssertStatus(EmbeddingDeviceStatus status, EmbeddingDeviceState state, string device)
    {
        Assert.Equal(device, status.DeviceId);
        Assert.Equal(state, status.State);
        Assert.Equal(state == EmbeddingDeviceState.Lost ? EngineMessageCodes.EmbeddingDeviceLost : null, status.Error);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task The_call_ends_at_the_first_failing_batch_and_no_other_device_takes_over(int lostBeforeBatch)
    {
        var events = new RecordingEventSink();
        // Three batches of four texts, one after the other.
        await using var provider = Provider(new OnnxEmbeddingOptions
        {
            Devices = [_gpu, ExecutionProviders.Cpu], MaxBatchTokens = 64, Events = events,
            Budget = new StepBudget(step =>
            {
                _gpu.Broken = step >= lostBeforeBatch;
                return Task.CompletedTask;
            }),
        });
        var texts = Texts(12);

        var results = await PassagesAsync(provider, texts);

        var finished = (lostBeforeBatch - 1) * 4;
        Assert.All(texts.Zip(results).Take(finished), pair => AssertComputed(pair.First, pair.Second));
        // The batch that failed: each of its own texts was tried alone and failed again.
        Assert.All(results.Skip(finished).Take(4), result => AssertFailed(result));
        // With the default EmbeddingDeviceLoss.Fail the call ends there: the texts of the batches after it are never tried.
        Assert.All(results.Skip(finished + 4), result =>
        {
            Assert.Equal(EngineMessageCodes.EmbeddingDeviceLost, result.Error?.Code);
            Assert.Equal("gpu:0", result.DeviceId);
        });
        AssertDevice(provider, EmbeddingDeviceState.Lost);
        // The one batch that failed: itself, its four texts alone, and the probe text.
        var inferences = lostBeforeBatch - 1 + 6;
        Assert.Equal(inferences, provider.Memory.Entries);

        // The next calls fail too, also a query. The model stays loaded, on this device only.
        AssertFailed((await provider.EmbedAsync(["red"], EmbeddingPurpose.Query, Ct))[0]);
        Assert.Equal(inferences + 1, provider.Memory.Entries);
        Assert.True(provider.IsLoaded);
        Assert.Equal(1, _gpu.Opened);
        Assert.Equal(1, Assert.IsType<ModelLoadMeasured>(Assert.Single(events.Events)).Devices);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_text_the_model_cannot_process_does_not_make_the_device_lost(bool batches)
    {
        using var gpu = new SwitchDevice(batches: batches);
        await using var provider = Provider(new OnnxEmbeddingOptions { Devices = [gpu] });

        var results = await PassagesAsync(provider, "red", TestModel.FailingWord, "blue", TestModel.NanWord);

        AssertComputed("red", results[0]);
        AssertFailed(results[1]);
        AssertComputed("blue", results[2]);
        Assert.Equal("VectorNotUsable", results[3].Error!.Args["Error"]);
        AssertDevice(provider, EmbeddingDeviceState.Active);
        // The texts (with batches also the batch that failed) and one probe text, for the one inference that failed alone.
        Assert.Equal(batches ? 6 : 5, provider.Memory.Entries);
        // With batches, the whole batch failed first and every text of it was then tried alone: the two that got a vector this way say so,
        // the two that still have an error do not, whatever caused it.
        Assert.Equal(batches, results[0].RecoveredFromBatchFailure);
        Assert.False(results[1].RecoveredFromBatchFailure);
        Assert.Equal(batches, results[2].RecoveredFromBatchFailure);
        Assert.False(results[3].RecoveredFromBatchFailure);

        // Alone in its call: no other text can show afterwards that the device works.
        AssertFailed((await PassagesAsync(provider, TestModel.FailingWord))[0]);
        AssertDevice(provider, EmbeddingDeviceState.Active);
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task The_processor_is_never_lost_and_runs_no_probe_text()
    {
        using var processor = new SwitchDevice("cpu", batches: false);
        await using var provider = Provider(new OnnxEmbeddingOptions { Devices = [processor] });
        await provider.LoadAsync(Ct);
        processor.Broken = true;

        Assert.All(await PassagesAsync(provider, Texts(5)), result => AssertFailed(result, "cpu"));
        AssertDevice(provider, EmbeddingDeviceState.Active, "cpu");
        Assert.Equal(5, provider.Memory.Entries);
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_lost_device_that_computes_again_is_active_again()
    {
        await using var provider = Provider(new OnnxEmbeddingOptions { Devices = [_gpu] });
        await provider.LoadAsync(Ct);
        _gpu.Broken = true;
        AssertFailed((await PassagesAsync(provider, "red"))[0]);
        AssertDevice(provider, EmbeddingDeviceState.Lost);
        // Q2b: more to go on than EmbeddingDeviceLost alone, without a path.
        Assert.NotNull(provider.Devices[0].SanitizedMessage);

        _gpu.Broken = false;
        // A text that fails says nothing new about a lost device; one that works does.
        AssertFailed((await PassagesAsync(provider, TestModel.FailingWord))[0]);
        AssertDevice(provider, EmbeddingDeviceState.Lost);
        AssertComputed("red", (await PassagesAsync(provider, "red"))[0]);
        AssertDevice(provider, EmbeddingDeviceState.Active);
        Assert.Null(provider.Devices[0].SanitizedMessage);
        Assert.Equal(1, _gpu.Opened);

        _gpu.Broken = true;
        AssertFailed((await PassagesAsync(provider, "red"))[0]);
        AssertDevice(provider, EmbeddingDeviceState.Lost);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task Two_calls_at_once_lose_the_device_together_and_both_end(bool concurrent)
    {
        using var gpu = new SwitchDevice(concurrent: concurrent);
        var allWait = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var provider = Provider(new OnnxEmbeddingOptions
        {
            Devices = [gpu, ExecutionProviders.Cpu], BatchesPerDevice = 2, MaxBatchTokens = 32,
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

        var calls = await Task.WhenAll(PassagesAsync(provider, Texts(20)), PassagesAsync(provider, Texts(20))).WaitAsync(TimeSpan.FromSeconds(30), Ct);

        var results = calls.SelectMany(call => call).ToArray();
        Assert.All(results, result => Assert.Equal("gpu:0", result.DeviceId));
        Assert.All(results, result => Assert.NotNull(result.Error));
        // The batch each call was already retrying text by text fails with EmbeddingTextFailed; with the default EmbeddingDeviceLoss.Fail the
        // rest of each call ends at once with EmbeddingDeviceLost, without ever being tried.
        Assert.Contains(results, result => result.Error!.Code == EngineMessageCodes.EmbeddingTextFailed);
        Assert.Contains(results, result => result.Error!.Code == EngineMessageCodes.EmbeddingDeviceLost);
        AssertDevice(provider, EmbeddingDeviceState.Lost);
        Assert.Equal(concurrent ? 1 : 2, gpu.Opened);
        // Every slot is free again, and any of them can find out that the device works.
        gpu.Broken = false;
        Assert.All(await PassagesAsync(provider, Texts(20)), result => Assert.Null(result.Error));
        AssertDevice(provider, EmbeddingDeviceState.Active);
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task With_several_devices_and_Fail_the_whole_call_still_ends_at_the_first_error()
    {
        await using var provider = Provider(new OnnxEmbeddingOptions
        {
            DeviceUse = EmbeddingDeviceUse.All, Devices = [ExecutionProviders.Cpu, _gpu], Parallelism = 1, MaxBatchTokens = 16,
        });
        await provider.LoadAsync(Ct);
        _gpu.Broken = true;
        var texts = Texts(40);

        var results = await PassagesAsync(provider, texts);

        // Gpu never delivers a vector. Cpu may still finish some texts it had already started before the call ended, with no error and no
        // other DeviceId; every other result is an error, named by the device that ended the call (gpu:0): gpu's own failed text, or one
        // cpu had not started yet when the call ended. With only two devices and Parallelism 1, cpu may race through every remaining text
        // before gpu's own loss is found and the call ends; that is not a bug, so no text is required to end up the second way.
        Assert.All(results, result => Assert.Equal(result.DeviceId == "cpu", result.Error is null));
        Assert.Contains(results, result => result.Error?.Code == EngineMessageCodes.EmbeddingTextFailed);
        Assert.All(
            results.Where(result => result.Error is not null && result.Error.Code != EngineMessageCodes.EmbeddingTextFailed),
            result => Assert.Equal(EngineMessageCodes.EmbeddingDeviceLost, result.Error!.Code));
        Assert.Equal(2, provider.Devices.Count);
        AssertStatus(provider.Devices[0], EmbeddingDeviceState.Active, "cpu");
        AssertStatus(provider.Devices[1], EmbeddingDeviceState.Lost, "gpu:0");
        // What the load found stays.
        Assert.NotNull(provider.Devices[1].MinCosine);
    }


    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task The_next_load_begins_with_the_first_device_as_before()
    {
        var time = new ManualTime();
        await using var provider = Provider(new OnnxEmbeddingOptions
        {
            Devices = [_gpu, ExecutionProviders.Cpu], UnloadAfter = TimeSpan.FromMinutes(5), TimeProvider = time,
        });
        await provider.LoadAsync(Ct);
        _gpu.Broken = true;
        AssertFailed((await PassagesAsync(provider, "red"))[0]);

        // The list of devices names the processor as the fallback of a load, and this is a load.
        time.Advance(TimeSpan.FromMinutes(5));
        AssertComputed("red", (await PassagesAsync(provider, "red"))[0]);
        Assert.Equal([EmbeddingDeviceState.Failed, EmbeddingDeviceState.Active], provider.Devices.Select(device => device.State));

        _gpu.Broken = false;
        Assert.True(provider.Unload());
        AssertComputed("red", (await PassagesAsync(provider, "red"))[0]);
        AssertDevice(provider, EmbeddingDeviceState.Active);
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_loss_in_a_call_on_replaced_devices_is_not_shown_for_the_new_ones()
    {
        var waits = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var goOn = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var provider = Provider(new OnnxEmbeddingOptions
        {
            Devices = [_gpu],
            Budget = new StepBudget(_ =>
            {
                waits.TrySetResult();
                return goOn.Task;
            }),
        });
        var old = PassagesAsync(provider, "red", "blue");
        await waits.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        // The same id again: only the load tells the two apart.
        using var next = new SwitchDevice();
        provider.ChangeDevices([next]);
        await provider.LoadAsync(Ct);
        _gpu.Broken = true;
        goOn.SetResult();

        Assert.All(await old, result => AssertFailed(result));
        AssertDevice(provider, EmbeddingDeviceState.Active);
        AssertComputed("red", (await PassagesAsync(provider, "red"))[0]);
        // The provider is disposed before its device.
        await provider.DisposeAsync();
    }

    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task Passages_of_a_lost_device_stay_pending_until_the_application_changes_the_devices()
    {
        var store = await OpenStoreAsync();
        await WriteAsync(store, Doc("red", "red red"), Doc("green", "green green"));
        await using var provider = Provider(new OnnxEmbeddingOptions { Devices = [_gpu], ProbeVectors = new StoreProbeVectors(store) });
        await provider.LoadAsync(Ct);
        _gpu.Broken = true;

        var lost = await new CollectionEmbedder(store, provider).RunAsync(CollectionA, cancellationToken: Ct);
        Assert.Equal((0L, 2L), (lost.Embedded, lost.Failed));
        AssertDevice(provider, EmbeddingDeviceState.Lost);

        provider.ChangeDevices([ExecutionProviders.Cpu]);
        var repaired = await new CollectionEmbedder(store, provider).RunAsync(CollectionA, cancellationToken: Ct);
        Assert.Equal((2L, 0L), (repaired.Embedded, repaired.Failed));
        // The replacement was compared with the vectors the lost device had stored.
        Assert.Equal(DeviceVectorDecision.Use, Assert.Single(provider.Devices).Decision);
        using var searcher = new HybridSearcher(store, new HybridSearchOptions { EmbedderFor = _ => provider.ToQueryEmbedder() });
        var found = await searcher.SearchAsync(new SearchQuery("green", [CollectionA], SearchMode.Semantic), Ct);
        Assert.Equal("green", found.Hits[0].Citation.Passage.DocumentKey);
    }

    /// <summary>The id format of an application is not read or replaced, neither when its card is lost nor when the devices change.</summary>
    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task A_lost_card_keeps_the_id_of_the_application_and_is_picked_again_after_a_change()
    {
        const string HostId = "Card #7 | bus 3";
        const string DeviceId = "directml:" + HostId;
        var picks = 0;
        var card = GpuIdentity.WithIds([new DetectedGpu(new GpuAdapter("", "GPU") { VendorId = 0x10DE, DeviceId = 0x2B85 }, 0)]);
        var mine = ExecutionProviders.DirectMlAdapter(
            HostId, adapters =>
            {
                picks++;
                return adapters[0];
            }, () => card, (options, _) => _gpu.Connect(options));
        await using var provider = Provider(new OnnxEmbeddingOptions { Devices = [mine] });
        await provider.LoadAsync(Ct);
        _gpu.Broken = true;
        AssertFailed((await PassagesAsync(provider, "red"))[0], DeviceId);
        AssertDevice(provider, EmbeddingDeviceState.Lost, DeviceId);
        Assert.Equal(1, picks);

        _gpu.Broken = false;
        provider.ChangeDevices([mine]);
        var result = (await PassagesAsync(provider, "red"))[0];
        AssertComputed("red", result);
        Assert.Equal(DeviceId, result.DeviceId);
        AssertDevice(provider, EmbeddingDeviceState.Active, DeviceId);
        Assert.Equal(2, picks);
    }

    [Fact]
    public void The_code_has_a_text() =>
        Assert.Equal(
            "EmbeddingDeviceLost: The device that computes the vectors stopped working.", new EngineMessage(EngineMessageCodes.EmbeddingDeviceLost).ToString());
}
