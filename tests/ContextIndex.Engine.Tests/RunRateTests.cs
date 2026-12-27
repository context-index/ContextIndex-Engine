// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Events;
using ContextIndex.Engine.Runs;

namespace ContextIndex.Engine.Tests;

/// <summary>The rate and the time left of a run, and the names of lock files that a host chooses.</summary>
public sealed class RunRateTests
{
    private sealed class Clock : TimeProvider
    {
        public long Now;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => Now;

        public void Pass(int seconds) => Now += TimeSpan.FromSeconds(seconds).Ticks;
    }

    [Fact]
    public void The_rate_leaves_out_pauses_and_the_time_left_needs_a_final_total()
    {
        var clock = new Clock();
        var monitor = new IndexRunMonitor { TimeProvider = clock };
        var reporter = monitor.Start(Guid.NewGuid(), "docs");
        StageProgress Parse() => monitor.GetSnapshot().Find(EngineStage.Parse)!;
        reporter.BeginStage(EngineStage.Parse);
        reporter.SetTotal(EngineStage.Parse, 100, isFinal: false);
        Assert.Null(Parse().UnitsPerSecond);
        clock.Pass(5);
        reporter.Advance(EngineStage.Parse, 10);
        Assert.Equal((2.0, null), (Parse().UnitsPerSecond, Parse().TimeLeft));
        reporter.SetTotal(EngineStage.Parse, 100);
        Assert.Equal(TimeSpan.FromSeconds(45), Parse().TimeLeft);

        reporter.SetPaused(true);
        Assert.Null(Parse().TimeLeft);
        clock.Pass(1000);
        reporter.SetPaused(false);
        clock.Pass(5);
        reporter.Advance(EngineStage.Parse, 30);
        Assert.Equal((4.0, TimeSpan.FromSeconds(15)), (Parse().UnitsPerSecond, Parse().TimeLeft));

        reporter.End(RunProgressState.Completed);
        Assert.Null(Parse().TimeLeft);
    }

    [Fact]
    public void A_recount_lowers_the_done_units_and_is_no_work()
    {
        var clock = new Clock();
        var monitor = new IndexRunMonitor { TimeProvider = clock };
        var reporter = monitor.Start(Guid.NewGuid(), "docs");
        StageProgress Parse() => monitor.GetSnapshot().Find(EngineStage.Parse)!;
        reporter.BeginStage(EngineStage.Parse);
        reporter.SetTotal(EngineStage.Parse, 100);
        clock.Pass(5);
        reporter.Advance(EngineStage.Parse, 50);

        reporter.Recount(EngineStage.Parse, 20);
        Assert.Equal((20L, 10.0, TimeSpan.FromSeconds(8)), (Parse().Done, Parse().UnitsPerSecond!.Value, Parse().TimeLeft!.Value));

        clock.Pass(5);
        reporter.Advance(EngineStage.Parse, 10);
        Assert.Equal((30L, 6.0), (Parse().Done, Parse().UnitsPerSecond!.Value));
        Assert.Throws<ArgumentOutOfRangeException>(() => reporter.Advance(EngineStage.Parse, -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => reporter.Recount(EngineStage.Parse, -1));

        reporter.End(RunProgressState.Completed);
        reporter.Recount(EngineStage.Parse, 1);
        Assert.Equal(30, Parse().Done);
    }

    [Fact]
    public async Task A_host_chooses_the_name_of_the_lock_file()
    {
        var folder = Directory.CreateTempSubdirectory("engine-lease-").FullName;
        try
        {
            var lease = new FileWriteLease(folder) { FileName = (store, collection) => "host.lock" };
            var first = await lease.TryAcquireAsync("a", "b", TestContext.Current.CancellationToken);
            await using (first.Lease)
            {
                Assert.True(File.Exists(Path.Combine(folder, "host.lock")));
                var other = await new FileWriteLease(folder) { FileName = (_, _) => "host.lock" }.TryAcquireAsync("c", "d", TestContext.Current.CancellationToken);
                Assert.Null(other.Lease);
            }
            foreach (var bad in new[] { "", "..", "../x", "a/b", "a\\b", "x.", ".hidden", new string('a', 101) })
            {
                await Assert.ThrowsAsync<ArgumentException>(
                    async () => await new FileWriteLease(folder) { FileName = (_, _) => bad }.TryAcquireAsync("a", "b", TestContext.Current.CancellationToken));
            }
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
