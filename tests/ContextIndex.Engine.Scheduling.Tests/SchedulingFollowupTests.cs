// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0
using ContextIndex.Engine.Indexing;
using ContextIndex.Engine.Runs;
using static ContextIndex.Engine.Scheduling.Tests.SchedulerHarness;

namespace ContextIndex.Engine.Scheduling.Tests;

/// <summary>The stamp read after a run, the event of a skipped run and partial results the host accepts.</summary>
public sealed class SchedulingFollowupTests
{
    private static readonly TimeSpan Hour = TimeSpan.FromHours(1);

    // ---- ReadStampAfterRun ----

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_saved_stamp_is_the_one_before_the_run_or_on_request_after_it(bool after)
    {
        var store = new InMemoryScheduleStore();
        var probe = new FakeProbe();
        var harness = new SchedulerHarness(options => options with { Store = store })
            .Start(Plain("a") with { ChangeProbe = probe, ProbeInterval = TimeSpan.FromSeconds(10), ReadStampAfterRun = after });
        probe.Value = "2"; // The run writes to the source it reads.
        harness.Executor.Last.Complete();
        harness.Seconds(20);
        Assert.Equal(after ? 1 : 2, harness.Executor.Runs.Count);
        if (!after)
        {
            harness.Executor.Last.Complete();
        }
        await harness.StopAsync();
        Assert.Equal(new ChangeStamp("2"), Assert.Single(await store.LoadAsync()).ChangeStamp);
    }

    [Fact]
    public void A_stamp_that_cannot_be_read_after_the_run_leaves_the_one_before()
    {
        var probe = new FakeProbe();
        var harness = new SchedulerHarness()
            .Start(Plain("a") with { ChangeProbe = probe, RescanInterval = Hour, ReadStampAfterRun = true });
        probe.Failure = new IOException();
        harness.Executor.Last.Complete();
        Assert.Contains(harness.Events.Events, e => e is SchedulerPortFailed { Port: nameof(IChangeProbe) });
        probe.Failure = null;
        harness.Seconds(Hour.TotalSeconds);
        Assert.Single(harness.Executor.Runs);
        Assert.Contains(harness.Events.Events, e => e is RunSkippedUnchanged);
    }

    // ---- The proposal of a run that waited for a requested one ----

    [Theory]
    [InlineData("1")]
    [InlineData("2")]
    public void A_startup_run_proposed_after_a_requested_run_says_when_it_was_wanted_and_the_stamps(string late)
    {
        var probe = new LateProbe();
        var consent = new FakeConsent();
        var harness = new SchedulerHarness(options => options with { Consent = consent })
            .Start(Plain("a") with { ChangeProbe = probe });
        var started = harness.Clock.GetUtcNow();
        harness.Request("a");
        harness.Seconds(5);
        probe.First.SetResult(new ChangeStamp(late)); // The answer of the start comes while the requested run works.
        Assert.Empty(consent.Questions);
        harness.Seconds(60);
        harness.Executor.Last.Complete();

        var proposal = Assert.Single(consent.Questions).Proposal;
        Assert.Equal(RunTrigger.Startup, proposal.Trigger);
        Assert.Equal(started, proposal.WantedAt);
        Assert.Equal(started + TimeSpan.FromSeconds(65), proposal.LastCompletedAt);
        Assert.Equal(new ChangeStamp("1"), proposal.CompletedStamp);
        Assert.Equal(new ChangeStamp(late), proposal.LatestStamp);
    }

    /// <summary>The first answer comes when the test gives it, the later ones at once.</summary>
    private sealed class LateProbe : IChangeProbe
    {
        private int _reads;

        public TaskCompletionSource<ChangeStamp> First { get; } = new();

        public ValueTask<ChangeStamp> ReadAsync(CollectionRef collection, CancellationToken cancellationToken = default) =>
            _reads++ == 0 ? new(First.Task) : new(new ChangeStamp("1"));
    }

    // ---- RunSkippedUnchanged ----

    [Fact]
    public async Task A_rescan_and_a_start_with_an_unchanged_stamp_publish_that_nothing_changed_and_polls_do_not()
    {
        var store = new InMemoryScheduleStore();
        var probe = new FakeProbe();
        var schedule = Plain("a") with { ChangeProbe = probe, RescanInterval = Hour };
        var first = new SchedulerHarness(options => options with { Store = store }).Start(schedule);
        first.Executor.Last.Complete();
        Assert.DoesNotContain(first.Events.Events, e => e is RunSkippedUnchanged);
        first.Seconds(Hour.TotalSeconds);
        Assert.Equal(RunTrigger.Rescan, Assert.Single(first.Events.Events.OfType<RunSkippedUnchanged>()).Trigger);
        await first.StopAsync();

        var second = new SchedulerHarness(options => options with { Store = store })
            .Start(schedule with { RescanInterval = null, ProbeInterval = TimeSpan.FromSeconds(10) });
        second.Seconds(30);
        var skipped = Assert.Single(second.Events.Events.OfType<RunSkippedUnchanged>());
        Assert.Equal((Ref("a"), RunTrigger.Startup), (skipped.Collection, skipped.Trigger));
        Assert.Empty(second.Executor.Runs);
    }

    // ---- AcceptPartialResult ----

    [Fact]
    public void An_accepted_partial_result_completes_the_run_and_is_not_tried_again()
    {
        var harness = new SchedulerHarness().Start(Plain("a") with { AcceptPartialResult = _ => true });
        harness.Request("a");
        harness.Executor.Last.Fail();
        harness.Seconds(Hour.TotalSeconds);
        Assert.Single(harness.Executor.Runs);
        var ended = Assert.Single(harness.Events.Events.OfType<RunEnded>());
        Assert.Equal((RunOutcome.Completed, EngineMessageCodes.StoreBusy), (ended.Outcome, ended.ReasonCode));
        Assert.Null(ended.NextAttemptAt);
        Assert.Equal(0, harness.Status("a").ConsecutiveFailures);
        Assert.NotNull(harness.Status("a").LastCompletedAt);
    }

    [Fact]
    public void A_refused_result_a_thrown_run_and_a_failing_predicate_are_tried_again()
    {
        var asked = new List<IndexRunResult>();
        var throws = false;
        var harness = new SchedulerHarness().Start(Plain("a") with
        {
            AcceptPartialResult = result =>
            {
                asked.Add(result);
                return throws ? throw new InvalidOperationException() : false;
            },
        });
        harness.Request("a");
        harness.Executor.Last.Fail();
        harness.Seconds(30);
        harness.Executor.Last.Throw(new IOException());
        Assert.Single(asked);
        harness.Seconds(60);
        throws = true;
        harness.Executor.Last.Fail();
        Assert.Contains(harness.Events.Events, e => e is SchedulerPortFailed { Port: nameof(CollectionSchedule.AcceptPartialResult) });
        Assert.Equal(3, harness.Status("a").ConsecutiveFailures);
        harness.Seconds(120);
        Assert.Equal(4, harness.Executor.Runs.Count);
    }

    [Fact]
    public void An_accepted_result_with_a_missing_source_renews_the_watches_without_another_run()
    {
        var harness = new SchedulerHarness().Start(Watched("a") with { AcceptPartialResult = _ => true });
        harness.Executor.Last.SourceUnavailable();
        harness.Seconds(Hour.TotalSeconds);
        Assert.Single(harness.Executor.Runs);
        Assert.Equal(2, harness.Watcher.Attempts);
        Assert.Single(harness.Watcher.Open);
        Assert.DoesNotContain(harness.Events.Events, e => e is WatchingChanged);
    }

    [Fact]
    public void A_folder_that_comes_back_after_an_accepted_result_starts_a_run()
    {
        var harness = new SchedulerHarness().Start(Watched("a") with { AcceptPartialResult = _ => true });
        harness.Watcher.Broken.Add("a");
        harness.Executor.Last.SourceUnavailable();
        harness.Seconds(1);
        Assert.Single(harness.Status("a").UnwatchedFolders);
        harness.Watcher.Broken.Remove("a");
        harness.Seconds(600);
        Assert.Equal(2, harness.Executor.Runs.Count);
        Assert.Equal(RunTrigger.Change, harness.Executor.Last.Run.Trigger);
    }
}
