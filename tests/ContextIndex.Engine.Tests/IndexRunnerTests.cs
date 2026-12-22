// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Diagnostics;
using ContextIndex.Engine.Events;
using ContextIndex.Engine.Runs;
using ContextIndex.Engine.Testing;

namespace ContextIndex.Engine.Tests;

/// <summary>Creates in-memory journals; the same storage name is the same journal.</summary>
public sealed class InMemoryRunJournalFactory : IRunJournalFactory
{
    private readonly Dictionary<string, InMemoryRunJournal> _journals = new(StringComparer.Ordinal);

    public IRunJournal Create(string storage)
    {
        if (!_journals.TryGetValue(storage, out var journal))
        {
            _journals[storage] = journal = new InMemoryRunJournal();
        }
        return journal;
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

public sealed class InMemoryRunJournalContractTests : RunJournalContractTests<InMemoryRunJournalFactory>;

/// <summary>Timing events, the write timeout and the check whether the process of a run still lives.</summary>
public sealed class IndexRunnerTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Pieces_of_a_stage_add_up_to_one_event_per_run()
    {
        var time = new ManualTime();
        var events = new RecordingEventSink();
        var journal = new InMemoryRunJournal();
        var outcome = await new IndexRunner(journal, new IndexRunnerOptions { Events = events, TimeProvider = time }).RunAsync(
            "collection", null, (context, _) =>
            {
                for (var i = 1; i <= 2; i++)
                {
                    using var write = context.Measure(EngineStage.Write);
                    using var embed = context.Measure(EngineStage.Embed);
                    time.Advance(TimeSpan.FromSeconds(i));
                    write.Count = i;
                    embed.Count = 10 * i;
                }
                time.Advance(TimeSpan.FromSeconds(4));
                throw new InvalidOperationException();
            }, Ct);

        Assert.Equal(IndexRunState.Failed, outcome.Run.State);
        Assert.Equal(TimeSpan.FromSeconds(7), outcome.Run.Duration);
        Assert.Equal(
            [
                new StageMeasured(EngineStage.Embed, TimeSpan.FromSeconds(3), 30, MeasuredUnit.Chunks) { RunId = outcome.Run.Id },
                new StageMeasured(EngineStage.Write, TimeSpan.FromSeconds(3), 3, MeasuredUnit.Documents) { RunId = outcome.Run.Id },
                new IndexRunFinished(outcome.Run.Id, IndexRunState.Failed, TimeSpan.FromSeconds(7))
                {
                    ReasonCode = nameof(InvalidOperationException),
                },
            ],
            events.Events);
        Assert.Equal(2, outcome.Run.Stages.Count);
    }

    [Fact]
    public async Task A_timeout_inside_the_work_is_a_failure_not_a_cancellation()
    {
        var outcome = await new IndexRunner(new InMemoryRunJournal()).RunAsync(
            "collection", null, (_, _) => throw new OperationCanceledException(), Ct);
        Assert.Equal(IndexRunState.Failed, outcome.Run.State);
        Assert.Equal(nameof(OperationCanceledException), outcome.Run.ReasonCode);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_journal_that_hangs_does_not_hang_the_run(bool blocksTheThread)
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var triedAgain = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var journal = new FaultyRunJournal(new InMemoryRunJournal())
        {
            BeforeFinish = (call, _) =>
            {
                if (call == 2)
                {
                    triedAgain.SetResult();
                }
                if (blocksTheThread)
                {
                    release.Task.Wait(CancellationToken.None);
                }
                return release.Task;
            },
        };
        var options = new IndexRunnerOptions { JournalWriteTimeout = TimeSpan.FromMilliseconds(50) };
        var outcome = await new IndexRunner(journal, options).RunAsync("collection", null, (_, _) => ValueTask.CompletedTask, Ct);
        // The time of an attempt also runs while it waits for a thread, so the run can end before the second attempt has started.
        await triedAgain.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        release.SetResult();
        Assert.Equal(IndexRunState.Completed, outcome.Run.State);
        Assert.IsType<TimeoutException>(outcome.JournalException);
        Assert.Equal(2, journal.Finishes);
    }

    [Fact]
    public async Task A_run_of_a_process_that_really_ended_is_interrupted()
    {
        using var process = Process.Start(new ProcessStartInfo("dotnet", "--version")
        {
            RedirectStandardOutput = true,
            UseShellExecute = false,
        })!;
        var owner = RunOwner.Format(process.Id, process.StartTime.ToUniversalTime());
        await process.StandardOutput.ReadToEndAsync(Ct);
        await process.WaitForExitAsync(Ct);
        Assert.False(RunOwner.IsAlive(owner));

        var journal = new InMemoryRunJournal();
        var run = new IndexRun { Id = Guid.NewGuid(), CollectionId = "collection", Owner = owner, StartedAt = DateTimeOffset.UtcNow };
        await journal.StartAsync(run, Ct);
        Assert.Equal(run.Id, Assert.Single(await new IndexRunner(journal).RecoverStaleRunsAsync(Ct)).Id);
    }

    [Fact]
    public void Only_a_process_that_certainly_ended_counts_as_dead()
    {
        Assert.True(RunOwner.IsAlive(RunOwner.Current));
        // The process id was given to another process.
        using var current = Process.GetCurrentProcess();
        Assert.False(RunOwner.IsAlive(RunOwner.Format(current.Id, current.StartTime.ToUniversalTime().AddHours(-1))));
        Assert.True(RunOwner.IsAlive("another-computer:1:1"));
        Assert.True(RunOwner.IsAlive("a host's own format"));
        Assert.DoesNotContain(Environment.MachineName, RunOwner.Current, StringComparison.OrdinalIgnoreCase);
    }

    private sealed class ManualTime : TimeProvider
    {
        private long _ticks = new DateTime(2026, 12, 19, 0, 0, 0, DateTimeKind.Utc).Ticks;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => _ticks;

        public override DateTimeOffset GetUtcNow() => new(_ticks, TimeSpan.Zero);

        public void Advance(TimeSpan by) => _ticks += by.Ticks;
    }
}
