// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Chat.LlamaCpp.Tests;

/// <summary>When the weights are in memory.</summary>
public sealed class ResidencyTests
{
    private static readonly TimeSpan Minute = TimeSpan.FromMinutes(1);

    private readonly ManualTime _time = new();
    private readonly FakeBackend _backend = new();

    [Fact]
    public async Task The_weights_are_loaded_by_the_first_answer_and_shared()
    {
        _backend.OnLoad = _ => _time.Advance(TimeSpan.FromSeconds(3));
        await using var model = await _backend.OpenAsync(Model.Options with { TimeProvider = _time, MaxParallelGenerations = 4 });
        Assert.Equal(2, model.CountTokens("two words"));
        Assert.Equal((0, false), (_backend.Loads, model.Status.IsLoaded));
        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => model.AskAsync()));
        Assert.Equal((1, 1), (_backend.Loads, _backend.LiveWeights));
        Assert.Equal(new LlamaCppModelStatus(true, false, TimeSpan.FromSeconds(3)), model.Status);
    }

    [Fact]
    public async Task Idle_weights_are_released_and_loaded_again()
    {
        await using var model = await _backend.OpenAsync(Model.Options with { TimeProvider = _time, IdleUnloadDelay = 10 * Minute });
        await model.AskAsync();
        _time.Advance(9 * Minute);
        await model.AskAsync();
        // Ten minutes after the first answer, one after the second.
        _time.Advance(Minute);
        Assert.Equal(1, _backend.LiveWeights);
        _time.Advance(9 * Minute);
        Assert.Equal((0, false), (_backend.LiveWeights, model.Status.IsLoaded));
        Assert.True(model.CountTokens("still works") > 0);
        Assert.Equal("Hello world", (await model.AskAsync()).Text);
        Assert.Equal(2, _backend.Loads);
    }

    [Fact]
    public async Task Weights_in_use_are_never_released()
    {
        await using var model = await _backend.OpenAsync(Model.Options with { TimeProvider = _time, IdleUnloadDelay = Minute });
        await model.AskAsync();
        await foreach (var _ in model.GenerateAsync(Model.Question, Model.Ct))
        {
            _time.Advance(5 * Minute);
            Assert.False(await model.UnloadAsync());
            Assert.Equal(1, _backend.LiveWeights);
        }
        Assert.True(await model.UnloadAsync());
        Assert.Equal((1, 0), (_backend.Loads, _backend.LiveWeights));
    }

    [Fact]
    public async Task The_idle_time_can_be_none_or_endless()
    {
        await using var none = await _backend.OpenAsync(Model.Options with { TimeProvider = _time, IdleUnloadDelay = TimeSpan.Zero });
        await none.AskAsync();
        Assert.Equal(0, _backend.LiveWeights);
        await using var endless = await _backend.OpenAsync(Model.Options with { TimeProvider = _time, IdleUnloadDelay = Timeout.InfiniteTimeSpan });
        await endless.AskAsync();
        _time.Advance(TimeSpan.FromDays(365));
        Assert.Equal(1, _backend.LiveWeights);
    }

    [Fact]
    public async Task No_more_answers_than_allowed_are_generated_at_once()
    {
        using var both = new Barrier(2);
        _backend.Answer = [];
        _backend.OnNext = _ => Assert.True(both.SignalAndWait(TimeSpan.FromSeconds(30)));
        await using var model = await _backend.OpenAsync(Model.Options with { MaxParallelGenerations = 2 });
        await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => model.AskAsync()));
        Assert.Equal(2, _backend.MostGenerations);
    }

    [Fact]
    public async Task A_failed_or_cancelled_load_is_tried_again_by_the_next_answer()
    {
        await using var model = await _backend.OpenAsync();
        _backend.OnLoad = _ => throw new ChatFailureException(new EngineMessage(EngineMessageCodes.ChatModelLoadFailed));
        Assert.Equal(EngineMessageCodes.ChatModelLoadFailed, (await Assert.ThrowsAsync<ChatFailureException>(() => model.AskAsync())).ErrorCode);

        using var cancellation = new CancellationTokenSource();
        _backend.OnLoad = token =>
        {
            cancellation.Cancel();
            token.ThrowIfCancellationRequested();
        };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => model.AskAsync(cancellationToken: cancellation.Token));
        Assert.False(model.Status.IsLoaded);

        _backend.OnLoad = _ => { };
        Assert.Equal("Hello world", (await model.AskAsync()).Text);
    }

    [Fact]
    public async Task A_missing_graphics_processor_is_reported()
    {
        await using var model = await _backend.OpenAsync(Model.Options with { GpuLayers = LlamaCppModelOptions.AllGpuLayers });
        await model.AskAsync();
        Assert.False(model.Status.UsesGpu);
        Assert.Equal(EngineMessageCodes.ChatGpuUnavailable, model.Status.Warning?.Code);
        await model.UnloadAsync();
        _backend.HasGpu = true;
        await model.AskAsync();
        Assert.True(model.Status.UsesGpu);
        Assert.Null(model.Status.Warning);
    }

    [Fact]
    public async Task Disposing_ends_running_answers_and_releases_everything()
    {
        var model = await _backend.OpenAsync();
        var running = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _backend.OnNext = token =>
        {
            running.TrySetResult();
            token.WaitHandle.WaitOne(TimeSpan.FromSeconds(30));
        };
        var answer = model.AskAsync();
        var waiting = model.AskAsync();
        await running.Task;
        await model.DisposeAsync();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => answer);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => waiting);
        Assert.Equal((0, 0, false), (_backend.LiveWeights, _backend.LiveGenerations, _backend.VocabularyOpen));
        Assert.Throws<ObjectDisposedException>(() => model.CountTokens("a"));
        Assert.Throws<ObjectDisposedException>(() => { model.GenerateAsync(Model.Question); });
        await model.DisposeAsync();
    }
}
