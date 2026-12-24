// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Chat.LlamaCpp.Tests;

/// <summary>Loading ahead of the first answer, and its progress.</summary>
public sealed class LoadProgressTests
{
    private readonly FakeBackend _backend = new() { HasGpu = true };
    private readonly Receiver _receiver = new();

    private LlamaCppModelOptions Options =>
        Model.Options with { LoadProgress = _receiver, GpuLayers = LlamaCppModelOptions.AllGpuLayers, GpuFallback = LlamaCppGpuFallback.Processor };

    [Fact]
    public async Task Every_load_reports_from_0_to_1_in_whole_percents()
    {
        _backend.Progress = [0, 0.001, 0.5, 0.5049, 0.51, 0.3, double.NaN, 1, 1];
        await using var model = await _backend.OpenAsync(Options);
        Assert.Empty(_receiver.Reports);
        await model.AskAsync();
        Assert.Equal([0, 0.5, 0.51, 1], _receiver.Reports.Select(report => report.Share));
        Assert.All(_receiver.Reports, report => Assert.Equal("gpu-1", report.Gpu?.Id));
        // In memory: nothing is loaded.
        await model.AskAsync();
        Assert.Equal(4, _receiver.Reports.Count);
    }

    [Fact]
    public async Task The_progress_begins_again_on_the_next_device()
    {
        _backend.Progress = [0.5];
        _backend.OnLoadOn = target =>
        {
            if (target.IsGpu)
            {
                throw new ChatFailureException(new EngineMessage(EngineMessageCodes.ChatModelOutOfMemory));
            }
        };
        await using var model = await _backend.OpenAsync(Options);
        await model.LoadAsync(Model.Ct);
        Assert.Equal([("gpu-1", 0), (null, 0), (null, 0.5), (null, 1)], _receiver.Reports.Select(report => (report.Gpu?.Id, report.Share)));
    }

    [Fact]
    public async Task A_receiver_that_fails_does_not_end_the_load()
    {
        _receiver.Fails = true;
        await using var model = await _backend.OpenAsync(Options);
        Assert.Equal("Hello world", (await model.AskAsync()).Text);
    }

    [Fact]
    public async Task A_model_can_be_loaded_before_the_first_answer()
    {
        var time = new ManualTime();
        await using var model = await _backend.OpenAsync(Options with { TimeProvider = time, IdleUnloadDelay = TimeSpan.FromMinutes(1) });
        await model.LoadAsync(Model.Ct);
        await model.LoadAsync(Model.Ct);
        Assert.True(model.Status is { IsLoaded: true, UsesGpu: true });
        await model.AskAsync();
        Assert.Equal(1, _backend.Loads);
        time.Advance(TimeSpan.FromMinutes(1));
        Assert.False(model.Status.IsLoaded);
    }

    [Fact]
    public async Task Loading_ahead_can_be_cancelled_and_ends_with_the_model()
    {
        using var cancellation = new CancellationTokenSource();
        _backend.OnLoad = token =>
        {
            cancellation.Cancel();
            token.ThrowIfCancellationRequested();
        };
        var model = await _backend.OpenAsync(Options);
        var failure = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => model.LoadAsync(cancellation.Token));
        Assert.Equal(cancellation.Token, failure.CancellationToken);

        var loading = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _backend.OnLoad = token =>
        {
            loading.SetResult();
            token.WaitHandle.WaitOne(TimeSpan.FromSeconds(30));
            token.ThrowIfCancellationRequested();
        };
        var load = model.LoadAsync(Model.Ct);
        await loading.Task;
        await model.DisposeAsync();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => load);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => model.LoadAsync(Model.Ct));
        Assert.Equal(0, _backend.LiveWeights);
    }

    private sealed class Receiver : IProgress<LlamaCppLoadProgress>
    {
        public List<LlamaCppLoadProgress> Reports { get; } = [];

        public bool Fails { get; set; }

        public void Report(LlamaCppLoadProgress value)
        {
            if (Fails)
            {
                throw new InvalidOperationException("The window is closed.");
            }
            Reports.Add(value);
        }
    }
}
