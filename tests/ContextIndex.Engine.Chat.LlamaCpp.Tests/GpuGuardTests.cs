// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Chat.LlamaCpp.Tests;

/// <summary>Cards on which a start did not end well are remembered, across models and restarts.</summary>
public sealed class GpuGuardTests : IDisposable
{
    private const string Card = "gpu-card";
    private const string Second = "gpu-second";

    private readonly string _folder = Directory.CreateTempSubdirectory("ci-engine-guard-").FullName;

    public void Dispose() => Directory.Delete(_folder, true);

    /// <summary>A guard of its own, as after a restart of the application.</summary>
    private LlamaCppGpuGuard Guard => new(_folder);

    private static FakeBackend Backend() => new()
    {
        Layers = 25,
        Gpus = [new(Card, "Card") { Kind = GpuKind.Discrete }, new(Second, "Second") { Kind = GpuKind.Discrete }],
    };

    private LlamaCppModelOptions Options(LlamaCppGpuFallback fallback = LlamaCppGpuFallback.Processor) =>
        Model.Options with { GpuLayers = LlamaCppModelOptions.AllGpuLayers, GpuFallback = fallback, GpuGuard = Guard };

    private static ChatFailureException Failure(string code) => new(EngineMessage.Create(code, ("Error", "device lost")));

    private static Action<LlamaTarget> FailOnCard(string code) => target =>
    {
        if (target.IsGpu)
        {
            throw Failure(code);
        }
    };

    private string[] Files() => Directory.GetFiles(_folder);

    /// <summary>The next start, with a card that works again: whether it is tried.</summary>
    private async Task<string> NextStartAsync(LlamaCppGpuFallback fallback = LlamaCppGpuFallback.Processor)
    {
        var backend = Backend();
        await using var model = await backend.OpenAsync(Options(fallback));
        await model.AskAsync();
        return Assert.Single(backend.Targets);
    }

    [Fact]
    public void A_start_that_failed_is_remembered_until_it_is_forgotten_or_a_later_one_ends_well()
    {
        Guard.Begin(Card).Aborted(EngineMessageCodes.ChatModelOutOfMemory);
        Guard.Begin(Second).Aborted();
        Assert.Equal((true, EngineMessageCodes.ChatModelOutOfMemory), (Guard.IsAborted(Card), Guard.AbortCode(Card)));
        Guard.Forget(Card);
        Assert.Equal((false, true), (Guard.IsAborted(Card), Guard.IsAborted(Second)));
        Guard.ForgetAll();
        Assert.False(Guard.IsAborted(Second));
        Assert.Empty(Files());

        Guard.Begin(Card).Aborted();
        using var again = Guard.Begin(Card);
        again.Succeeded();
        Assert.False(Guard.IsAborted(Card));
        Assert.Empty(Files());
    }

    [Fact]
    public void The_abort_is_timestamped_for_as_long_as_it_is_remembered()
    {
        Assert.Null(Guard.AbortedAt(Card));
        var before = DateTimeOffset.UtcNow.AddSeconds(-1);
        Guard.Begin(Card).Aborted();
        var after = DateTimeOffset.UtcNow.AddSeconds(1);
        var at = Guard.AbortedAt(Card);
        Assert.NotNull(at);
        Assert.InRange(at.Value, before, after);
        // Purely for display: it says nothing about when, or whether, the card is tried again.
        Assert.True(Guard.IsAborted(Card));
        Guard.Forget(Card);
        Assert.Null(Guard.AbortedAt(Card));
    }

    [Fact]
    public void A_start_that_runs_or_was_given_up_is_not_an_aborted_one()
    {
        using (var running = Guard.Begin(Card))
        {
            // Another part of the application asks while the model loads.
            Assert.False(Guard.IsAborted(Card));
            Guard.ForgetAll();
            Assert.Single(Files());
        }
        Assert.False(Guard.IsAborted(Card));
        Assert.Empty(Files());
        var first = Guard.Begin(Card);
        first.Dispose();
        // Only the first end counts.
        first.Aborted();
        Assert.False(Guard.IsAborted(Card));
    }

    /// <summary>The process ended during the start: its file is still there and nobody holds it.</summary>
    [Fact]
    public async Task A_start_that_ended_the_process_is_remembered()
    {
        string mark;
        using (Guard.Begin(Card))
        {
            mark = Assert.Single(Files());
        }
        File.WriteAllText(mark, "r");
        Assert.True(Guard.IsAborted(Card));
        // Distinct from a damaged file (ChatModelLoadFailed): the process ended during the start itself.
        Assert.Equal(EngineMessageCodes.ChatGpuProcessEnded, Guard.AbortCode(Card));
        Assert.Equal(Second, await NextStartAsync(LlamaCppGpuFallback.NextGpu));
        // A file that is being made, and one of a start that ended well, say nothing.
        Guard.ForgetAll();
        File.WriteAllText(mark, "");
        Assert.False(Guard.IsAborted(Card));
        File.WriteAllText(mark, "o");
        Assert.False(Guard.IsAborted(Card));
        Assert.Empty(Files());
    }

    [Fact]
    public void Nothing_from_outside_reaches_a_path_or_a_message()
    {
        var folder = Path.Combine(_folder, "guard");
        var guard = new LlamaCppGpuGuard(folder);
        guard.Begin("../../up").Aborted("<script>");
        var file = Assert.Single(Directory.GetFiles(folder));
        Assert.Matches("^[0-9a-f]{32}\\.aborted$", Path.GetFileName(file));
        Assert.Equal(EngineMessageCodes.ChatModelLoadFailed, File.ReadAllText(file));
        File.WriteAllText(file, "secret=1");
        Assert.Equal(EngineMessageCodes.ChatModelLoadFailed, guard.AbortCode("../../up"));
        Assert.Throws<ArgumentException>(() => new LlamaCppGpuGuard("relative"));
        Assert.Throws<ArgumentException>(() => guard.IsAborted(" "));
    }

    [Fact]
    public void A_folder_that_cannot_be_written_does_not_fail_a_start()
    {
        var file = Path.Combine(_folder, "file");
        File.WriteAllText(file, "");
        var guard = new LlamaCppGpuGuard(file);
        using var start = guard.Begin(Card);
        start.Aborted();
        guard.ForgetAll();
        Assert.False(guard.IsAborted(Card));
    }

    [Theory]
    [InlineData(EngineMessageCodes.ChatModelFailed)]
    [InlineData(EngineMessageCodes.ChatModelLoadFailed)]
    [InlineData(EngineMessageCodes.ChatModelOutOfMemory)]
    public async Task A_load_that_fails_on_the_card_is_not_tried_again_by_the_next_start(string code)
    {
        var backend = Backend();
        backend.OnLoadOn = FailOnCard(code);
        await using (var model = await backend.OpenAsync(Options()))
        {
            await model.AskAsync();
        }
        Assert.Equal([Card, "cpu"], backend.Targets);
        Assert.Equal(code, Guard.AbortCode(Card));
        Assert.False(Guard.IsAborted(Second));

        var next = Backend();
        await using var again = await next.OpenAsync(Options());
        await again.AskAsync();
        Assert.Equal([Second], next.Targets);
        Assert.Equal((EngineMessageCodes.ChatGpuFailed, code), (again.Status.Warning?.Code, again.Status.Warning?.Args["Error"]));
    }

    [Theory]
    [InlineData(LlamaCppGpuFallback.None, "cpu")]
    [InlineData(LlamaCppGpuFallback.Processor, "cpu")]
    [InlineData(LlamaCppGpuFallback.NextGpu, Second)]
    public async Task A_remembered_card_that_was_asked_for_is_passed_over_with_every_fallback(LlamaCppGpuFallback fallback, string expected)
    {
        Guard.Begin(Card).Aborted();
        var backend = Backend();
        await using var model = await backend.OpenAsync(Options(fallback) with { GpuId = Card });
        await model.AskAsync();
        Assert.Equal([expected], backend.Targets);
        Assert.Equal(EngineMessageCodes.ChatGpuFailed, model.Status.Warning?.Code);
    }

    [Theory]
    [InlineData(LlamaCppGpuFallback.None)]
    [InlineData(LlamaCppGpuFallback.Processor)]
    public async Task Without_a_card_that_was_asked_for_the_best_of_the_others_is_taken(LlamaCppGpuFallback fallback)
    {
        Guard.Begin(Card).Aborted();
        Assert.Equal(Second, await NextStartAsync(fallback));
        Guard.Begin(Second).Aborted();
        Assert.Equal("cpu", await NextStartAsync(fallback));
    }

    [Fact]
    public async Task Not_enough_memory_counts_without_another_device_too()
    {
        var backend = Backend();
        backend.OnLoadOn = FailOnCard(EngineMessageCodes.ChatModelOutOfMemory);
        await using var model = await backend.OpenAsync(Options(LlamaCppGpuFallback.None));
        await Assert.ThrowsAsync<ChatFailureException>(() => model.AskAsync());
        Assert.True(Guard.IsAborted(Card));
        Assert.Single(Files());
    }

    [Fact]
    public async Task A_load_that_fails_everywhere_says_nothing_about_the_card()
    {
        var backend = Backend();
        backend.OnLoadOn = _ => throw Failure(EngineMessageCodes.ChatModelLoadFailed);
        await using var model = await backend.OpenAsync(Options(LlamaCppGpuFallback.NextGpu));
        await Assert.ThrowsAsync<ChatFailureException>(() => model.AskAsync());
        Assert.Empty(Files());
    }

    [Theory]
    [InlineData(LlamaCppGpuFallback.Processor)]
    [InlineData(LlamaCppGpuFallback.None)]
    public async Task A_device_lost_before_the_first_token_is_remembered(LlamaCppGpuFallback fallback)
    {
        var backend = Backend();
        backend.OnNextOn = FailOnCard(EngineMessageCodes.ChatModelFailed);
        await using var model = await backend.OpenAsync(Options(fallback));
        if (fallback == LlamaCppGpuFallback.None)
        {
            await Assert.ThrowsAsync<ChatFailureException>(() => model.AskAsync());
        }
        else
        {
            await model.AskAsync();
        }
        Assert.Equal(EngineMessageCodes.ChatModelFailed, Guard.AbortCode(Card));
    }

    [Fact]
    public async Task A_start_that_ends_with_an_answer_leaves_nothing_behind_and_a_later_failure_is_of_this_run_only()
    {
        var backend = Backend();
        await using (var model = await backend.OpenAsync(Options()))
        {
            await model.AskAsync();
            Assert.Empty(Files());
            backend.OnNextOn = FailOnCard(EngineMessageCodes.ChatModelFailed);
            await model.AskAsync();
        }
        Assert.Equal([Card, "cpu"], backend.Targets);
        Assert.Empty(Files());
        Assert.Equal(Card, await NextStartAsync());
    }

    [Fact]
    public async Task Weights_that_were_loaded_and_never_asked_leave_nothing_behind()
    {
        var backend = Backend();
        await using (var model = await backend.OpenAsync(Options()))
        {
            await model.LoadAsync(Model.Ct);
            Assert.Single(Files());
            Assert.False(Guard.IsAborted(Card));
        }
        Assert.Empty(Files());
    }

    [Fact]
    public async Task A_cancelled_load_says_nothing_about_the_card()
    {
        using var cancellation = new CancellationTokenSource();
        var backend = Backend();
        backend.OnLoad = token =>
        {
            cancellation.Cancel();
            token.ThrowIfCancellationRequested();
        };
        await using var model = await backend.OpenAsync(Options());
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => model.AskAsync(cancellationToken: cancellation.Token));
        Assert.Empty(Files());
    }

    [Fact]
    public async Task The_test_runtime_loses_a_card_and_the_next_start_leaves_it_alone()
    {
        var runtime = new LlamaCppTestRuntime { Gpus = [new(Card, "Card") { Kind = GpuKind.Discrete }] };
        runtime.LoseGpu(Card);
        await using (var model = await runtime.OpenAsync(Options()))
        {
            await model.AskAsync();
        }
        runtime.RestoreGpu(Card);
        await using var again = await runtime.OpenAsync(Options());
        await again.AskAsync();
        Assert.Equal([Card, null, null], runtime.Loads);
    }
}
