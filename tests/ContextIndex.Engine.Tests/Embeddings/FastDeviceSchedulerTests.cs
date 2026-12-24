// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Embeddings;
using ContextIndex.Engine.Testing;

// The runs get the token of the test through the property Token, which the analyzer does not follow.
#pragma warning disable xUnit1069

namespace ContextIndex.Engine.Tests.Embeddings;

/// <summary>
/// <see cref="EmbeddingSchedulers.FastDevices"/>: the plan, and its decisions in a simulated run (one thread, a clock of the test, so every result is
/// exact).
/// </summary>
public sealed class FastDeviceSchedulerTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // The plan.

    private static async Task<string?> PlanAsync(IEmbeddingScheduler scheduler, long pending, params (string Id, double? Speed)[] devices)
    {
        var plan = await scheduler.PlanAsync(
            new("model", pending, [.. devices.Select(device => new EmbeddingPoolDevice(device.Id, new(EmbeddingDeviceKind.Gpu)) { PassagesPerSecond = device.Speed })]), Token);
        return plan is null ? null : string.Join(", ", plan.Devices.Select(device => device.DeviceId));
    }

    [Fact]
    public async Task A_plan_leaves_out_what_was_much_slower_and_begins_with_the_fastest_device()
    {
        var scheduler = EmbeddingSchedulers.FastDevices();
        Assert.Equal("gpu", await PlanAsync(scheduler, 1_000, ("cpu", 51), ("gpu", 464)));
        Assert.Equal("gpu, cpu", await PlanAsync(scheduler, 1_000, ("cpu", 51), ("gpu", 64)));
        Assert.Equal("b, a, never", await PlanAsync(scheduler, 1_000, ("never", null), ("a", 50), ("slow", 5), ("b", 100)));
    }

    [Fact]
    public async Task A_stored_speed_near_the_limit_leaves_the_decision_to_the_run()
    {
        // 0.3 of 100, and a fifth less than that: a stored speed says nothing about its noise.
        Assert.Equal("fast, slow", await PlanAsync(EmbeddingSchedulers.FastDevices(), 1_000, ("fast", 100), ("slow", 25.1)));
        Assert.Equal("fast", await PlanAsync(EmbeddingSchedulers.FastDevices(), 1_000, ("fast", 100), ("slow", 24.9)));
        Assert.Equal("fast", await PlanAsync(EmbeddingSchedulers.FastDevices(0.9), 1_000, ("fast", 100), ("slow", 74)));
        Assert.Equal("fast, slow", await PlanAsync(EmbeddingSchedulers.FastDevices(0.9), 1_000, ("fast", 100), ("slow", 76)));
    }

    [Fact]
    public async Task Without_stored_speeds_every_device_takes_part_in_the_given_order()
    {
        Assert.Equal("b, a, c", await PlanAsync(EmbeddingSchedulers.FastDevices(), 1_000_000, ("b", null), ("a", 0), ("c", double.NaN)));
    }

    [Fact]
    public async Task A_long_run_tries_slow_devices_again()
    {
        var scheduler = EmbeddingSchedulers.FastDevices();
        Assert.Equal("gpu", await PlanAsync(scheduler, 59_999, ("cpu", 10), ("gpu", 100)));
        Assert.Equal("gpu, cpu", await PlanAsync(scheduler, 60_000, ("cpu", 10), ("gpu", 100)));
    }

    [Fact]
    public async Task A_device_that_cannot_run_the_model_neither_works_nor_counts_as_the_fastest()
    {
        var problem = new EngineMessage(EngineMessageCodes.EmbeddingDeviceUnavailable);
        EmbeddingPoolDevice broken = new("broken", new(EmbeddingDeviceKind.Gpu)) { PassagesPerSecond = 1_000, Problem = problem };
        EmbeddingPoolDevice cpu = new("cpu", new(EmbeddingDeviceKind.Cpu)) { PassagesPerSecond = 10 };
        var plan = await EmbeddingSchedulers.FastDevices().PlanAsync(new("model", 100, [broken, cpu]), Token);
        Assert.NotNull(plan);
        Assert.Equal("cpu", Assert.Single(plan.Devices).DeviceId);
        Assert.True(plan.RepeatLastBatches);
        Assert.Null(plan.BatchTexts);
        Assert.Null(await EmbeddingSchedulers.FastDevices().PlanAsync(new("model", 100, [broken]), Token));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(-0.5)]
    [InlineData(double.NaN)]
    public void The_share_is_between_zero_and_one(double minShare) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => EmbeddingSchedulers.FastDevices(minShare));

    // The decisions during a run.

    [Fact]
    public void A_slow_device_does_not_make_the_run_slower_than_the_fast_one_alone()
    {
        // As measured with a real GPU: the processor also slows the fast device down while it computes.
        Simulation New(params string[] ids)
        {
            var simulation = new Simulation(256, ids);
            simulation["gpu"].Speed = () => simulation.IsBusy("cpu") ? 180 : 464;
            if (ids.Length > 1)
            {
                simulation["cpu"].Speed = () => 45;
            }
            return simulation;
        }

        var alone = New("gpu").Run(20_000, EmbeddingSchedulers.AllDevices);
        var all = New("gpu", "cpu").Run(20_000, EmbeddingSchedulers.AllDevices);
        var simulated = New("gpu", "cpu");
        var fast = simulated.Run(20_000);

        Assert.True(all > alone * 1.8, $"{all} against {alone}");
        Assert.True(fast < alone * 1.1, $"{fast} against {alone}");
        // One batch to warm up and three to judge, all of them small.
        Assert.Equal([32, 32, 32, 32], simulated["cpu"].Batches.Take(4).Select(batch => batch.Texts));
        Assert.InRange(simulated["cpu"].Batches.Count, 4, 5);
    }

    [Fact]
    public void Devices_of_similar_speed_both_work()
    {
        var simulation = new Simulation(64, "a", "b");
        simulation["a"].Speed = () => 100;
        simulation["b"].Speed = () => 70;
        var seconds = simulation.Run(10_000);
        Assert.InRange(seconds, 10_000 / 170.0, 10_000 / 170.0 * 1.05);
        Assert.InRange(simulation["b"].Texts, 3_900, 4_300);
    }

    [Theory]
    [InlineData(30, false)]
    [InlineData(29, false)] // the lead is within the noise of 5 %
    [InlineData(28, true)]
    public void A_device_is_left_out_only_when_the_lead_is_more_than_the_noise(double speed, bool leftOut)
    {
        var simulation = new Simulation(32, "fast", "slow");
        simulation["fast"].Speed = () => 100;
        simulation["slow"].Speed = () => speed;
        simulation.Run(3_200);
        var busy = simulation["slow"].Batches.Sum(batch => batch.Seconds) / simulation.Seconds;
        if (leftOut)
        {
            Assert.InRange(busy, 0, 0.25);
        }
        else
        {
            Assert.InRange(busy, 0.9, 1);
        }
    }

    [Fact]
    public void A_narrow_lead_needs_all_batches_to_agree()
    {
        // The middle of the slow device is 27, a lead of 11 %, but every third batch is fast.
        var simulation = new Simulation(32, "fast", "uneven");
        simulation["fast"].Speed = () => 100;
        simulation["uneven"].Speed = () => simulation["uneven"].Batches.Count % 3 == 0 ? 60 : 27;
        simulation.Run(6_400);
        Assert.InRange(simulation["uneven"].Batches.Sum(batch => batch.Seconds) / simulation.Seconds, 0.9, 1);
    }

    [Fact]
    public void One_very_slow_batch_does_not_leave_a_device_out()
    {
        var simulation = new Simulation(32, "a", "b");
        simulation["a"].Speed = () => 100;
        simulation["b"].Speed = () => simulation["b"].Batches.Count % 5 == 4 ? 5 : 100;
        simulation.Run(20_000);
        Assert.InRange(simulation["b"].Batches.Sum(batch => batch.Seconds) / simulation.Seconds, 0.9, 1);
    }

    [Fact]
    public void The_first_batch_of_a_device_does_not_count()
    {
        // Preparing takes long. A device that was judged by it would wait for 19 times its duration.
        var simulation = new Simulation(32, "a", "b");
        simulation["a"].Speed = () => 100;
        simulation["b"].Speed = () => simulation["b"].Batches.Count switch { 0 => 1, 1 => 100, 2 => 20, _ => 100 };
        simulation.Run(20_000);
        Assert.InRange(simulation["b"].Texts, 7_000, 10_000);
    }

    [Fact]
    public void A_device_that_is_left_out_works_five_percent_of_the_time_at_most()
    {
        var simulation = new Simulation(32, "fast", "slow");
        simulation["fast"].Speed = () => 1_000;
        simulation["slow"].Speed = () => 50;
        simulation.Run(400_000);
        var slow = simulation["slow"].Batches;
        var share = slow.Skip(4).Sum(batch => batch.Seconds) / (simulation.Seconds - slow[4].Start);
        Assert.InRange(share, 0.03, 0.055);
    }

    [Theory]
    [InlineData(100, 900)] // before it was tried again for the first time
    [InlineData(700, 900)] // after five slow batches of the full size
    [InlineData(700, 500)] // half as fast as the other one is enough
    public void A_device_that_gets_faster_works_again(double change, double speed)
    {
        var simulation = new Simulation(256, "fast", "other");
        simulation["fast"].Speed = () => 1_000;
        simulation["other"].Speed = () => simulation.Seconds < change ? 40 : speed;
        simulation.Run(1_600_000);
        var other = simulation["other"].Batches;
        Assert.InRange(other.Where(batch => batch.Start < change).Sum(batch => batch.Seconds), 1, change * 0.06 + 6.4);
        // The next attempt comes at most 20 batch times later, and from then on the device works without a pause.
        var after = other.Where(batch => batch.Start >= change).ToList();
        Assert.InRange(after[0].Start, change, change + 20 * 256 / 40.0);
        Assert.InRange(after.Sum(batch => batch.Seconds) / (simulation.Seconds - after[0].Start), 0.995, 1);
        Assert.InRange(after[4].Start - after[0].Start, 0, 4.1 * 256 / speed);
    }

    [Fact]
    public void One_fast_batch_does_not_bring_a_slow_device_back()
    {
        var simulation = new Simulation(32, "fast", "slow");
        simulation["fast"].Speed = () => 1_000;
        simulation["slow"].Speed = () => simulation["slow"].Batches.Count == 5 ? 1_000 : 50;
        simulation.Run(400_000);
        var slow = simulation["slow"].Batches;
        // The next ones measure it again, and it is left out as before.
        Assert.InRange(slow.Skip(6).Take(3).Sum(batch => batch.Seconds), 1.5, 2);
        Assert.True(slow[9].Start - slow[8].Start > 10, "It works without a pause.");
    }

    [Fact]
    public void A_device_that_gets_slower_is_left_out()
    {
        var simulation = new Simulation(64, "a", "b");
        simulation["a"].Speed = () => 100;
        simulation["b"].Speed = () => simulation.Seconds < 60 ? 100 : 10;
        simulation.Run(40_000);
        var late = simulation["b"].Batches.Where(batch => batch.Start >= 60).ToList();
        // The five latest batches decide: four of them must be slow.
        Assert.InRange(late.Count, 4, 7);
        Assert.InRange(simulation["b"].Batches.Count(batch => batch.Start < 60), 80, 110);
    }

    [Fact]
    public void When_the_fast_device_gets_slow_the_other_one_works_again()
    {
        var simulation = new Simulation(64, "a", "b");
        simulation["a"].Speed = () => simulation.Seconds < 60 ? 1_000 : 50;
        simulation["b"].Speed = () => 60;
        simulation.Run(80_000);
        Assert.InRange(simulation["b"].Batches.Where(batch => batch.Start < 60).Sum(batch => batch.Seconds), 1, 8);
        Assert.InRange(simulation["b"].Batches.Where(batch => batch.Start > 90).Sum(batch => batch.Seconds) / (simulation.Seconds - 90), 0.95, 1);
    }

    [Fact]
    public void When_the_fast_device_is_lost_the_slow_one_takes_over_at_once()
    {
        var simulation = new Simulation(64, "fast", "slow");
        simulation["fast"].Speed = () => 1_000;
        simulation["fast"].LostAt = 20;
        simulation["slow"].Speed = () => 50;
        simulation.Run(25_000);
        Assert.Equal(25_000, simulation["fast"].Texts + simulation["slow"].Texts);
        var late = simulation["slow"].Batches.Where(batch => batch.Start >= 20).ToList();
        Assert.InRange(late[0].Start, 20, 21.5);
        Assert.InRange(late.Sum(batch => batch.Seconds) / (simulation.Seconds - late[0].Start), 0.999, 1);
        Assert.All(late.SkipLast(1), batch => Assert.Equal(64, batch.Texts));
    }

    [Fact]
    public void The_loss_of_a_slow_device_changes_nothing_for_the_fast_one()
    {
        var simulation = new Simulation(64, "fast", "slow");
        simulation["fast"].Speed = () => 1_000;
        simulation["slow"].Speed = () => 50;
        simulation["slow"].LostAt = 1;
        var seconds = simulation.Run(25_000);
        Assert.Equal(25_000, simulation["fast"].Texts + simulation["slow"].Texts);
        Assert.InRange(seconds, 24, 26.5);
    }

    [Fact]
    public void The_slowest_of_three_devices_is_left_out()
    {
        var simulation = new Simulation(64, "slow", "a", "b");
        simulation["slow"].Speed = () => 10;
        simulation["a"].Speed = () => 100;
        simulation["b"].Speed = () => 80;
        simulation.Run(20_000);
        Assert.InRange(simulation["slow"].Texts, 128, 500);
        Assert.InRange(simulation["b"].Texts, 8_000, 9_500);
    }

    [Fact]
    public void A_device_alone_has_no_small_batches()
    {
        var simulation = new Simulation(256, "a");
        simulation["a"].Speed = () => 100;
        simulation.Run(1_024);
        Assert.Equal([256, 256, 256, 256], simulation["a"].Batches.Select(batch => batch.Texts));
    }

    [Fact]
    public void Small_batches_are_not_compared_with_whole_ones()
    {
        // With 32 texts a GPU has a fourth of its speed. It is as fast as the other one, which was measured with whole batches long before it joins.
        var simulation = new Simulation(256, "a", "late");
        foreach (var id in (string[])["a", "late"])
        {
            simulation[id].SpeedOf = texts => texts <= 32 ? 100 : 400;
        }
        simulation["late"].JoinsAt = 20;
        simulation.Run(80_000);
        var late = simulation["late"].Batches;
        Assert.InRange(late.Sum(batch => batch.Seconds) / (simulation.Seconds - 20), 0.95, 1);
        Assert.Equal([32, 32, 32, 32, 256], late.Take(5).Select(batch => batch.Texts));
    }

    // Single answers.

    private static EmbeddingPoolPlan Plan(int batchTexts, params string[] ids) =>
        new([.. ids.Select(id => new EmbeddingPoolDeviceUse(id))]) { BatchTexts = batchTexts };

    private static (FastDeviceRun Run, VirtualTimeProvider Clock) NewRun(int batchTexts, params string[] ids)
    {
        var clock = new VirtualTimeProvider();
        return (new FastDeviceScheduler(0.3).BeginRun(Plan(batchTexts, ids), batchTexts, clock), clock);
    }

    private static EmbeddingRouteRequest Request(int texts, long? remaining, params (string Id, int Running, int Places)[] devices) =>
        new(texts, texts, [.. devices.Select(device => new EmbeddingExecutorLoad(device.Id, EmbeddingDeviceKind.Gpu, device.Running, device.Places))])
        {
            RemainingPassages = remaining,
        };

    /// <summary>Batches one after the other: the first one does not count.</summary>
    private static void Measure(FastDeviceRun run, string id, int texts, double seconds, int batches = 4, long tokens = 0)
    {
        for (var i = 0; i < batches; i++)
        {
            run.Completed(new(id, texts, tokens, TimeSpan.FromSeconds(seconds), null));
        }
    }

    [Fact]
    public void A_new_plan_keeps_the_speeds_of_devices_whose_batches_keep_their_size()
    {
        var (run, _) = NewRun(256, "a", "b");
        foreach (var id in (string[])["a", "b"])
        {
            Measure(run, id, 32, 1);
            Assert.Equal(int.MaxValue, run.MaxTexts(id));
        }
        run.ChangePlan(Plan(256, "a", "b", "c"), 256);
        Assert.Equal((int.MaxValue, 32), (run.MaxTexts("a"), run.MaxTexts("c")));
        // Only b gets smaller batches. It is warm, so three batches are enough and not four.
        run.ChangePlan(Plan(256, "a", "b") with { MaxBatchTexts = new Dictionary<string, int> { ["b"] = 128 } }, 256);
        Assert.Equal((int.MaxValue, 32), (run.MaxTexts("a"), run.MaxTexts("b")));
        Measure(run, "b", 32, 1, batches: 3);
        Assert.Equal(int.MaxValue, run.MaxTexts("b"));
    }

    [Theory]
    [InlineData(32L, false)] // the fast one is done with its batch and this one after 2 seconds; the slow one needs 2.5
    [InlineData(64L, true)]
    [InlineData(null, true)]
    public void At_the_end_a_batch_waits_for_the_faster_device_when_that_is_done_earlier(long? remaining, bool starts)
    {
        var (run, _) = NewRun(32, "fast", "slow");
        Measure(run, "fast", 32, 1);
        Measure(run, "slow", 32, 2.5);
        var route = run.Route(Request(32, remaining, ("fast", 1, 1), ("slow", 0, 1)));
        Assert.Equal(starts ? EmbeddingRoute.To("slow") : EmbeddingRoute.Hold, route);
        // Nothing is held back from the faster one.
        Assert.Equal(EmbeddingRoute.To("fast"), run.Route(Request(32, remaining, ("fast", 0, 1), ("slow", 0, 1))));
    }

    [Fact]
    public void One_quick_batch_does_not_make_a_device_the_faster_one()
    {
        var (run, _) = NewRun(32, "fast", "slow");
        Measure(run, "fast", 32, 1);
        Measure(run, "slow", 32, 2.5, batches: 3);
        Measure(run, "slow", 32, 0.5, batches: 1);
        Assert.True(run.Route(Request(32, 32, ("fast", 1, 1), ("slow", 0, 1))).IsHold);
    }

    [Fact]
    public void At_the_end_the_batches_a_device_already_has_make_the_next_one_later()
    {
        // Two batches at the same time take 4 seconds, one alone would take 2. The fast one needs 3 for everything.
        var (run, _) = NewRun(32, "fast", "wide");
        run.Route(Request(32, null, ("fast", 1, 1), ("wide", 1, 2)));
        Measure(run, "fast", 32, 1);
        Measure(run, "wide", 32, 4);
        Assert.True(run.Route(Request(32, 64, ("fast", 1, 1), ("wide", 1, 2))).IsHold);
        Assert.Equal(EmbeddingRoute.To("wide"), run.Route(Request(32, 64, ("fast", 1, 1), ("wide", 0, 2))));
    }

    [Fact]
    public void The_fastest_free_device_gets_the_batch_and_one_that_was_never_measured_comes_last()
    {
        var (run, _) = NewRun(32, "new", "slower", "fast");
        Measure(run, "slower", 32, 1.5);
        Measure(run, "fast", 32, 1);
        Assert.Equal(EmbeddingRoute.To("fast"), run.Route(Request(32, null, ("new", 0, 1), ("slower", 0, 1), ("fast", 0, 1))));
        Assert.Equal(EmbeddingRoute.To("slower"), run.Route(Request(32, null, ("new", 0, 1), ("slower", 0, 1), ("fast", 1, 1))));
        Assert.Equal(EmbeddingRoute.To("new"), run.Route(Request(32, null, ("new", 0, 1), ("slower", 1, 1), ("fast", 1, 1))));
    }

    [Fact]
    public void Texts_of_different_length_are_compared_by_their_tokens()
    {
        // The same number of tokens per second, but one device had the long texts.
        var (run, _) = NewRun(32, "short", "long");
        Measure(run, "short", 32, 1, tokens: 1_000);
        Measure(run, "long", 32, 10, tokens: 10_000);
        Assert.Equal(EmbeddingRoute.To("long"), run.Route(Request(32, null, ("short", 1, 1), ("long", 0, 1))));

        (run, _) = NewRun(32, "short", "long");
        Measure(run, "short", 32, 1);
        Measure(run, "long", 32, 10);
        Assert.True(run.Route(Request(32, null, ("short", 1, 1), ("long", 0, 1))).IsHold);
    }

    [Fact]
    public void Batches_at_the_same_time_count_together()
    {
        // Each of the four batches of the wide device takes 4 seconds, so it is as fast as the other one.
        var (run, _) = NewRun(32, "single", "wide");
        run.Route(Request(32, null, ("single", 1, 1), ("wide", 3, 4)));
        Measure(run, "single", 32, 1);
        Measure(run, "wide", 32, 4);
        Assert.Equal(EmbeddingRoute.To("wide"), run.Route(Request(32, null, ("single", 1, 1), ("wide", 3, 4))));

        // The batch that was just given out is one of them: two in 5 seconds are enough, one is not.
        (run, _) = NewRun(32, "single", "wide");
        Assert.Equal(EmbeddingRoute.To("wide"), run.Route(Request(32, null, ("single", 1, 1), ("wide", 1, 2))));
        Measure(run, "single", 32, 1);
        Measure(run, "wide", 32, 5);
        Assert.Equal(EmbeddingRoute.To("wide"), run.Route(Request(32, null, ("single", 1, 1), ("wide", 1, 2))));
    }

    [Fact]
    public void Small_rests_and_batches_without_a_time_do_not_count()
    {
        var (run, _) = NewRun(32, "a", "b");
        Measure(run, "a", 32, 1);
        Measure(run, "b", 32, 1, batches: 3);
        Measure(run, "b", 3, 1);
        Measure(run, "b", 32, 0);
        run.Completed(new("b", 32, 0, TimeSpan.FromSeconds(100), new EngineMessage(EngineMessageCodes.EmbeddingDeviceLost)));
        Assert.Equal(EmbeddingRoute.To("b"), run.Route(Request(32, null, ("a", 1, 1), ("b", 0, 1))));
        // The third whole batch is the one that is missing for a judgement.
        Measure(run, "a", 32, 0.1, batches: 5);
        Assert.Equal(EmbeddingRoute.To("b"), run.Route(Request(32, null, ("a", 1, 1), ("b", 0, 1))));
        Measure(run, "b", 32, 1, batches: 1);
        Assert.True(run.Route(Request(32, null, ("a", 1, 1), ("b", 0, 1))).IsHold);
    }

    [Fact]
    public void A_slow_device_gets_one_batch_at_a_time_when_it_is_tried_again()
    {
        var (run, clock) = NewRun(32, "fast", "slow");
        Measure(run, "fast", 32, 1);
        Measure(run, "slow", 32, 10);
        clock.Advance(TimeSpan.FromSeconds(189));
        Assert.True(run.Route(Request(32, null, ("fast", 1, 1), ("slow", 0, 4))).IsHold);
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(EmbeddingRoute.To("slow"), run.Route(Request(32, null, ("fast", 1, 1), ("slow", 0, 4))));
        Assert.True(run.Route(Request(32, null, ("fast", 1, 1), ("slow", 1, 4))).IsHold);
        // Not at the end of the run.
        Assert.True(run.Route(Request(32, 32, ("fast", 1, 1), ("slow", 0, 4))).IsHold);
    }

    [Fact]
    public void A_device_that_takes_no_work_does_not_keep_another_one_out()
    {
        var (run, _) = NewRun(32, "fast", "slow");
        Measure(run, "fast", 32, 1);
        Measure(run, "slow", 32, 10);
        Assert.True(run.Route(Request(32, null, ("fast", 1, 1), ("slow", 0, 1))).IsHold);
        Assert.Equal(EmbeddingRoute.To("slow"), run.Route(Request(32, null, ("fast", 0, 0), ("slow", 0, 1))));
        Assert.Equal(EmbeddingRoute.To("slow"), run.Route(Request(32, null, ("slow", 0, 1))));
    }

    [Fact]
    public void A_batch_waits_four_times_as_long_as_the_fast_device_needs_but_at_least_two_seconds()
    {
        var (run, _) = NewRun(32, "fast", "slow");
        Measure(run, "fast", 32, 0.1);
        Measure(run, "slow", 32, 1);
        Assert.True(run.Route(Request(32, null, ("fast", 1, 1), ("slow", 0, 1))).IsHold);
        Assert.Equal(2, run.HoldTime.TotalSeconds);

        (run, _) = NewRun(32, "fast", "slow");
        Measure(run, "fast", 32, 5);
        Measure(run, "slow", 32, 50);
        Assert.True(run.Route(Request(32, null, ("fast", 1, 1), ("slow", 0, 1))).IsHold);
        Assert.Equal(20, run.HoldTime.TotalSeconds, 1e-6);
    }

    [Fact]
    public void A_smaller_batch_of_the_plan_counts_as_a_whole_one()
    {
        var clock = new VirtualTimeProvider();
        var plan = Plan(256, "fast", "slow") with { MaxBatchTexts = new Dictionary<string, int> { ["slow"] = 8 } };
        var run = new FastDeviceScheduler(0.3).BeginRun(plan, 256, clock);
        Assert.Equal(FastDeviceRun.TrialTexts, run.MaxTexts("fast"));
        Measure(run, "fast", 32, 0.1);
        Assert.Equal(int.MaxValue, run.MaxTexts("fast"));
        Measure(run, "fast", 256, 0.5, batches: 3);
        Measure(run, "slow", 8, 1);
        Assert.True(run.Route(Request(256, null, ("fast", 1, 1), ("slow", 0, 1))).IsHold);
    }

    /// <summary>
    /// A run in one thread: it asks the scheduler as the dispatcher does, and a batch takes the time the test says. Without the repeated last batches.
    /// </summary>
    private sealed class Simulation
    {
        private readonly VirtualTimeProvider _clock = new();
        private readonly List<SimulatedDevice> _devices;
        private readonly int _batchTexts;

        public Simulation(int batchTexts, params string[] ids)
        {
            _batchTexts = batchTexts;
            _devices = [.. ids.Select(id => new SimulatedDevice(id))];
        }

        public double Seconds => TimeSpan.FromTicks(_clock.GetTimestamp()).TotalSeconds;

        public SimulatedDevice this[string id] => _devices.Single(device => device.Id == id);

        public bool IsBusy(string id) => _devices.Exists(device => device.Id == id && device.Running is not null);

        /// <summary>Returns the seconds of the run.</summary>
        public double Run(long passages, IEmbeddingScheduler? scheduler = null)
        {
            var measuring = scheduler is null ? new FastDeviceScheduler(0.3).BeginRun(Plan(_batchTexts, [.. _devices.Select(device => device.Id)]), _batchTexts, _clock) : null;
            scheduler ??= measuring!;
            double? heldSince = null;
            while (true)
            {
                var present = _devices.Where(device => device.IsThere(Seconds)).ToList();
                var held = false;
                while (passages > 0 && !held && present.Exists(device => device.Running is null))
                {
                    var texts = (int)Math.Min(passages, _batchTexts);
                    var route = scheduler.Route(new(texts, texts, [.. present.Select(device => new EmbeddingExecutorLoad(device.Id, EmbeddingDeviceKind.Gpu, device.Running is null ? 0 : 1, 1))])
                    {
                        // The dispatcher knows the end when it has read the last of four batches ahead.
                        RemainingPassages = passages <= 4 * _batchTexts ? passages : null,
                    });
                    var isOver = heldSince is { } since && Seconds - since >= (measuring?.HoldTime.TotalSeconds ?? 2);
                    if (route.IsHold && !isOver && present.Exists(device => device.Running is not null))
                    {
                        (held, heldSince) = (true, heldSince ?? Seconds);
                        break;
                    }
                    var chosen = route.DeviceId is { } id ? this[id] : present.First(device => device.Running is null);
                    Assert.Null(chosen.Running);
                    texts = Math.Min(texts, measuring?.MaxTexts(chosen.Id) ?? int.MaxValue);
                    passages -= texts;
                    heldSince = null;
                    var speed = chosen.SpeedOf?.Invoke(texts) ?? chosen.Speed();
                    chosen.Running = new(Seconds, texts, texts / speed);
                }
                var running = _devices.Where(device => device.Running is not null).ToList();
                if (running.Count == 0)
                {
                    if (passages == 0)
                    {
                        return Seconds;
                    }
                    throw new InvalidOperationException("Nothing works any more.");
                }
                var next = running.MinBy(device => device.EndsAt)!;
                var until = next.EndsAt;
                var joins = _devices.Where(device => device.JoinsAt > Seconds).Select(device => device.JoinsAt).DefaultIfEmpty(double.MaxValue).Min();
                var wake = held ? heldSince!.Value + (measuring?.HoldTime.TotalSeconds ?? 2) : double.MaxValue;
                if (Math.Min(joins, wake) < until)
                {
                    MoveTo(Math.Min(joins, wake));
                    continue;
                }
                MoveTo(until);
                var batch = next.Running!;
                next.Running = null;
                if (Seconds >= next.LostAt)
                {
                    passages += batch.Texts;
                    scheduler.Completed(new(next.Id, batch.Texts, 0, TimeSpan.FromSeconds(Seconds - batch.Start), new EngineMessage(EngineMessageCodes.EmbeddingDeviceLost)));
                    continue;
                }
                next.Batches.Add(batch);
                scheduler.Completed(new(next.Id, batch.Texts, batch.Texts, TimeSpan.FromSeconds(batch.Seconds), null));
            }
        }

        /// <summary>One tick later, so that nothing is due a little after now because of rounding.</summary>
        private void MoveTo(double seconds) => _clock.Advance(TimeSpan.FromTicks(Math.Max(0, TimeSpan.FromSeconds(seconds).Ticks + 1 - _clock.GetTimestamp())));
    }

    private sealed record SimulatedBatch(double Start, int Texts, double Seconds);

    private sealed class SimulatedDevice(string id)
    {
        public string Id => id;

        /// <summary>Texts per second of a batch that begins now.</summary>
        public Func<double> Speed { get; set; } = () => 1;

        /// <summary>The same by the size of the batch; it goes before <see cref="Speed"/>.</summary>
        public Func<int, double>? SpeedOf { get; set; }

        public double JoinsAt { get; set; }

        /// <summary>The batch that ends then or later fails.</summary>
        public double LostAt { get; set; } = double.MaxValue;

        public SimulatedBatch? Running { get; set; }

        public List<SimulatedBatch> Batches { get; } = [];

        public long Texts => Batches.Sum(batch => (long)batch.Texts);

        public double EndsAt => Math.Min(Running!.Start + Running.Seconds, Math.Max(LostAt, Running.Start));

        public bool IsThere(double seconds) => seconds >= JoinsAt && seconds < LostAt;
    }
}

/// <summary>The same with the real dispatcher. A class of its own, so that it runs beside the other one.</summary>
public sealed class FastDeviceDispatcherTests
{
    private const int Limit = 60_000;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static EmbeddingPoolPlan Plan(int batchTexts, params string[] ids) =>
        new([.. ids.Select(id => new EmbeddingPoolDeviceUse(id))]) { BatchTexts = batchTexts };

    private sealed class Clockwork
    {
        private readonly VirtualTimeProvider _clock = new();
        private readonly Lock _gate = new();
        private long _slowDue = long.MaxValue;
        private volatile bool _fastIsGone;

        public VirtualTimeProvider Clock => _clock;

        /// <summary>The fast device moves the clock. When the slow one is due, it waits until that one has returned.</summary>
        public TestExecutor Fast(double textsPerSecond, int? lostAtCall = null) => new("fast", async call =>
        {
            if (call.Number == lostAtCall)
            {
                _fastIsGone = true;
                throw TestExecutor.Lost();
            }
            _clock.Advance(TimeSpan.FromSeconds(call.Texts.Count / textsPerSecond));
            while (Due <= _clock.GetTimestamp())
            {
                await Task.Delay(1, call.Token);
            }
            // The dispatcher sees the batch of the slow device before the next one of this device begins.
            await Task.Delay(1, call.Token);
        });

        public TestExecutor Slow(double textsPerSecond) => new("slow", async call =>
        {
            var time = TimeSpan.FromSeconds(call.Texts.Count / textsPerSecond);
            if (_fastIsGone)
            {
                _clock.Advance(time);
                return;
            }
            Due = _clock.GetTimestamp() + time.Ticks;
            try
            {
                while (_clock.GetTimestamp() < Due && !_fastIsGone)
                {
                    await Task.Delay(1, call.Token);
                }
            }
            finally
            {
                Due = long.MaxValue;
            }
        });

        private long Due
        {
            get
            {
                lock (_gate)
                {
                    return _slowDue;
                }
            }
            set
            {
                lock (_gate)
                {
                    _slowDue = value;
                }
            }
        }
    }

    private static async Task<List<EmbeddedWork>> RunAsync(TestPool pool, int passages, EmbeddingPoolPlan plan, TimeProvider clock, IEmbeddingScheduler? scheduler = null)
    {
        var items = new List<EmbeddedWork>();
        var dispatcher = new EmbeddingDispatcher(pool, scheduler ?? EmbeddingSchedulers.FastDevices(), plan, new() { TimeProvider = clock });
        await foreach (var batch in dispatcher.RunAsync(new TestWork(passages).ItemsAsync(), Token))
        {
            items.AddRange(batch);
        }
        Assert.Equal(Enumerable.Range(0, passages).Select(i => (long)i), items.Select(item => item.Id).Order());
        return items;
    }

    [Fact(Timeout = Limit)]
    public async Task The_dispatcher_leaves_out_a_slow_device_also_when_a_batch_takes_longer_than_a_usual_hold()
    {
        // A batch takes 3 seconds on the fast device and 60 on the slow one: after the 2 seconds of any other scheduler, the slow one would get work.
        var clockwork = new Clockwork();
        var (fast, slow) = (clockwork.Fast(20), clockwork.Slow(1));
        await RunAsync(new TestPool([slow, fast]), 60 * 70, Plan(60, "slow", "fast") with { RepeatLastBatches = true }, clockwork.Clock);
        Assert.Equal([32, 32, 32, 32], slow.Calls.Take(4).Select(call => call.Texts.Count));
        Assert.InRange(slow.Calls.Count, 4, 5);
        Assert.Equal(60, fast.Calls[10].Texts.Count);
        Assert.Equal(32, fast.Calls[0].Texts.Count);
    }

    [Fact(Timeout = Limit)]
    public async Task The_dispatcher_gives_everything_to_the_slow_device_when_the_fast_one_is_lost()
    {
        var clockwork = new Clockwork();
        var (fast, slow) = (clockwork.Fast(1_000, lostAtCall: 60), clockwork.Slow(150));
        var items = await RunAsync(new TestPool([fast, slow]), 32 * 80, Plan(32, "fast", "slow"), clockwork.Clock);
        Assert.Equal(60, fast.Calls.Count);
        Assert.Equal(59 * 32, items.Count(item => item.Result.DeviceId == "fast"));
        // The batch of the lost device is the next one of the other.
        Assert.Contains(slow.Calls, call => call.Texts.SequenceEqual(fast.Calls[^1].Texts));
        Assert.Equal(80 - 59, slow.Calls.Count);
    }

    [Fact(Timeout = Limit)]
    public async Task A_fast_device_that_hangs_does_not_stop_the_run()
    {
        var clockwork = new Clockwork();
        var measured = clockwork.Fast(1_000);
        var hangs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var fast = new TestExecutor("fast", async call =>
        {
            if (call.Number > 50)
            {
                hangs.TrySetResult();
                await TestExecutor.UntilCancelled(call);
            }
            await measured.EmbedPassagesAsync(call.Texts, call.Token);
        });
        var slow = clockwork.Slow(150);
        var run = RunAsync(new TestPool([fast, slow]), 32 * 56, Plan(32, "fast", "slow") with { RepeatLastBatches = true }, clockwork.Clock);
        await hangs.Task;
        // Nobody moves the clock any more but the test: the holds end one after the other, and at last the slow device repeats the batch that hangs.
        while (!run.IsCompleted)
        {
            clockwork.Clock.Advance(TimeSpan.FromSeconds(0.1));
            await Task.Delay(1, Token);
        }
        var items = await run;
        Assert.Contains(items, item => item.Result.DeviceId == "slow" && fast.Calls[^1].Texts.Contains(TestWork.TextOf(item.Id)));
        Assert.Equal(51, fast.Calls.Count);
    }

    [Fact(Timeout = Limit)]
    public async Task Two_runs_with_one_scheduler_do_not_mix_their_measurements()
    {
        // The devices have the same ids, but their speeds are the other way round.
        var scheduler = EmbeddingSchedulers.FastDevices();
        async Task<TestExecutor> SlowOfAsync(Func<Clockwork, (TestExecutor Fast, TestExecutor Slow)> devices)
        {
            var clockwork = new Clockwork();
            var (fast, slow) = devices(clockwork);
            await RunAsync(new TestPool([fast, slow]), 32 * 100, Plan(32, "fast", "slow") with { RepeatLastBatches = true }, clockwork.Clock, scheduler);
            return slow;
        }
        var results = await Task.WhenAll(
            SlowOfAsync(clockwork => (clockwork.Fast(1_000), clockwork.Slow(150))),
            SlowOfAsync(clockwork => (clockwork.Fast(1_000), clockwork.Slow(900))));
        Assert.InRange(results[0].Calls.Count, 4, 10);
        Assert.InRange(results[1].Calls.Count, 25, 60);
    }
}
