// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0
using ContextIndex.Engine.Events;
using ContextIndex.Engine.Runs;
using ContextIndex.Engine.Scheduling.Watching;
using static ContextIndex.Engine.Scheduling.Tests.SchedulerHarness;

namespace ContextIndex.Engine.Scheduling.Tests;

/// <summary>Queue, limits, fairness, retries, pauses, consent and events, on a virtual clock.</summary>
public sealed class RunSchedulerTests
{
    // ---- Queue, budget, priorities, fairness ----

    [Fact]
    public void Nothing_runs_before_the_scheduler_starts_and_requests_are_kept()
    {
        var harness = new SchedulerHarness();
        harness.Scheduler.SetSchedule(Plain("a"));
        harness.Request("a");
        Assert.Empty(harness.Executor.Runs);
        Assert.Equal(CollectionActivity.Queued, harness.Status("a").Activity);
        harness.Start();
        Assert.Equal(["a"], harness.Executor.Order);
    }

    [Fact]
    public void Events_of_a_run_come_in_order_and_late_progress_is_dropped()
    {
        var harness = new SchedulerHarness().Start(Plain("a"));
        harness.Request("a");
        var run = harness.Executor.Last;
        run.Progress(3);
        Assert.Equal(3, harness.Status("a").Progress!.Processed);
        run.Progress(7);
        run.Complete();
        run.Progress(9);
        Assert.Equal(["queued 1 Manual", "started 1 #1", "progress 1 3", "progress 1 7", "ended 1 Completed"], harness.Story());
        Assert.Equal(run.Id, Assert.Single(harness.Events.OfType<RunEnded>()).RunId);
        Assert.Equal(CollectionActivity.Idle, harness.Status("a").Activity);
        Assert.Equal(harness.Clock.GetUtcNow(), harness.Status("a").LastCompletedAt);
    }

    [Fact]
    public void A_sink_that_calls_the_scheduler_or_throws_does_not_disturb_the_order()
    {
        var sink = new ReactingSink();
        var harness = new SchedulerHarness(options => options with { Events = sink });
        sink.React = engineEvent =>
        {
            if (engineEvent is RunEnded { Collection.CollectionId: "a" })
            {
                harness.Request("b");
            }
            throw new InvalidOperationException("The sink is broken.");
        };
        harness.Start(Plain("a"), Plain("b"));
        harness.Request("a");
        harness.Executor.Last.Complete();
        harness.Executor.Last.Complete();
        Assert.Equal(
            ["RunQueued", "RunStarted", "RunEnded", "RunQueued", "RunStarted", "RunEnded"], sink.Seen.Select(seen => seen.GetType().Name));
    }

    [Fact]
    public void Requests_for_a_waiting_run_join_it_and_one_for_a_running_run_follows()
    {
        var harness = new SchedulerHarness(options => options with { MaxConcurrentRuns = 1 }).Start(Plain("a"), Plain("b"));
        harness.Request("a");
        harness.Request("b");
        harness.Request("b", new RunRequestOptions { Repair = true });
        harness.Request("a");
        harness.Request("a");
        Assert.Equal(["a"], harness.Executor.Order);
        harness.Executor.Last.Complete();
        Assert.True(harness.Executor.Last.Run.Options.IgnoreChangeTokens);
        harness.Executor.Last.Complete();
        harness.Executor.Last.Complete();
        Assert.Equal(["a", "b", "a"], harness.Executor.Order);
        Assert.Equal(0, harness.Scheduler.GetStatus().Running);
    }

    [Fact]
    public void The_shared_limit_and_the_lanes_hold()
    {
        var harness = new SchedulerHarness(options => options with { MaxConcurrentRuns = 3, Lanes = new Dictionary<string, int> { ["slow"] = 1 } })
            .Start(Plain("s1") with { Lane = "slow" }, Plain("s2") with { Lane = "slow" }, Plain("a"), Plain("b"), Plain("c"));
        foreach (var id in new[] { "s1", "s2", "a", "b", "c" })
        {
            harness.Request(id);
        }
        Assert.Equal(["s1", "a", "b"], harness.Executor.Order);
        harness.Executor.Runs[1].Complete();
        Assert.Equal(["s1", "a", "b", "c"], harness.Executor.Order);
        harness.Executor.Runs[2].Complete();
        Assert.Equal(4, harness.Executor.Runs.Count);
        harness.Executor.Runs[0].Complete();
        Assert.Equal("s2", harness.Executor.Order[^1]);
        Assert.Throws<ArgumentException>(() => harness.Scheduler.SetSchedule(Plain("x") with { Lane = "unknown" }));
    }

    [Fact]
    public void A_higher_priority_starts_first_and_waiting_raises_it()
    {
        var harness = new SchedulerHarness(options => options with { MaxConcurrentRuns = 1 }).Start(Plain("x"), Plain("low"), Plain("n"), Plain("high"));
        harness.Request("x");
        harness.Request("low", new RunRequestOptions { Priority = RunPriority.Low });
        harness.Seconds(60);
        harness.Request("n", new RunRequestOptions { Priority = RunPriority.Normal });
        harness.Request("high");
        harness.Executor.Last.Complete();
        Assert.Equal("high", harness.Executor.Order[^1]);

        // After two intervals the low one is as important as a new high one, and it waits longer.
        harness.Clock.Advance(TimeSpan.FromMinutes(20));
        harness.Request("x");
        harness.Executor.Last.Complete();
        Assert.Equal("low", harness.Executor.Order[^1]);
    }

    [Fact]
    public void A_busy_collection_does_not_push_others_away()
    {
        var harness = new SchedulerHarness(options => options with { MaxConcurrentRuns = 1 }).Start(Plain("hot"), Plain("a"), Plain("b"));
        harness.Request("hot");
        harness.Request("a");
        harness.Request("b");
        for (var i = 0; i < 6; i++)
        {
            harness.Request("hot");
            harness.Executor.Last.Complete();
        }
        Assert.Equal(["hot", "a", "b", "hot", "hot", "hot", "hot"], harness.Executor.Order);
    }

    [Fact]
    public void The_collection_served_longest_ago_goes_first()
    {
        var harness = new SchedulerHarness(options => options with { MaxConcurrentRuns = 1 }).Start(Plain("served"), Plain("x"), Plain("new"));
        harness.Request("served");
        harness.Executor.Last.Complete();
        harness.Request("x");
        harness.Request("served");
        harness.Request("new");
        harness.Executor.Last.Complete();
        Assert.Equal(["served", "x", "new"], harness.Executor.Order);
    }

    // ---- Changes ----

    [Fact]
    public void Changes_start_one_run_after_the_quiet_period()
    {
        var harness = new SchedulerHarness().Start(Watched("a"));
        harness.Executor.Last.Complete();
        for (var i = 0; i < 10_000; i++)
        {
            harness.Watcher.Signal("a");
        }
        harness.Seconds(1.5);
        harness.Watcher.Signal("a");
        harness.Seconds(1.9);
        Assert.Single(harness.Executor.Runs);
        harness.Seconds(0.1);
        Assert.Equal(2, harness.Executor.Runs.Count);
        Assert.Equal(RunTrigger.Change, harness.Executor.Last.Run.Trigger);
    }

    [Fact]
    public void Changes_that_never_stop_start_a_run_after_the_longest_delay()
    {
        var harness = new SchedulerHarness().Start(Watched("a"));
        harness.Executor.Last.Complete();
        for (var second = 0; second < 60; second++)
        {
            harness.Watcher.Signal("a");
            Assert.Single(harness.Executor.Runs);
            harness.Seconds(1);
        }
        Assert.Equal(2, harness.Executor.Runs.Count);
    }

    [Fact]
    public void A_change_during_a_run_starts_another_one()
    {
        var harness = new SchedulerHarness().Start(Watched("a"));
        harness.Watcher.Signal("a");
        harness.Seconds(5);
        Assert.Single(harness.Executor.Runs);
        harness.Executor.Last.Complete();
        Assert.Equal(["queued 1 Startup", "started 1 #1", "ended 1 Completed", "queued 2 Change", "started 2 #1"], harness.Story());
    }

    [Fact]
    public void Lost_changes_start_a_run_and_the_watch_goes_on()
    {
        var harness = new SchedulerHarness().Start(Watched("a"));
        harness.Executor.Last.Complete();
        harness.Watcher.Signal("a", ChangeSignal.ChangesLost);
        harness.Seconds(2);
        harness.Executor.Last.Complete();
        Assert.Equal(2, harness.Executor.Runs.Count);
        Assert.Single(harness.Watcher.Open);
        Assert.Empty(harness.Status("a").UnwatchedFolders);
    }

    [Fact]
    public void A_folder_is_watched_before_the_first_run_and_a_broken_watch_is_set_up_again()
    {
        var harness = new SchedulerHarness().Start(Watched("a"));
        Assert.Single(harness.Watcher.Open);
        harness.Executor.Last.Complete();

        harness.Watcher.Broken.Add("a");
        harness.Watcher.Signal("a", ChangeSignal.Stopped);
        Assert.Empty(harness.Watcher.Open);
        Assert.Equal([FolderPath("a")], harness.Status("a").UnwatchedFolders);
        Assert.Equal(1, Assert.Single(harness.Events.OfType<WatchingChanged>()).UnwatchedFolders);

        harness.Seconds(30);
        Assert.Equal(2, harness.Watcher.Attempts);
        harness.Watcher.Broken.Clear();
        harness.Seconds(59);
        Assert.Equal(2, harness.Watcher.Attempts);
        harness.Seconds(1);
        Assert.Single(harness.Watcher.Open);
        Assert.Empty(harness.Status("a").UnwatchedFolders);

        // What happened in between was not seen.
        harness.Seconds(2);
        Assert.Equal(2, harness.Executor.Runs.Count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_folder_that_is_not_watched_reliably_is_rescanned(bool broken)
    {
        var harness = new SchedulerHarness();
        (broken ? harness.Watcher.Broken : harness.Watcher.Unreliable).Add("a");
        harness.Start(Watched("a") with { RescanInterval = TimeSpan.FromHours(5) });
        harness.Executor.Last.Complete();
        harness.Clock.Advance(TimeSpan.FromMinutes(14));
        Assert.Single(harness.Executor.Runs);
        harness.Clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(RunTrigger.Rescan, harness.Executor.Last.Run.Trigger);
        Assert.Equal(2, harness.Executor.Runs.Count);
    }

    [Fact]
    public void Replacing_the_folders_watches_the_new_ones_and_the_same_schedule_changes_nothing()
    {
        var harness = new SchedulerHarness().Start(Watched("a", "one"));
        harness.Executor.Last.Complete();
        harness.Scheduler.SetSchedule(Watched("a", "one"));
        Assert.Equal((1, 1), (harness.Watcher.Attempts, harness.Executor.Runs.Count));
        harness.Scheduler.SetSchedule(Watched("a", "two", "three"));
        Assert.Equal(["two", "three"], harness.Watcher.Open.Select(watch => watch.Name));
        Assert.Equal(2, harness.Executor.Runs.Count);
    }

    // ---- Rescans ----

    [Fact]
    public void A_rescan_is_due_an_interval_after_the_end_of_the_last_run()
    {
        var harness = new SchedulerHarness().Start(Plain("a") with { RescanInterval = TimeSpan.FromMinutes(10) });
        Assert.Single(harness.Executor.Runs);
        harness.Clock.Advance(TimeSpan.FromMinutes(30));
        Assert.Single(harness.Executor.Runs);
        harness.Executor.Last.Complete();
        Assert.Equal(harness.Clock.GetUtcNow() + TimeSpan.FromMinutes(10), harness.Status("a").NextRunAt);
        harness.Clock.Advance(TimeSpan.FromMinutes(10) - TimeSpan.FromMilliseconds(1));
        Assert.Single(harness.Executor.Runs);
        harness.Clock.Advance(TimeSpan.FromMilliseconds(1));
        Assert.Equal(2, harness.Executor.Runs.Count);
    }

    [Fact]
    public void A_changed_wall_clock_does_not_move_a_rescan()
    {
        var harness = new SchedulerHarness().Start(Plain("a") with { RescanInterval = TimeSpan.FromDays(3) });
        harness.Executor.Last.Complete();
        harness.Clock.SetUtcNow(harness.Clock.GetUtcNow().AddYears(-1));
        harness.Clock.Advance(TimeSpan.FromDays(3) - TimeSpan.FromSeconds(1));
        Assert.Single(harness.Executor.Runs);
        harness.Seconds(1);
        Assert.Equal(2, harness.Executor.Runs.Count);
    }

    // ---- Failures ----

    [Fact]
    public void Failures_are_retried_with_growing_delays_up_to_the_limit_and_a_success_resets_them()
    {
        var harness = new SchedulerHarness(options => options with { FailureRetry = new RetryDelays(TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(100)) })
            .Start(Plain("a"));
        harness.Request("a");
        foreach (var delay in new[] { 30, 60, 100, 100 })
        {
            harness.Executor.Last.Fail();
            var status = harness.Status("a");
            Assert.Equal((CollectionActivity.WaitingForRetry, EngineMessageCodes.StoreBusy), (status.Activity, status.LastErrorCode));
            Assert.Equal(harness.Clock.GetUtcNow().AddSeconds(delay), harness.Events.OfType<RunEnded>()[^1].NextAttemptAt);
            var runs = harness.Executor.Runs.Count;
            harness.Seconds(delay - 1);
            Assert.Equal(runs, harness.Executor.Runs.Count);
            harness.Seconds(1);
            Assert.Equal(runs + 1, harness.Executor.Runs.Count);
        }
        Assert.Equal((5, 4), (harness.Executor.Last.Run.Attempt, harness.Status("a").ConsecutiveFailures));
        harness.Executor.Last.Complete();
        Assert.Equal((0, null), (harness.Status("a").ConsecutiveFailures, harness.Status("a").LastErrorCode));
        harness.Request("a");
        harness.Executor.Last.Throw(new TimeoutException());
        Assert.Equal((nameof(TimeoutException), harness.Clock.GetUtcNow().AddSeconds(30)),
            (harness.Status("a").LastErrorCode, harness.Status("a").NextRunAt));
    }

    [Fact]
    public void A_change_does_not_shorten_the_delay_after_a_failure_but_a_request_does()
    {
        var harness = new SchedulerHarness().Start(Watched("a"));
        harness.Executor.Last.Fail();
        harness.Watcher.Signal("a");
        harness.Seconds(20);
        Assert.Single(harness.Executor.Runs);
        harness.Request("a");
        Assert.Equal(2, harness.Executor.Runs.Count);
        harness.Executor.Last.Complete();
        Assert.Equal(["queued 1 Startup", "started 1 #1", "ended 1 Failed", "started 1 #2", "ended 1 Completed"], harness.Story());
    }

    [Fact]
    public void A_permanent_failure_blocks_until_a_rescan_or_a_request()
    {
        var harness = new SchedulerHarness().Start(Watched("a") with { RescanInterval = TimeSpan.FromHours(1) });
        harness.Executor.Last.Fail(EngineMessageCodes.StoreRebuildRequired);
        Assert.Null(Assert.Single(harness.Events.OfType<RunEnded>()).NextAttemptAt);
        harness.Watcher.Signal("a");
        harness.Clock.Advance(TimeSpan.FromMinutes(59));
        Assert.Single(harness.Executor.Runs);
        Assert.Equal(CollectionActivity.Blocked, harness.Status("a").Activity);
        harness.Clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(2, harness.Executor.Runs.Count);
        harness.Executor.Last.Fail(EngineMessageCodes.StoreRebuildRequired);
        harness.Request("a");
        Assert.Equal(3, harness.Executor.Runs.Count);
    }

    [Fact]
    public void A_collection_another_run_writes_to_is_tried_again_and_is_not_a_failure()
    {
        var harness = new SchedulerHarness().Start(Plain("a"));
        harness.Request("a");
        harness.Executor.Last.Busy();
        Assert.Equal(0, harness.Status("a").ConsecutiveFailures);
        harness.Seconds(15);
        harness.Executor.Last.Busy();
        harness.Seconds(29);
        Assert.Equal(2, harness.Executor.Runs.Count);
        harness.Seconds(1);
        harness.Executor.Last.Complete();
        Assert.Equal(
            ["queued 1 Manual", "started 1 #1", "ended 1 Busy", "started 1 #2", "ended 1 Busy", "started 1 #3", "ended 1 Completed"],
            harness.Story());
    }

    [Fact]
    public void A_source_that_is_gone_is_retried_and_watched_again()
    {
        var harness = new SchedulerHarness().Start(Watched("a"));
        harness.Executor.Last.SourceUnavailable();
        Assert.Equal(EngineMessageCodes.SourceUnavailable, harness.Status("a").LastErrorCode);
        Assert.Empty(harness.Watcher.Open);
        harness.Seconds(30);
        Assert.Single(harness.Watcher.Open);
        Assert.Equal(2, harness.Executor.Runs.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_source_that_is_gone_is_watched_again_also_when_another_source_failed_first(bool asFailure)
    {
        var harness = new SchedulerHarness().Start(Watched("a"));
        harness.Executor.Last.FailWithSourceUnavailable(EngineMessageCodes.SourceFolderUnreadable, asFailure);
        Assert.Equal(EngineMessageCodes.SourceFolderUnreadable, harness.Status("a").LastErrorCode);
        Assert.Empty(harness.Watcher.Open);
        harness.Seconds(30);
        Assert.Single(harness.Watcher.Open);
        Assert.Equal(2, harness.Executor.Runs.Count);
    }

    // ---- Pause, conditions, cancel, remove ----

    [Fact]
    public void A_pause_stops_the_run_and_it_continues_afterwards()
    {
        var harness = new SchedulerHarness().Start(Watched("a"));
        harness.Scheduler.Pause(Ref("a"));
        Assert.True(harness.Executor.Last.Token.IsCancellationRequested);
        Assert.Equal(CollectionActivity.Paused, harness.Status("a").Activity);
        harness.Watcher.Signal("a");
        harness.Clock.Advance(TimeSpan.FromDays(2));
        Assert.Single(harness.Executor.Runs);
        harness.Scheduler.Resume(Ref("a"));
        harness.Executor.Last.Complete();
        Assert.Equal(["queued 1 Startup", "started 1 #1", "ended 1 Paused", "started 1 #2", "ended 1 Completed"], harness.Story());
    }

    [Fact]
    public void A_request_ends_the_pause_of_its_collection()
    {
        var harness = new SchedulerHarness().Start(Plain("a"));
        harness.Scheduler.Pause(Ref("a"));
        harness.Request("a");
        Assert.Single(harness.Executor.Runs);
        Assert.Equal(CollectionActivity.Running, harness.Status("a").Activity);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_condition_holds_runs_back(bool stopRuns)
    {
        var battery = new RunSwitch("OnBattery");
        var harness = new SchedulerHarness(options => options with { Conditions = [battery], StopRunsOnCondition = stopRuns })
            .Start(Plain("a"), Plain("b"), Plain("c"));
        harness.Request("a");
        harness.Request("b", new RunRequestOptions { IgnoreConditions = true });
        battery.Set(false);
        Assert.Equal((stopRuns, false), (harness.Executor.Runs[0].Token.IsCancellationRequested, harness.Executor.Runs[1].Token.IsCancellationRequested));
        Assert.Equal(["OnBattery"], harness.Scheduler.GetStatus().BlockingConditions);
        harness.Executor.Runs[1].Complete();
        harness.Request("c");
        Assert.Equal(CollectionActivity.WaitingForConditions, harness.Status("c").Activity);
        Assert.Equal(2, harness.Executor.Runs.Count);
        battery.Set(true);
        Assert.Contains("c", harness.Executor.Order);
        Assert.Equal(stopRuns ? 4 : 3, harness.Executor.Runs.Count);
        Assert.Equal(["OnBattery", ""], harness.Events.OfType<RunConditionsChanged>().Select(e => string.Join(",", e.Blocking)));
    }

    [Fact]
    public void Runs_wait_until_the_user_is_inactive_for_a_while()
    {
        var clock = new ContextIndex.Engine.Testing.VirtualTimeProvider();
        using var activity = new UserActivityCondition(TimeSpan.FromMinutes(2), clock);
        var harness = new SchedulerHarness(options => options with { Conditions = [activity] }, clock).Start(Plain("a"));
        activity.ReportActivity();
        harness.Request("a");
        harness.Seconds(90);
        activity.ReportActivity();
        harness.Seconds(119);
        Assert.Empty(harness.Executor.Runs);
        harness.Seconds(1);
        Assert.Single(harness.Executor.Runs);
    }

    [Fact]
    public void A_condition_that_throws_holds_runs_back()
    {
        var harness = new SchedulerHarness(options => options with { Conditions = [new BrokenCondition()] }).Start(Plain("a"));
        harness.Request("a");
        Assert.Empty(harness.Executor.Runs);
        Assert.Equal(["Broken"], harness.Scheduler.GetStatus().BlockingConditions);
    }

    [Fact]
    public void Cancel_gives_up_the_running_and_the_waiting_run()
    {
        var harness = new SchedulerHarness(options => options with { MaxConcurrentRuns = 1 }).Start(Plain("a"), Plain("b"));
        harness.Request("a");
        harness.Request("a");
        harness.Request("b");
        Assert.True(harness.Scheduler.Cancel(Ref("b")));
        Assert.True(harness.Scheduler.Cancel(Ref("a")));
        Assert.False(harness.Scheduler.Cancel(Ref("a")));
        Assert.Single(harness.Executor.Runs);
        Assert.Equal(["queued 2 Manual", "ended 2 Cancelled"], harness.StoryOf("b"));
        Assert.Equal(["queued 1 Manual", "started 1 #1", "ended 1 Cancelled"], harness.StoryOf("a"));
        harness.Clock.Advance(TimeSpan.FromDays(1));
        Assert.Single(harness.Executor.Runs);
    }

    [Fact]
    public async Task Removing_a_collection_waits_for_its_run_and_forgets_it()
    {
        var store = new InMemoryScheduleStore();
        var harness = new SchedulerHarness(options => options with { Store = store }).Start(Watched("a"));
        Assert.Single(await store.LoadAsync());
        Assert.True(await harness.Scheduler.RemoveScheduleAsync(Ref("a")));
        Assert.True(harness.Executor.Last.Token.IsCancellationRequested);
        Assert.Empty(harness.Watcher.Open);
        Assert.Empty(await store.LoadAsync());
        Assert.Empty(harness.Scheduler.GetStatus().Collections);
        Assert.False(await harness.Scheduler.RemoveScheduleAsync(Ref("a")));
        Assert.Throws<ArgumentException>(() => harness.Request("a"));
        harness.Scheduler.SetSchedule(Plain("a"));
        harness.Request("a");
        Assert.Equal(2, harness.Executor.Runs.Count);
    }

    // ---- Consent ----

    [Fact]
    public void Without_consent_only_requested_runs_start()
    {
        var harness = new SchedulerHarness(options => options with { Consent = new SchedulerOptions().Consent }).Start(Watched("a"));
        Assert.Empty(harness.Executor.Runs);
        Assert.Equal(["queued 1 Startup", "ended 1 Declined"], harness.Story());
        harness.Request("a");
        Assert.Single(harness.Executor.Runs);
    }

    [Fact]
    public void A_run_waits_for_the_answer_without_taking_a_place()
    {
        var consent = new FakeConsent();
        var harness = new SchedulerHarness(options => options with { Consent = consent, MaxConcurrentRuns = 1 }).Start(Watched("a"), Plain("b"));
        Assert.Equal(CollectionActivity.AwaitingConsent, harness.Status("a").Activity);
        Assert.Equal((Ref("a"), RunTrigger.Startup), (consent.Questions[0].Proposal.Collection, consent.Questions[0].Proposal.Trigger));
        harness.Request("b");
        Assert.Equal(["b"], harness.Executor.Order);
        harness.Executor.Last.Complete();
        consent.Questions[0].Answer.SetResult(ConsentDecision.Approved);
        Assert.Equal(["b", "a"], harness.Executor.Order);

        // The approval covers the retry.
        harness.Executor.Last.Fail();
        harness.Seconds(30);
        Assert.Equal(3, harness.Executor.Runs.Count);
        Assert.Single(consent.Questions);
    }

    [Fact]
    public void A_declined_run_is_proposed_again_when_the_host_says_so_and_a_failing_port_declines()
    {
        var consent = new FakeConsent();
        var harness = new SchedulerHarness(options => options with { Consent = consent }).Start(Watched("a"));
        consent.Questions[0].Answer.SetResult(ConsentDecision.Declined(TimeSpan.FromHours(8)));
        harness.Clock.Advance(TimeSpan.FromHours(8) - TimeSpan.FromSeconds(1));
        Assert.Single(consent.Questions);
        harness.Seconds(1);
        consent.Questions[1].Answer.SetException(new InvalidOperationException());
        Assert.Equal(nameof(IRunConsent), Assert.Single(harness.Events.OfType<SchedulerPortFailed>()).Port);
        harness.Seconds(30);
        consent.Questions[2].Answer.SetResult(ConsentDecision.Declined());
        Assert.Equal(CollectionActivity.Idle, harness.Status("a").Activity);
        Assert.Empty(harness.Executor.Runs);
    }

    [Fact]
    public void A_request_answers_an_open_question()
    {
        var consent = new FakeConsent();
        var harness = new SchedulerHarness(options => options with { Consent = consent }).Start(Watched("a"));
        harness.Request("a");
        Assert.Single(harness.Executor.Runs);
        Assert.True(consent.Questions[0].Token.IsCancellationRequested);
        consent.Questions[0].Answer.TrySetResult(ConsentDecision.Declined());
        harness.Executor.Last.Complete();
        Assert.Equal(["queued 1 Startup", "started 1 #1", "ended 1 Completed"], harness.Story());
    }

    // ---- Lifecycle ----

    [Fact]
    public async Task Stopping_cancels_the_runs_waits_for_them_and_releases_everything()
    {
        var harness = new SchedulerHarness().Start(Watched("a"));
        await harness.StopAsync();
        Assert.True(harness.Executor.Last.Token.IsCancellationRequested);
        Assert.Equal(["queued 1 Startup", "started 1 #1", "ended 1 Stopped"], harness.Story());
        Assert.Empty(harness.Watcher.Open);
        Assert.Equal(0, harness.Clock.ActiveTimers);
        Assert.Throws<InvalidOperationException>(() => harness.Request("a"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => harness.Scheduler.RunAsync());
    }

    [Fact]
    public async Task Stopping_waits_for_a_run_that_takes_long_to_end()
    {
        var harness = new SchedulerHarness().Start(Plain("a"));
        harness.Executor.EndsOnCancel = false;
        harness.Request("a");
        var stopped = harness.StopAsync();

        // The only wait for a time in these tests: something must not happen.
        await Task.Delay(100, TestContext.Current.CancellationToken);
        Assert.False(stopped.IsCompleted);
        harness.Executor.Last.End(IndexRunState.Cancelled);
        await stopped;
        Assert.Equal("ended 1 Stopped", harness.Story()[^1]);
    }

    [Fact]
    public async Task A_schedule_store_that_cannot_be_read_ends_the_start()
    {
        var harness = new SchedulerHarness(options => options with { Store = new BrokenStore(failLoad: true) });
        await Assert.ThrowsAsync<IOException>(() => harness.Scheduler.RunAsync());
    }

    [Fact]
    public void A_state_that_cannot_be_saved_is_reported_and_the_runs_go_on()
    {
        var harness = new SchedulerHarness(options => options with { Store = new BrokenStore(failLoad: false) }).Start(Plain("a"));
        harness.Request("a");
        harness.Executor.Last.Complete();
        Assert.All(harness.Events.OfType<SchedulerPortFailed>(), failed => Assert.Equal((nameof(IScheduleStore), nameof(IOException)), (failed.Port, failed.ErrorCode)));
        Assert.NotEmpty(harness.Events.OfType<SchedulerPortFailed>());
        Assert.Equal("ended 1 Completed", harness.Story()[^1]);
    }

    private sealed class ReactingSink : IEngineEventSink
    {
        public List<EngineEvent> Seen { get; } = [];

        public Action<EngineEvent>? React { get; set; }

        public void Publish(EngineEvent engineEvent)
        {
            Seen.Add(engineEvent);
            React?.Invoke(engineEvent);
        }
    }

    private sealed class BrokenCondition : IRunCondition
    {
        public event EventHandler? Changed
        {
            add { }
            remove { }
        }

        public string Name => "Broken";

        public bool AllowsRuns => throw new InvalidOperationException();
    }

    private sealed class BrokenStore(bool failLoad) : IScheduleStore
    {
        public ValueTask<IReadOnlyList<ScheduleState>> LoadAsync(CancellationToken cancellationToken = default) =>
            failLoad ? throw new IOException() : new([]);

        public ValueTask SaveAsync(ScheduleState state, CancellationToken cancellationToken = default) => throw new IOException();

        public ValueTask RemoveAsync(CollectionRef collection, CancellationToken cancellationToken = default) => throw new IOException();
    }
}
