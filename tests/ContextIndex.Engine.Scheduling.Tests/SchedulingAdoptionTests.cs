// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0
using ContextIndex.Engine.Runs;
using ContextIndex.Engine.Scheduling.Watching;
using static ContextIndex.Engine.Scheduling.Tests.SchedulerHarness;

namespace ContextIndex.Engine.Scheduling.Tests;

/// <summary>Changes told by the host, change probes, the rescan interval from the start of a run and watched single files.</summary>
public sealed class SchedulingAdoptionTests
{
    // ---- NotifyChanged ----

    [Fact]
    public void Told_changes_are_debounced_and_need_consent()
    {
        var consent = new FakeConsent();
        var harness = new SchedulerHarness(options => options with { Consent = consent }).Start(Plain("a"));
        harness.Scheduler.NotifyChanged(Ref("a"));
        harness.Seconds(1);
        harness.Scheduler.NotifyChanged(Ref("a"));
        harness.Seconds(1.5);
        Assert.Empty(consent.Questions);
        harness.Seconds(0.5);
        var question = Assert.Single(consent.Questions);
        Assert.Equal(RunTrigger.Change, question.Proposal.Trigger);
        Assert.Empty(harness.Executor.Runs);
        question.Answer.SetResult(ConsentDecision.Declined());
        Assert.Empty(harness.Executor.Runs);
        Assert.Equal(["queued 1 Change", "ended 1 Declined"], harness.Story());
    }

    [Fact]
    public void Told_changes_that_never_stop_start_a_run_after_the_longest_delay_and_follow_a_running_one()
    {
        var harness = new SchedulerHarness().Start(Plain("a"));
        for (var second = 0; second < 60; second++)
        {
            harness.Scheduler.NotifyChanged(Ref("a"));
            harness.Seconds(1);
        }
        Assert.Single(harness.Executor.Runs);
        harness.Scheduler.NotifyChanged(Ref("a"));
        harness.Seconds(5);
        harness.Executor.Last.Complete();
        Assert.Equal(2, harness.Executor.Runs.Count);
    }

    [Fact]
    public void A_change_told_before_the_start_is_kept_and_an_unknown_collection_is_refused()
    {
        var harness = new SchedulerHarness();
        harness.Scheduler.SetSchedule(Plain("a"));
        harness.Scheduler.NotifyChanged(Ref("a"));
        Assert.Throws<ArgumentException>(() => harness.Scheduler.NotifyChanged(Ref("b")));
        harness.Start();
        harness.Seconds(2);
        Assert.Equal(RunTrigger.Change, Assert.Single(harness.Executor.Runs).Run.Trigger);
    }

    // ---- Change probe ----

    private static CollectionSchedule Probed(string id, FakeProbe probe, TimeSpan? poll = null) =>
        Plain(id) with { ChangeProbe = probe, ProbeInterval = poll };

    [Fact]
    public async Task An_unchanged_stamp_starts_no_run_and_proposes_nothing()
    {
        var store = new InMemoryScheduleStore();
        var probe = new FakeProbe();
        var first = new SchedulerHarness(options => options with { Store = store }).Start(Probed("a", probe));
        Assert.Equal(RunTrigger.Startup, Assert.Single(first.Executor.Runs).Run.Trigger);
        first.Executor.Last.Complete();
        await first.StopAsync();
        Assert.Equal(new ChangeStamp("1"), Assert.Single(await store.LoadAsync()).ChangeStamp);

        var consent = new FakeConsent();
        var second = new SchedulerHarness(options => options with { Store = store, Consent = consent })
            .Start(Probed("a", probe, TimeSpan.FromMinutes(1)) with { RescanInterval = TimeSpan.FromHours(1) });
        for (var i = 0; i < 5; i++)
        {
            second.Clock.Advance(TimeSpan.FromHours(1));
        }
        Assert.True(probe.Reads > 5);
        Assert.Empty(consent.Questions);
        Assert.Empty(second.Executor.Runs);
        Assert.All(second.Events.Events, e => Assert.IsType<RunSkippedUnchanged>(e));
        Assert.Equal(CollectionActivity.Idle, second.Status("a").Activity);
        await second.StopAsync();
    }

    [Fact]
    public async Task A_stamp_that_changed_while_the_scheduler_was_away_is_caught_up_at_the_start()
    {
        var store = new InMemoryScheduleStore();
        var probe = new FakeProbe();
        var first = new SchedulerHarness(options => options with { Store = store }).Start(Probed("a", probe));
        first.Executor.Last.Complete();
        await first.StopAsync();

        probe.Value = "2";
        var consent = new FakeConsent();
        var second = new SchedulerHarness(options => options with { Store = store, Consent = consent }).Start(Probed("a", probe));
        Assert.Equal(RunTrigger.Startup, Assert.Single(consent.Questions).Proposal.Trigger);
        consent.Questions[0].Answer.SetResult(ConsentDecision.Approved);
        second.Executor.Last.Complete();
        await second.StopAsync();
        Assert.Equal(new ChangeStamp("2"), Assert.Single(await store.LoadAsync()).ChangeStamp);
    }

    [Fact]
    public void A_poll_notes_a_new_stamp_once_and_a_declined_one_is_proposed_again_by_the_rescan()
    {
        var probe = new FakeProbe();
        var consent = new FakeConsent();
        var harness = new SchedulerHarness(options => options with { Consent = consent })
            .Start(Probed("a", probe, TimeSpan.FromMinutes(1)) with { RescanInterval = TimeSpan.FromHours(1) });
        consent.Questions[0].Answer.SetResult(ConsentDecision.Approved);
        harness.Executor.Last.Complete();

        probe.Value = "2";
        harness.Seconds(60);
        harness.Seconds(2);
        Assert.Equal(RunTrigger.Change, consent.Questions[1].Proposal.Trigger);
        consent.Questions[1].Answer.SetResult(ConsentDecision.Declined());
        for (var i = 0; i < 10; i++)
        {
            harness.Seconds(60);
        }
        Assert.Equal(2, consent.Questions.Count);
        harness.Clock.Advance(TimeSpan.FromHours(1));
        Assert.Equal(RunTrigger.Rescan, consent.Questions[2].Proposal.Trigger);
    }

    [Fact]
    public void A_change_while_a_run_works_is_seen_after_it_and_the_run_for_it_is_tried_again()
    {
        var probe = new FakeProbe();
        var harness = new SchedulerHarness().Start(Probed("a", probe, TimeSpan.FromMinutes(1)));
        probe.Value = "2";
        harness.Seconds(600);
        Assert.Single(harness.Executor.Runs);
        harness.Executor.Last.Complete();
        harness.Seconds(0);
        harness.Seconds(60);
        harness.Seconds(2);
        Assert.Equal(2, harness.Executor.Runs.Count);
        harness.Executor.Last.Fail();
        harness.Seconds(30);
        Assert.Equal(3, harness.Executor.Runs.Count);
    }

    [Fact]
    public async Task A_watched_folder_with_a_probe_is_read_at_the_start_only_when_the_stamp_is_new()
    {
        var store = new InMemoryScheduleStore();
        await store.SaveAsync(new ScheduleState(Ref("a")) { ChangeStamp = new ChangeStamp("1") });
        var probe = new FakeProbe();
        var harness = new SchedulerHarness(options => options with { Store = store }).Start(Watched("a") with { ChangeProbe = probe });
        Assert.Empty(harness.Executor.Runs);
        harness.Watcher.Signal("a");
        harness.Seconds(2);
        Assert.Single(harness.Executor.Runs);
    }

    [Fact]
    public void A_probe_that_fails_is_reported_and_does_not_hold_back_a_due_run()
    {
        var probe = new FakeProbe { Failure = new IOException() };
        var harness = new SchedulerHarness().Start(Probed("a", probe));
        Assert.Single(harness.Executor.Runs);
        Assert.All(harness.Events.OfType<SchedulerPortFailed>(), failed => Assert.Equal(nameof(IChangeProbe), failed.Port));
        harness.Executor.Last.Complete();
        Assert.Equal(CollectionActivity.Idle, harness.Status("a").Activity);
    }

    [Fact]
    public async Task A_probe_that_does_not_answer_does_not_hold_the_stop()
    {
        var probe = new FakeProbe { Hangs = true };
        var harness = new SchedulerHarness().Start(Probed("a", probe));
        await harness.StopAsync();
        Assert.Empty(harness.Executor.Runs);
    }

    [Fact]
    public void Removing_a_probe_that_does_not_answer_keeps_the_read_of_the_folders()
    {
        var harness = new SchedulerHarness().Start(Watched("a") with { ChangeProbe = new FakeProbe { Hangs = true } });
        Assert.Empty(harness.Executor.Runs);
        harness.Scheduler.SetSchedule(Watched("a"));
        Assert.Equal(RunTrigger.Startup, Assert.Single(harness.Executor.Runs).Run.Trigger);
    }

    // ---- Rescan interval ----

    [Theory]
    [InlineData(false, 60)]
    [InlineData(true, 40)]
    public void The_rescan_interval_counts_from_the_end_unless_from_the_start_is_chosen(bool fromStart, int dueAfterEnd)
    {
        var harness = new SchedulerHarness().Start(
            Plain("a") with { RescanInterval = TimeSpan.FromMinutes(60), RescanFromRunStart = fromStart, RunAtStart = true });
        harness.Executor.Last.Complete();
        harness.Clock.Advance(TimeSpan.FromMinutes(60));
        harness.Clock.Advance(TimeSpan.FromMinutes(20));
        harness.Executor.Last.Complete();
        harness.Clock.Advance(TimeSpan.FromMinutes(dueAfterEnd) - TimeSpan.FromSeconds(1));
        var before = harness.Executor.Runs.Count;
        harness.Seconds(1);
        Assert.Equal(before + 1, harness.Executor.Runs.Count);
    }

    [Theory]
    [InlineData(false, 60)]
    [InlineData(true, 40)]
    public async Task The_start_of_the_last_run_survives_a_restart(bool fromStart, int dueAfterRestart)
    {
        var store = new InMemoryScheduleStore();
        var clock = new ContextIndex.Engine.Testing.VirtualTimeProvider();
        var schedule = Plain("a") with { RescanInterval = TimeSpan.FromMinutes(60), RescanFromRunStart = fromStart };
        // With an interval and no earlier run, a rescan is due at once.
        var first = new SchedulerHarness(options => options with { Store = store }, clock).Start(schedule);
        clock.Advance(TimeSpan.FromMinutes(20));
        first.Executor.Last.Complete();
        await first.StopAsync();

        var second = new SchedulerHarness(options => options with { Store = store }, clock).Start(schedule);
        clock.Advance(TimeSpan.FromMinutes(dueAfterRestart) - TimeSpan.FromSeconds(1));
        Assert.Empty(second.Executor.Runs);
        second.Seconds(1);
        Assert.Single(second.Executor.Runs);
    }

    // ---- Watched files ----

    [Fact]
    public void Only_the_named_files_of_a_folder_matter()
    {
        var root = FolderPath("named");
        var filter = new ChangeFilter(new WatchFolder(root) { FileNames = ["book.db"], Extensions = [".md"] });
        Assert.True(filter.FileMatters(Path.Combine(root, "book.db")));
        Assert.False(filter.FileMatters(Path.Combine(root, "other.db")));
        Assert.False(filter.FileMatters(Path.Combine(root, "notes.md")));
        Assert.False(filter.FileMatters(Path.Combine(root, "sub", "book.db")));
        Assert.False(filter.FolderMatters(Path.Combine(root, "sub")));
    }

    [Theory]
    [InlineData("")]
    [InlineData("..")]
    [InlineData("sub/book.db")]
    public void A_watched_file_is_a_name_without_a_path(string name)
    {
        var folder = new WatchFolder(FolderPath("named")) { FileNames = [name] };
        Assert.Throws<ArgumentException>(() => new ChangeFilter(folder));
        Assert.Throws<ArgumentException>(
            () => new SchedulerHarness().Scheduler.SetSchedule(Plain("a") with { WatchedFolders = [folder] }));
    }

    [Fact]
    public async Task The_watcher_ignores_siblings_of_a_named_file()
    {
        using var folder = new TemporaryFolder();
        var signals = new System.Collections.Concurrent.ConcurrentQueue<ChangeSignal>();
        using var watch = new FileSystemChangeWatcher().Watch(
            new WatchFolder(folder.Path) { FileNames = ["book.txt"] }, signals.Enqueue);
        File.WriteAllText(Path.Combine(folder.Path, "other.txt"), "a");
        Directory.CreateDirectory(Path.Combine(folder.Path, "sub"));
        File.WriteAllText(Path.Combine(folder.Path, "sub", "book.txt"), "a");
        await Task.Delay(TimeSpan.FromSeconds(1), TestContext.Current.CancellationToken);
        Assert.Empty(signals);

        // Saved as editors do: written beside it, then renamed onto it.
        File.WriteAllText(Path.Combine(folder.Path, "book.tmp"), "b");
        File.Move(Path.Combine(folder.Path, "book.tmp"), Path.Combine(folder.Path, "book.txt"));
        for (var i = 0; i < 100 && signals.IsEmpty; i++)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(100), TestContext.Current.CancellationToken);
        }
        Assert.NotEmpty(signals);
    }
}

internal sealed class FakeProbe : IChangeProbe
{
    public string Value { get; set; } = "1";

    public Exception? Failure { get; set; }

    public bool Hangs { get; set; }

    public int Reads { get; private set; }

    public ValueTask<ChangeStamp> ReadAsync(CollectionRef collection, CancellationToken cancellationToken = default)
    {
        Reads++;
        if (Hangs)
        {
            return new(new TaskCompletionSource<ChangeStamp>().Task);
        }
        return Failure is null ? new(new ChangeStamp(Value)) : throw Failure;
    }
}
