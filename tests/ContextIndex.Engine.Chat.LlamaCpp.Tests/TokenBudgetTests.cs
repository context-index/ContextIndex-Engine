// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Chat.LlamaCpp.Tests;

/// <summary>The application decides before every token whether an answer goes on.</summary>
public sealed class TokenBudgetTests
{
    private readonly FakeBackend _backend = new();

    [Fact]
    public async Task It_is_asked_before_every_token_with_what_the_answer_has_used()
    {
        var time = new ManualTime();
        List<LlamaCppTokenBudget> asked = [];
        await using var model = await _backend.OpenAsync(Model.Options with
        {
            TimeProvider = time,
            BeforeToken = (budget, _) =>
            {
                asked.Add(budget);
                time.Advance(TimeSpan.FromSeconds(1));
                return ValueTask.FromResult(true);
            },
        });
        var (text, usage) = await model.AskAsync(Model.Question with { MaxOutputTokens = 20 });
        Assert.Equal("Hello world", text);
        // Three tokens, and the question that finds the end of the answer.
        Assert.Equal([0, 1, 2, 3], asked.Select(budget => budget.OutputTokens));
        Assert.Equal([0, 1, 2, 3], asked.Select(budget => budget.Elapsed.TotalSeconds));
        Assert.All(asked, budget => Assert.Equal((usage!.PromptTokens, 20), (budget.PromptTokens, budget.MaxOutputTokens)));
    }

    [Theory]
    [InlineData(0, "")]
    [InlineData(1, "Hello")]
    public async Task False_ends_the_answer_and_its_usage_is_reported(int tokens, string expected)
    {
        await using var model = await _backend.OpenAsync(Model.Options with { BeforeToken = (budget, _) => ValueTask.FromResult(budget.OutputTokens < tokens) });
        var (text, usage) = await model.AskAsync();
        Assert.Equal(expected, text);
        Assert.Equal(tokens, usage?.OutputTokens);
        // Nothing is held: the next answer gets the place and the weights.
        await model.AskAsync();
        Assert.True(await model.UnloadAsync(Model.Ct));
    }

    [Fact]
    public async Task An_answer_waits_for_it_and_can_be_cancelled_meanwhile()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Model.Ct);
        var waiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var model = await _backend.OpenAsync(Model.Options with
        {
            BeforeToken = async (_, token) =>
            {
                waiting.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
                return true;
            },
        });
        var answer = model.AskAsync(cancellationToken: cancellation.Token);
        await waiting.Task.WaitAsync(Model.Ct);
        Assert.False(answer.IsCompleted);
        await cancellation.CancelAsync();
        var failure = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => answer);
        Assert.Equal(cancellation.Token, failure.CancellationToken);
        Assert.True(await model.UnloadAsync(Model.Ct));
    }

    [Fact]
    public async Task Disposing_ends_an_answer_at_its_next_step_also_while_a_callback_holds_up_its_cancellation()
    {
        using var release = new ManualResetEventSlim();
        var held = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var begun = 0;
        var model = await _backend.OpenAsync(Model.Options with
        {
            MaxParallelGenerations = 2,
            // The callbacks of a cancellation run one after the other: the first one keeps the token of the other answer from being cancelled.
            BeforeToken = (_, token) =>
            {
                var index = begun;
                token.Register(() =>
                {
                    held.TrySetResult(index);
                    release.Wait(Model.Ct);
                });
                return ValueTask.FromResult(true);
            },
        });
        IAsyncEnumerator<ChatModelUpdate>[] answers =
            [model.GenerateAsync(Model.Question).GetAsyncEnumerator(Model.Ct), model.GenerateAsync(Model.Question).GetAsyncEnumerator(Model.Ct)];
        for (; begun < answers.Length; begun++)
        {
            Assert.True(await answers[begun].MoveNextAsync());
        }

        var disposing = model.DisposeAsync().AsTask();
        try
        {
            // Not before the callback holds up the cancellation: an answer that ends earlier takes its callback with it.
            var first = await held.Task.WaitAsync(Model.Ct);
            await Assert.ThrowsAsync<ObjectDisposedException>(async () => await answers[1 - first].MoveNextAsync());
            Assert.False(disposing.IsCompleted);
            release.Set();
            await Assert.ThrowsAsync<ObjectDisposedException>(async () => await answers[first].MoveNextAsync());
        }
        finally
        {
            release.Set();
            foreach (var answer in answers)
            {
                await answer.DisposeAsync();
            }
            await disposing;
        }
        Assert.Equal((0, 0), (_backend.LiveGenerations, _backend.LiveWeights));
    }

    [Fact]
    public async Task Its_exception_reaches_the_caller_and_frees_the_model()
    {
        await using var model = await _backend.OpenAsync(Model.Options with { BeforeToken = (_, _) => throw new InvalidOperationException("no budget") });
        Assert.Equal("no budget", (await Assert.ThrowsAsync<InvalidOperationException>(() => model.AskAsync())).Message);
        Assert.True(await model.UnloadAsync(Model.Ct));
    }
}
