// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0
using ContextIndex.Engine.Indexing;
using ContextIndex.Engine.Runs;
using ContextIndex.Engine.Testing;
using static ContextIndex.Engine.Scheduling.Tests.SchedulerHarness;

namespace ContextIndex.Engine.Scheduling.Tests;

/// <summary>What a new process knows about the runs of an earlier one.</summary>
public sealed class CrashAndResumeTests
{
    private const string DeadProcess = "another process";

    private static async Task<InMemoryRunJournal> JournalAsync(params IndexRun[] runs)
    {
        var journal = new InMemoryRunJournal();
        foreach (var run in runs)
        {
            await journal.StartAsync(run with { State = IndexRunState.Running });
            if (run.State != IndexRunState.Running)
            {
                await journal.FinishAsync(run);
            }
        }
        return journal;
    }

    private static IndexRun Run(string id, IndexRunState state, DateTimeOffset at) => new()
    {
        Id = Guid.NewGuid(),
        CollectionId = id,
        Owner = DeadProcess,
        State = state,
        StartedAt = at,
        FinishedAt = state == IndexRunState.Running ? null : at,
        Duration = TimeSpan.FromMinutes(3),
        Counts = new RunCounts { Unchanged = 90, Reindexed = 8, Rejected = 2, Skipped = 5 },
    };

    private static Func<SchedulerOptions, SchedulerOptions> With(IRunJournal? journal, IScheduleStore? store = null, bool ownerAlive = false) =>
        options => options with
        {
            Journal = journal,
            Store = store ?? options.Store,
            IsOwnerAlive = _ => ownerAlive,
        };

    [Fact]
    public async Task A_run_left_by_a_dead_process_is_continued_and_others_are_not()
    {
        var clock = new VirtualTimeProvider();
        var now = clock.GetUtcNow();
        var left = Run("crashed", IndexRunState.Running, now.AddMinutes(-5));
        var journal = await JournalAsync(
            left,
            Run("marked", IndexRunState.Interrupted, now.AddMinutes(-5)),
            Run("recovered", IndexRunState.Interrupted, now.AddMinutes(-9)),
            Run("recovered", IndexRunState.Completed, now.AddMinutes(-5)),
            Run("cancelled", IndexRunState.Cancelled, now.AddMinutes(-5)));
        var harness = new SchedulerHarness(With(journal), clock)
            .Start(Plain("crashed"), Plain("marked"), Plain("recovered"), Plain("cancelled"));
        Assert.Equal(["crashed", "marked"], harness.Executor.Order);
        Assert.All(harness.Executor.Runs, run => Assert.Equal(RunTrigger.Resume, run.Run.Trigger));
        Assert.Equal(IndexRunState.Interrupted, (await journal.GetAsync(left.Id))!.State);
        Assert.Equal(now.AddMinutes(-5), harness.Status("recovered").LastCompletedAt);
    }

    [Fact]
    public async Task A_run_of_a_living_process_is_left_alone()
    {
        var journal = await JournalAsync(Run("a", IndexRunState.Running, DateTimeOffset.UnixEpoch));
        var harness = new SchedulerHarness(With(journal, ownerAlive: true)).Start(Plain("a"));
        Assert.Empty(harness.Executor.Runs);
    }

    [Fact]
    public async Task The_journal_tells_when_the_next_rescan_is_due_and_how_large_it_may_be()
    {
        var clock = new VirtualTimeProvider();
        var consent = new FakeConsent();
        var journal = await JournalAsync(Run("a", IndexRunState.Completed, clock.GetUtcNow().AddMinutes(-40)));
        _ = new SchedulerHarness(options => With(journal)(options) with { Consent = consent }, clock)
            .Start(Plain("a") with { RescanInterval = TimeSpan.FromHours(1) });
        clock.Advance(TimeSpan.FromMinutes(19));
        Assert.Empty(consent.Questions);
        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(new RunEstimate { Documents = 100, Duration = TimeSpan.FromMinutes(3) }, Assert.Single(consent.Questions).Proposal.Estimate);
    }

    [Fact]
    public async Task What_waits_or_works_survives_a_crash_with_a_durable_store()
    {
        var clock = new VirtualTimeProvider();
        var store = new InMemoryScheduleStore();
        var first = new SchedulerHarness(With(null, store), clock)
            .Start(Plain("repair"), Plain("failed"), Plain("paused"), Plain("done"));
        first.Request("repair", new RunRequestOptions { Repair = true });
        first.Request("failed");
        first.Executor.Last.Fail();
        first.Scheduler.Pause(Ref("paused"));
        first.Request("done");
        first.Executor.Last.Complete();

        // The first process dies here: nothing is stopped or saved any more.
        var second = new SchedulerHarness(With(null, store), clock)
            .Start(Plain("repair"), Plain("failed"), Plain("paused"), Plain("done"));
        Assert.Equal(["repair"], second.Executor.Order);
        Assert.True(second.Executor.Last.Run.Options.IgnoreChangeTokens);
        Assert.Equal((CollectionActivity.WaitingForRetry, 1), (second.Status("failed").Activity, second.Status("failed").ConsecutiveFailures));
        Assert.Equal(CollectionActivity.Paused, second.Status("paused").Activity);
        Assert.Equal((CollectionActivity.Idle, clock.GetUtcNow()), (second.Status("done").Activity, second.Status("done").LastCompletedAt));
        second.Seconds(30);
        Assert.Equal(["repair", "failed"], second.Executor.Order);
        await second.StopAsync();
    }

    [Fact]
    public async Task A_stopped_run_is_wanted_again_at_the_next_start()
    {
        var store = new InMemoryScheduleStore();
        var first = new SchedulerHarness(With(null, store)).Start(Plain("a"));
        first.Request("a");
        await first.StopAsync();
        Assert.Equal(RunTrigger.Manual, Assert.Single(await store.LoadAsync()).PendingTrigger);
        var second = new SchedulerHarness(With(null, store)).Start(Plain("a"));
        Assert.Equal(["a"], second.Executor.Order);
    }

    [Fact]
    public async Task A_wall_clock_that_was_set_back_delays_a_rescan_by_one_interval_at_most()
    {
        var clock = new VirtualTimeProvider();
        var journal = await JournalAsync(Run("a", IndexRunState.Completed, clock.GetUtcNow().AddYears(1)));
        var harness = new SchedulerHarness(With(journal), clock).Start(Plain("a") with { RescanInterval = TimeSpan.FromHours(1) });
        Assert.Empty(harness.Executor.Runs);
        clock.Advance(TimeSpan.FromHours(1));
        Assert.Single(harness.Executor.Runs);
    }

    [Fact]
    public void A_journal_that_fails_is_reported_and_the_runs_go_on()
    {
        var harness = new SchedulerHarness(With(new BrokenJournal())).Start(Watched("a"));
        Assert.Single(harness.Executor.Runs);
        Assert.All(harness.Events.OfType<SchedulerPortFailed>(), failed => Assert.Equal(nameof(IRunJournal), failed.Port));
        Assert.NotEmpty(harness.Events.OfType<SchedulerPortFailed>());
    }

    private sealed class BrokenJournal : IRunJournal
    {
        public ValueTask StartAsync(IndexRun run, CancellationToken cancellationToken = default) => throw new IOException();

        public ValueTask<bool> FinishAsync(IndexRun run, CancellationToken cancellationToken = default) => throw new IOException();

        public ValueTask<IndexRun?> GetAsync(Guid runId, CancellationToken cancellationToken = default) => throw new IOException();

        public ValueTask<IReadOnlyList<IndexRun>> ListAsync(RunListQuery query, CancellationToken cancellationToken = default) => throw new IOException();
    }
}
