// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Events;
using ContextIndex.Engine.Runs;
using Xunit;

namespace ContextIndex.Engine.Testing;

/// <summary>Creates journals for the contract tests. The same storage name gives a journal on the same storage (a later process).</summary>
public interface IRunJournalFactory : IAsyncDisposable
{
    IRunJournal Create(string storage);
}

/// <summary>
/// The run-journal contract (design 3.8, E7): the rules of <see cref="IRunJournal"/>, and runs that are cancelled, throw or lose their
/// process at every stage never stay <see cref="IndexRunState.Running"/>.
/// </summary>
public abstract class RunJournalContractTests<TFactory> : IAsyncDisposable
    where TFactory : IRunJournalFactory, new()
{
    private const string Collection = "collection-a";
    private const string DeadOwner = "dead-process";
    private static readonly Guid Source = Guid.Parse("0f4f3c4e-55a1-4c56-9d1e-3b0a8b7f0a01");
    private static readonly DateTimeOffset Start = new(2026, 12, 19, 10, 0, 0, TimeSpan.Zero);

    private readonly TFactory _factory = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static IndexRun NewRun(string collectionId = Collection, int minute = 0, string? owner = "owner") => new()
    {
        Id = Guid.NewGuid(),
        CollectionId = collectionId,
        SourceId = Source,
        Owner = owner,
        StartedAt = Start.AddMinutes(minute),
    };

    private static IndexRun Ended(IndexRun run, IndexRunState state) =>
        run with { State = state, FinishedAt = run.StartedAt.AddSeconds(5), Duration = TimeSpan.FromSeconds(5) };

    // ---------------------------------------------------------------- journal rules

    [Fact]
    public async Task A_run_round_trips_from_start_to_end_also_in_a_later_journal()
    {
        var journal = _factory.Create("main");
        var run = NewRun();
        await journal.StartAsync(run, Ct);
        var running = await journal.GetAsync(run.Id, Ct);
        Assert.NotNull(running);
        Assert.Equal(run with { Stages = running.Stages }, running);
        Assert.Empty(running.Stages);

        var ended = Ended(run, IndexRunState.Failed) with
        {
            Duration = TimeSpan.FromTicks(12_345_678),
            ReasonCode = EngineMessageCodes.StoreReadOnly,
            Counts = new RunCounts { Skipped = 1, Unchanged = 2, Reindexed = 3, Removed = 4, Rejected = 5 },
            Stages = [new RunStage(EngineStage.Write, TimeSpan.FromTicks(7), 3, MeasuredUnit.Documents)],
        };
        Assert.True(await journal.FinishAsync(ended, Ct));
        var stored = await _factory.Create("main").GetAsync(run.Id, Ct);
        Assert.NotNull(stored);
        Assert.Equal(ended.Stages, stored.Stages);
        Assert.Equal(ended with { Stages = stored.Stages }, stored);
        Assert.Null(await journal.GetAsync(Guid.NewGuid(), Ct));
    }

    [Fact]
    public async Task A_run_starts_once_and_only_in_state_running()
    {
        var journal = _factory.Create("main");
        var run = NewRun();
        await journal.StartAsync(run, Ct);
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await journal.StartAsync(run, Ct));
        await Assert.ThrowsAsync<ArgumentException>(
            async () => await journal.StartAsync(Ended(NewRun(), IndexRunState.Completed), Ct));
        await Assert.ThrowsAsync<ArgumentException>(async () => await journal.FinishAsync(run, Ct));
    }

    [Theory]
    [InlineData(IndexRunState.Completed)]
    [InlineData(IndexRunState.Failed)]
    [InlineData(IndexRunState.Cancelled)]
    [InlineData(IndexRunState.Interrupted)]
    public async Task The_first_terminal_state_wins(IndexRunState first)
    {
        var journal = _factory.Create("main");
        var run = NewRun();
        await journal.StartAsync(run, Ct);
        Assert.True(await journal.FinishAsync(Ended(run, first), Ct));
        foreach (var later in Enum.GetValues<IndexRunState>().Where(state => state != IndexRunState.Running))
        {
            Assert.False(await journal.FinishAsync(Ended(run, later) with { ReasonCode = "later" }, Ct));
        }
        var stored = await journal.GetAsync(run.Id, Ct);
        Assert.Equal(first, stored!.State);
        Assert.Null(stored.ReasonCode);
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await journal.StartAsync(run, Ct));
    }

    [Fact]
    public async Task Only_one_of_many_concurrent_ends_is_recorded()
    {
        var run = NewRun();
        await _factory.Create("main").StartAsync(run, Ct);
        var journals = Enumerable.Range(0, 8).Select(_ => _factory.Create("main")).ToArray();
        var results = await Task.WhenAll(journals.Select((journal, i) => Task.Run(
            async () => await journal.FinishAsync(Ended(run, i % 2 == 0 ? IndexRunState.Completed : IndexRunState.Interrupted), Ct), Ct)));
        Assert.Single(results, recorded => recorded);
    }

    [Fact]
    public async Task The_end_of_an_unknown_run_is_added()
    {
        var journal = _factory.Create("main");
        var run = NewRun();
        Assert.True(await journal.FinishAsync(Ended(run, IndexRunState.Failed), Ct));
        Assert.Equal(IndexRunState.Failed, (await journal.GetAsync(run.Id, Ct))!.State);
    }

    [Fact]
    public async Task Runs_are_listed_newest_first_with_filters_and_a_deterministic_order()
    {
        var journal = _factory.Create("main");
        var old = NewRun(minute: 1);
        var other = NewRun("collection-b", minute: 2);
        IndexRun[] sameTime = [.. Enumerable.Range(0, 3).Select(_ => NewRun(minute: 3))];
        foreach (var run in new[] { old, other }.Concat(sameTime))
        {
            await journal.StartAsync(run, Ct);
        }
        await journal.FinishAsync(Ended(old, IndexRunState.Completed), Ct);

        Guid[] newest = [.. sameTime.Select(run => run.Id).OrderBy(id => id.ToString("D"), StringComparer.Ordinal)];
        async Task<Guid[]> ListAsync(RunListQuery query) => [.. (await journal.ListAsync(query, Ct)).Select(run => run.Id)];
        Assert.Equal((Guid[])[.. newest, other.Id, old.Id], await ListAsync(new RunListQuery()));
        Assert.Equal((Guid[])[.. newest, old.Id], await ListAsync(new RunListQuery { CollectionId = Collection }));
        Assert.Equal((Guid[])[old.Id], await ListAsync(new RunListQuery { State = IndexRunState.Completed }));
        Assert.Equal((Guid[])[.. newest, other.Id], await ListAsync(new RunListQuery { State = IndexRunState.Running }));
        Assert.Equal(newest[..2], await ListAsync(new RunListQuery { Limit = 2 }));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(async () => await journal.ListAsync(new RunListQuery { Limit = 0 }, Ct));
    }

    // ---------------------------------------------------------------- runs end in a terminal state

    /// <summary>Every stage of a run, and null: before the first stage.</summary>
    public static TheoryData<EngineStage?> Stages() => new((EngineStage?[])[null, .. Enum.GetValues<EngineStage>()]);

    [Fact]
    public async Task A_run_that_finishes_its_work_is_completed()
    {
        var journal = _factory.Create("main");
        var outcome = await new IndexRunner(journal).RunAsync(Collection, Source, async (context, token) =>
        {
            Assert.Equal(IndexRunState.Running, (await journal.GetAsync(context.RunId, token))!.State);
            context.Counts = new RunCounts { Reindexed = 2 };
        }, Ct);
        Assert.Null(outcome.Exception);
        Assert.Null(outcome.JournalException);
        await AssertRecordedAsync(journal, outcome, IndexRunState.Completed);
        Assert.Equal(2, outcome.Run.Counts.Reindexed);
    }

    [Theory]
    [MemberData(nameof(Stages))]
    public async Task A_run_cancelled_at_any_stage_is_cancelled(EngineStage? stage)
    {
        var journal = _factory.Create("main");
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var outcome = await new IndexRunner(journal).RunAsync(Collection, Source, (context, token) =>
        {
            return WorkUntilAsync(context, stage, () =>
            {
                cancellation.Cancel();
                token.ThrowIfCancellationRequested();
            });
        }, cancellation.Token);
        Assert.IsAssignableFrom<OperationCanceledException>(outcome.Exception);
        Assert.Null(outcome.Run.ReasonCode);
        await AssertRecordedAsync(journal, outcome, IndexRunState.Cancelled);
    }

    [Theory]
    [MemberData(nameof(Stages))]
    public async Task A_run_that_throws_at_any_stage_is_failed(EngineStage? stage)
    {
        var journal = _factory.Create("main");
        var outcome = await new IndexRunner(journal).RunAsync(
            Collection, Source, (context, _) => WorkUntilAsync(context, stage, () => throw new StoreReadOnlyException()), Ct);
        Assert.IsType<StoreReadOnlyException>(outcome.Exception);
        Assert.Equal(EngineMessageCodes.StoreReadOnly, outcome.Run.ReasonCode);
        await AssertRecordedAsync(journal, outcome, IndexRunState.Failed);
    }

    [Fact]
    public async Task A_run_whose_start_cannot_be_written_does_not_work_and_is_failed()
    {
        var journal = new FaultyRunJournal(_factory.Create("main")) { BeforeStart = (_, _) => throw new IOException("secret path") };
        var worked = false;
        var outcome = await new IndexRunner(journal).RunAsync(Collection, Source, (_, _) =>
        {
            worked = true;
            return ValueTask.CompletedTask;
        }, Ct);
        Assert.False(worked);
        Assert.Equal(nameof(IOException), outcome.Run.ReasonCode);
        await AssertRecordedAsync(journal, outcome, IndexRunState.Failed);
    }

    [Fact]
    public async Task A_run_cancelled_while_its_start_is_written_is_cancelled()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var journal = new FaultyRunJournal(_factory.Create("main"))
        {
            BeforeStart = (_, _) =>
            {
                cancellation.Cancel();
                return Task.CompletedTask;
            },
        };
        var outcome = await new IndexRunner(journal).RunAsync(
            Collection, Source, (_, token) => ValueTask.FromCanceled(token), cancellation.Token);
        await AssertRecordedAsync(journal, outcome, IndexRunState.Cancelled);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_end_is_written_again_when_the_first_write_fails_also_after_cancellation(bool cancel)
    {
        var journal = new FaultyRunJournal(_factory.Create("main"))
        {
            BeforeFinish = (call, token) =>
            {
                token.ThrowIfCancellationRequested();
                return call == 1 ? throw new IOException() : Task.CompletedTask;
            },
        };
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var outcome = await new IndexRunner(journal).RunAsync(Collection, Source, (_, token) =>
        {
            if (cancel)
            {
                cancellation.Cancel();
                token.ThrowIfCancellationRequested();
            }
            return ValueTask.CompletedTask;
        }, cancellation.Token);
        Assert.Null(outcome.JournalException);
        Assert.Equal(2, journal.Finishes);
        await AssertRecordedAsync(journal, outcome, cancel ? IndexRunState.Cancelled : IndexRunState.Completed);
    }

    [Fact]
    public async Task A_run_whose_end_was_never_written_is_interrupted_by_the_recovery()
    {
        var journal = new FaultyRunJournal(_factory.Create("main"))
        {
            BeforeFinish = (call, _) => call <= 2 ? throw new IOException() : Task.CompletedTask,
        };
        var runner = new IndexRunner(journal);
        var outcome = await runner.RunAsync(Collection, Source, (_, _) => ValueTask.CompletedTask, Ct);
        Assert.Equal(IndexRunState.Completed, outcome.Run.State);
        Assert.IsType<IOException>(outcome.JournalException);
        Assert.Equal(IndexRunState.Running, (await journal.GetAsync(outcome.Run.Id, Ct))!.State);

        Assert.Equal(outcome.Run.Id, Assert.Single(await runner.RecoverStaleRunsAsync(Ct)).Id);
        Assert.Equal(IndexRunState.Interrupted, (await journal.GetAsync(outcome.Run.Id, Ct))!.State);
    }

    // ---------------------------------------------------------------- killed process

    [Fact]
    public async Task Runs_of_a_killed_process_are_interrupted_and_others_stay()
    {
        var before = _factory.Create("main");
        var killed = NewRun(owner: DeadOwner);
        var withoutOwner = NewRun(owner: null);
        var elsewhere = NewRun(owner: "live-process");
        var completed = NewRun(owner: DeadOwner);
        foreach (var run in new[] { killed, withoutOwner, elsewhere, completed })
        {
            await before.StartAsync(run, Ct);
        }
        await before.FinishAsync(Ended(completed, IndexRunState.Completed), Ct);

        var journal = _factory.Create("main");
        var runner = new IndexRunner(journal, new IndexRunnerOptions { IsOwnerAlive = owner => owner != DeadOwner });
        var recovered = await runner.RecoverStaleRunsAsync(Ct);
        Assert.Equal(
            new[] { killed.Id, withoutOwner.Id }.Order(), recovered.Select(run => run.Id).Order());
        foreach (var id in new[] { killed.Id, withoutOwner.Id })
        {
            var run = await journal.GetAsync(id, Ct);
            Assert.Equal(IndexRunState.Interrupted, run!.State);
            Assert.NotNull(run.FinishedAt);
            Assert.Null(run.Duration);
        }
        Assert.Equal(IndexRunState.Running, (await journal.GetAsync(elsewhere.Id, Ct))!.State);
        Assert.Equal(IndexRunState.Completed, (await journal.GetAsync(completed.Id, Ct))!.State);
        Assert.Empty(await runner.RecoverStaleRunsAsync(Ct));
    }

    [Fact]
    public async Task The_recovery_leaves_a_working_run_of_this_process_alone()
    {
        var journal = _factory.Create("main");
        var outcome = await new IndexRunner(journal).RunAsync(Collection, Source, async (_, token) =>
            Assert.Empty(await new IndexRunner(_factory.Create("main")).RecoverStaleRunsAsync(token)), Ct);
        Assert.Null(outcome.Exception);
        await AssertRecordedAsync(journal, outcome, IndexRunState.Completed);
    }

    public async ValueTask DisposeAsync()
    {
        await _factory.DisposeAsync();
        GC.SuppressFinalize(this);
    }

    /// <summary>Goes through the stages and calls <paramref name="stop"/> inside <paramref name="stopAt"/> (null: before the first).</summary>
    private static async ValueTask WorkUntilAsync(IndexRunContext context, EngineStage? stopAt, Action stop)
    {
        await Task.Yield();
        if (stopAt is null)
        {
            stop();
        }
        foreach (var stage in Enum.GetValues<EngineStage>())
        {
            using var measurement = context.Measure(stage);
            measurement.Count = 1;
            if (stage == stopAt)
            {
                stop();
            }
        }
    }

    private static async Task AssertRecordedAsync(IRunJournal journal, IndexRunOutcome outcome, IndexRunState expected)
    {
        Assert.Equal(expected, outcome.Run.State);
        var stored = await journal.GetAsync(outcome.Run.Id, Ct);
        Assert.NotNull(stored);
        Assert.Equal(expected, stored.State);
        Assert.Equal(outcome.Run.ReasonCode, stored.ReasonCode);
        Assert.Equal(outcome.Run.Counts, stored.Counts);
        Assert.Equal(outcome.Run.Stages, stored.Stages);
        Assert.NotNull(stored.FinishedAt);
        Assert.NotNull(stored.Duration);
        Assert.Empty(await journal.ListAsync(new RunListQuery { State = IndexRunState.Running }, Ct));
    }
}
