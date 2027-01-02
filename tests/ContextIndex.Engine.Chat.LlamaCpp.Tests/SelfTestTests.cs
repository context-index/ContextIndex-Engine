// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Events;

namespace ContextIndex.Engine.Chat.LlamaCpp.Tests;

/// <summary>
/// <see cref="LlamaCppChatModel.SelfTestAsync"/>: the processor answers a fixed prompt freely, the card scores the same tokens by teacher
/// forcing, and the result carries the measured numbers rather than a verdict. Exercised with <see cref="FakeBackend"/>, since a real
/// comparison needs real hardware (see the real-hardware tests of this project for that side).
/// </summary>
public sealed class SelfTestTests
{
    private const string Gpu = "gpu-1";

    private readonly FakeBackend _backend = new();
    private readonly JumpingTime _time = new();

    public SelfTestTests() => _backend.OnSelfTestToken = _ => _time.Spend(TimeSpan.FromMilliseconds(1));

    private LlamaCppModelOptions Options(int gpuThreads = 4, int? processorThreads = 2) =>
        Model.Options with { TimeProvider = _time, Threads = gpuThreads, ThreadsOnProcessor = processorThreads };

    private static GpuAdapter Card() => new(Gpu, "Card");

    [Fact]
    public async Task A_fully_matching_card_reports_a_match_rate_of_one_and_the_tokens_compared()
    {
        await using var model = await _backend.OpenAsync(Options());

        var result = await model.SelfTestAsync(Card(), Model.Ct);

        Assert.Equal(1.0, result.MatchRate);
        Assert.Equal(_backend.SelfTestAnswer.Count, result.TokensCompared);
        Assert.Equal(Gpu, result.Gpu.Id);
        Assert.False(result.IsWrong);
    }

    [Fact]
    public async Task A_card_that_disagrees_often_enough_is_reported_wrong_by_its_match_rate()
    {
        // 2 of 5 match: 0.4, under the 0.95 a host is expected to require.
        _backend.SelfTestPredict = (position, forced) => position is 0 or 1 ? forced : new SelfTestToken(forced.Id + 1, "other");
        await using var model = await _backend.OpenAsync(Options());

        var result = await model.SelfTestAsync(Card(), Model.Ct);

        Assert.Equal(0.4, Math.Round(result.MatchRate, 3));
        Assert.True(result.IsWrong);
    }

    [Fact]
    public async Task The_card_ending_its_own_prediction_early_still_counts_as_a_mismatch_there()
    {
        // The card says it would stop after the second position; the processor's third token is still forced, and then scored too.
        _backend.SelfTestPredict = (position, forced) => position < 2 ? forced : null;
        await using var model = await _backend.OpenAsync(Options());

        var result = await model.SelfTestAsync(Card(), Model.Ct);

        Assert.Equal(Math.Round(2.0 / _backend.SelfTestAnswer.Count, 3), Math.Round(result.MatchRate, 3));
    }

    [Fact]
    public async Task A_much_slower_card_is_reported_as_such_by_its_own_measured_rate()
    {
        // The margin is large so that it survives the one extra step the free run takes to find out its answer has ended.
        _backend.OnSelfTestToken = target => _time.Spend(TimeSpan.FromMilliseconds(target.IsGpu ? 100 : 1));
        await using var model = await _backend.OpenAsync(Options());

        var result = await model.SelfTestAsync(Card(), Model.Ct);

        Assert.True(result.GpuTokensPerSecond < result.ProcessorTokensPerSecond);
        Assert.True(result.IsSlower);
    }

    [Fact]
    public async Task The_processor_runs_freely_first_and_the_card_is_then_scored_with_its_own_tokens()
    {
        await using var model = await _backend.OpenAsync(Options());

        await model.SelfTestAsync(Card(), Model.Ct);

        Assert.Equal(["cpu", Gpu], _backend.Targets);
        Assert.Equal([2, 4], _backend.SelfTestThreads);
    }

    [Fact]
    public async Task Nothing_stays_loaded_after_the_test()
    {
        await using var model = await _backend.OpenAsync(Options());

        await model.SelfTestAsync(Card(), Model.Ct);

        Assert.Equal(0, _backend.LiveWeights);
    }

    [Fact]
    public async Task A_failure_while_the_card_is_asked_is_passed_on()
    {
        var failure = new ChatFailureException(EngineMessage.Create(EngineMessageCodes.ChatModelFailed, ("Error", "lost")));
        _backend.OnSelfTestToken = target =>
        {
            if (target.IsGpu)
            {
                throw failure;
            }
        };
        await using var model = await _backend.OpenAsync(Options());

        var thrown = await Assert.ThrowsAsync<ChatFailureException>(async () => await model.SelfTestAsync(Card(), Model.Ct));

        Assert.Same(failure, thrown);
        Assert.Equal(0, _backend.LiveWeights);
    }

    [Fact]
    public async Task A_null_graphics_processor_is_refused()
    {
        await using var model = await _backend.OpenAsync(Options());

        await Assert.ThrowsAsync<ArgumentNullException>(async () => await model.SelfTestAsync(null!, Model.Ct));
    }

    [Fact]
    public async Task A_disposed_model_refuses_a_self_test()
    {
        var model = await _backend.OpenAsync(Options());
        await model.DisposeAsync();

        await Assert.ThrowsAsync<ObjectDisposedException>(async () => await model.SelfTestAsync(Card(), Model.Ct));
    }
}
