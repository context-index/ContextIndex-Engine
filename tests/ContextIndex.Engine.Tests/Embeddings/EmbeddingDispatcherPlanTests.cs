// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Collections.Concurrent;
using ContextIndex.Engine.Embeddings;
using ContextIndex.Engine.Events;
using ContextIndex.Engine.Testing;

// Every run gets the token of the test through the property Token and the helper RunAsync, which the analyzer does not follow.
#pragma warning disable xUnit1069

namespace ContextIndex.Engine.Tests.Embeddings;

/// <summary>
/// What an application can change in a run of the dispatcher: another plan, a second try on the same device, and the rule for the last batches.
/// Every test has a time limit, so a run that waits for ever fails.
/// </summary>
public sealed class EmbeddingDispatcherPlanTests
{
    private const int Limit = 60_000;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static EmbeddingPoolPlan Plan(int batchTexts, params string[] deviceIds) =>
        new([.. deviceIds.Select(id => new EmbeddingPoolDeviceUse(id))]) { BatchTexts = batchTexts };

    private static EmbeddingDispatcher Dispatcher(
        EmbeddingPoolPlan plan, IEmbeddingPool pool, IEmbeddingScheduler? scheduler = null, EmbeddingDispatcherOptions? options = null) =>
        new(pool, scheduler ?? EmbeddingSchedulers.AllDevices, plan, options);

    private static async Task<List<IReadOnlyList<EmbeddedWork>>> RunAsync(EmbeddingDispatcher dispatcher, TestWork work)
    {
        var batches = new List<IReadOnlyList<EmbeddedWork>>();
        await foreach (var batch in dispatcher.RunAsync(work.ItemsAsync(), Token))
        {
            batches.Add(batch);
        }
        return batches;
    }

    private static void AssertEachOnce(int count, IEnumerable<IReadOnlyList<EmbeddedWork>> batches)
    {
        var items = batches.SelectMany(batch => batch).ToList();
        Assert.Equal(Enumerable.Range(0, count).Select(i => (long)i), items.Select(item => item.Id).Order());
        Assert.All(items, item => Assert.Equal(TestWork.TextOf(item.Id).Length, item.Result.Vector.Span[0]));
    }

    private static async Task UntilAsync(Func<bool> condition)
    {
        while (!condition())
        {
            await Task.Delay(2, Token);
        }
    }

    private static TaskCompletionSource NewGate() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    // Another plan during a run.

    [Fact(Timeout = Limit)]
    public async Task A_new_plan_brings_other_devices_and_batch_sizes_into_a_run()
    {
        var gate = NewGate();
        var own = new TestExecutor("own", _ => gate.Task);
        var (a, b) = (new TestExecutor("a"), new TestExecutor("b"));
        var pool = new TestPool([own], joining: true);
        var events = new RecordingEventSink();
        var dispatcher = Dispatcher(Plan(2, "own"), pool, options: new() { Events = events });
        var run = RunAsync(dispatcher, new TestWork(102));
        await UntilAsync(() => own.Running == 1);

        dispatcher.ChangePlan(Plan(10, "a", "b") with { MaxBatchTexts = new Dictionary<string, int> { ["b"] = 3 } });
        pool.Change(own, a, b);
        await UntilAsync(() => a.Calls.Count + b.Calls.Count > 0);
        gate.SetResult();

        AssertEachOnce(102, await run);
        // It finished the batch it had, and that was all.
        Assert.Equal(2, Assert.Single(own.Calls).Texts.Count);
        Assert.Contains(a.Calls, call => call.Texts.Count == 10);
        Assert.All(a.Calls, call => Assert.InRange(call.Texts.Count, 1, 10));
        Assert.All(b.Calls, call => Assert.InRange(call.Texts.Count, 1, 3));
        Assert.Equal(2, events.OfType<EmbeddingDeviceMeasured>().Single(device => device.DeviceId == "own").Passages);
        Assert.Equal(102, events.OfType<EmbeddingDeviceMeasured>().Sum(device => device.Passages));
    }

    [Fact(Timeout = Limit)]
    public async Task Until_a_device_of_the_new_plan_is_there_the_earlier_one_goes_on()
    {
        var (own, late) = (new TestExecutor("own"), new TestExecutor("late"));
        var pool = new TestPool([own], joining: true);
        var dispatcher = Dispatcher(Plan(1, "own"), pool);
        var ownCalls = 0;
        var work = new TestWork(40)
        {
            Before = async (item, _) =>
            {
                if (item == 10)
                {
                    dispatcher.ChangePlan(Plan(1, "late"));
                }
                if (item == 20)
                {
                    // Ten texts were given after the change, and nobody else could take them.
                    await UntilAsync(() => own.Calls.Count == 20 && own.Running == 0);
                    pool.Change(own, late);
                    await UntilAsync(() => pool.Waits >= 2);
                    ownCalls = own.Calls.Count;
                }
            },
        };
        AssertEachOnce(40, await RunAsync(dispatcher, work));
        Assert.Equal(20, ownCalls);
        Assert.Equal((20, 20), (own.Calls.Count, late.Calls.Count));
    }

    [Fact(Timeout = Limit)]
    public async Task When_all_devices_of_the_new_plan_failed_the_earlier_ones_take_over_with_their_batch_size()
    {
        var own = new TestExecutor("own");
        var a = new TestExecutor("a", call => call.Number == 3 ? throw TestExecutor.Lost() : Task.CompletedTask);
        var b = new TestExecutor("b", call => call.Number == 2 ? throw new IOException() : Task.CompletedTask);
        var pool = new TestPool([own, a, b]);
        var events = new RecordingEventSink();
        var dispatcher = Dispatcher(Plan(2, "own"), pool, options: new() { Events = events });
        var changed = false;
        var batches = new List<IReadOnlyList<EmbeddedWork>>();
        var ownBefore = 0;
        await foreach (var batch in dispatcher.RunAsync(new TestWork(300).ItemsAsync(), Token))
        {
            batches.Add(batch);
            if (!changed)
            {
                changed = true;
                dispatcher.ChangePlan(Plan(7, "a", "b"));
                await UntilAsync(() => a.Calls.Count + b.Calls.Count > 0);
                ownBefore = own.Calls.Count;
            }
        }
        AssertEachOnce(300, batches);
        Assert.Equal((3, 2), (a.Calls.Count, b.Calls.Count));
        Assert.True(own.Calls.Count > ownBefore);
        Assert.All(own.Calls, call => Assert.InRange(call.Texts.Count, 1, 2));
        Assert.Equal(
            [("a", EmbeddingDeviceState.Lost), ("b", EmbeddingDeviceState.Failed), ("own", EmbeddingDeviceState.Active)],
            events.OfType<EmbeddingDeviceMeasured>().Select(device => (device.DeviceId, device.State)));
    }

    [Fact(Timeout = Limit)]
    public async Task A_new_plan_does_not_bring_back_a_device_that_failed()
    {
        EmbeddingDispatcher dispatcher = null!;
        var broken = new TestExecutor("broken", _ => throw new IOException());
        var good = new TestExecutor("good");
        var scheduler = new TestScheduler
        {
            OnCompleted = completion =>
            {
                if (completion.Error is not null)
                {
                    dispatcher.ChangePlan(Plan(3, "broken"));
                }
            },
        };
        dispatcher = Dispatcher(Plan(5, "broken"), new TestPool([broken, good]), scheduler);
        AssertEachOnce(20, await RunAsync(dispatcher, new TestWork(20)));
        Assert.Single(broken.Calls);
        // The plan of the scheduler was there before the next batch.
        Assert.All(good.Calls, call => Assert.InRange(call.Texts.Count, 1, 3));
        Assert.Equal(TestWork.TextOf(0), good.Calls[0].Texts[0]);

        // A later run begins anew.
        await Assert.ThrowsAsync<EmbeddingException>(() => RunAsync(Dispatcher(Plan(5, "broken"), new TestPool([broken])), new TestWork(2)));
        AssertEachOnce(4, await RunAsync(dispatcher, new TestWork(4)));
        Assert.Equal(3, broken.Calls.Count);
    }

    [Fact(Timeout = Limit)]
    public async Task A_new_plan_can_turn_on_that_the_last_batches_are_repeated()
    {
        var clock = new VirtualTimeProvider();
        var slow = new TestExecutor("slow", TestExecutor.UntilCancelled);
        var fast = new TestExecutor("fast", _ =>
        {
            clock.Advance(TimeSpan.FromMilliseconds(10));
            return Task.CompletedTask;
        });
        var dispatcher = Dispatcher(Plan(2, "slow", "fast"), new TestPool([slow, fast]), options: new() { TimeProvider = clock });
        var run = RunAsync(dispatcher, new TestWork(10));
        await UntilAsync(() => fast.Calls.Count == 4 && fast.Running == 0);
        await Task.Delay(50, Token);
        Assert.Equal(4, fast.Calls.Count);
        dispatcher.ChangePlan(Plan(2, "slow", "fast") with { RepeatLastBatches = true });
        AssertEachOnce(10, await run);
        Assert.Equal(slow.Calls[0].Texts, fast.Calls[^1].Texts);
    }

    [Fact(Timeout = Limit)]
    public async Task A_held_batch_is_asked_for_again_after_a_new_plan()
    {
        var gate = NewGate();
        var (a, b) = (new TestExecutor("a", _ => gate.Task), new TestExecutor("b"));
        var isChanged = false;
        var scheduler = new TestScheduler(_ => Volatile.Read(ref isChanged) ? EmbeddingRoute.To("b") : EmbeddingRoute.Hold);
        var dispatcher = Dispatcher(Plan(1, "a", "b"), new TestPool([a, b]), scheduler, new() { TimeProvider = new VirtualTimeProvider() });
        var run = RunAsync(dispatcher, new TestWork(2));
        await UntilAsync(() => scheduler.RequestCount == 2);
        Volatile.Write(ref isChanged, true);
        dispatcher.ChangePlan(Plan(1, "b", "a"));
        // The clock stands still, so the hold does not end by itself.
        await UntilAsync(() => b.Calls.Count == 1);
        gate.SetResult();
        AssertEachOnce(2, await run);
        Assert.Equal(["b", "a"], scheduler.Requests[2].Devices.Select(device => device.DeviceId));
    }

    [Fact(Timeout = Limit)]
    public async Task A_plan_that_is_given_between_runs_holds_for_the_next_one()
    {
        var (a, b) = (new TestExecutor("a"), new TestExecutor("b"));
        var dispatcher = Dispatcher(Plan(2, "a"), new TestPool([a, b]));
        AssertEachOnce(4, await RunAsync(dispatcher, new TestWork(4)));
        dispatcher.ChangePlan(Plan(4, "b"));
        AssertEachOnce(8, await RunAsync(dispatcher, new TestWork(8)));
        Assert.Equal((2, 2), (a.Calls.Count, b.Calls.Count));
        Assert.Throws<ArgumentNullException>(() => dispatcher.ChangePlan(null!));
        Assert.Throws<ArgumentException>(() => dispatcher.ChangePlan(new EmbeddingPoolPlan([])));
    }

    [Fact(Timeout = Limit)]
    public async Task The_scheduler_that_measures_goes_on_with_a_new_plan()
    {
        var (own, a) = (new TestExecutor("own"), new TestExecutor("a"));
        var dispatcher = Dispatcher(Plan(64, "own"), new TestPool([own, a]), EmbeddingSchedulers.FastDevices());
        var batches = new List<IReadOnlyList<EmbeddedWork>>();
        await foreach (var batch in dispatcher.RunAsync(new TestWork(3_000).ItemsAsync(), Token))
        {
            batches.Add(batch);
            if (batches.Count == 3)
            {
                dispatcher.ChangePlan(Plan(128, "a", "own"));
            }
        }
        AssertEachOnce(3_000, batches);
        Assert.InRange(own.Calls[0].Texts.Count, 33, 64);
        // With two devices the first batches of each are small again.
        Assert.InRange(a.Calls[0].Texts.Count, 1, FastDeviceRun.TrialTexts);
    }

    // The same device once more.

    [Fact(Timeout = Limit)]
    public async Task A_device_that_fails_once_tries_the_batch_again_after_the_delay()
    {
        var clock = new VirtualTimeProvider();
        var device = new TestExecutor("a", call => call.Number == 2 ? throw new IOException() : Task.CompletedTask);
        var scheduler = new TestScheduler();
        var options = new EmbeddingDispatcherOptions { TimeProvider = clock, DeviceRetryDelay = TimeSpan.FromSeconds(1) };
        // The source never waits, so the only timer is the one of the retry.
        await using var run = Dispatcher(Plan(2, "a"), new TestPool([device]), scheduler, options)
            .RunAsync(new TestWork(6).ItemsAsync(), Token).GetAsyncEnumerator(Token);
        var batches = new List<IReadOnlyList<EmbeddedWork>>();
        Assert.True(await run.MoveNextAsync());
        batches.Add(run.Current);
        var next = run.MoveNextAsync().AsTask();
        await UntilAsync(() => device.Calls.Count == 2 && clock.ActiveTimers == 1);
        clock.Advance(TimeSpan.FromSeconds(0.9));
        await Task.Delay(30, Token);
        Assert.Equal(2, device.Calls.Count);
        clock.Advance(TimeSpan.FromSeconds(0.1));
        while (await next)
        {
            batches.Add(run.Current);
            next = run.MoveNextAsync().AsTask();
        }
        AssertEachOnce(6, batches);
        Assert.Equal(4, device.Calls.Count);
        Assert.Equal(device.Calls[1].Texts, device.Calls[2].Texts);
        Assert.Equal(1, device.MostRunning);
        Assert.All(scheduler.Completions, completion => Assert.Null(completion.Error));
        Assert.Equal(TimeSpan.FromSeconds(1), scheduler.Completions[1].Duration);
    }

    [Fact(Timeout = Limit)]
    public async Task A_device_that_fails_twice_leaves_the_run()
    {
        var weak = new TestExecutor("weak", _ => throw new IOException());
        var good = new TestExecutor("good");
        var scheduler = new TestScheduler();
        var options = new EmbeddingDispatcherOptions { DeviceRetryDelay = TimeSpan.Zero };
        AssertEachOnce(40, await RunAsync(Dispatcher(Plan(2, "weak", "good"), new TestPool([weak, good]), scheduler, options), new TestWork(40)));
        Assert.Equal(2, weak.Calls.Count);
        Assert.Equal(weak.Calls[0].Texts, weak.Calls[1].Texts);
        Assert.Equal("weak", Assert.Single(scheduler.Completions, completion => completion.Error is not null).DeviceId);
    }

    [Theory(Timeout = Limit)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_lost_device_does_not_try_again(bool asResult)
    {
        var lost = new TestExecutor("lost", _ => asResult ? Task.CompletedTask : throw TestExecutor.Lost())
        {
            Result = _ => EmbeddingResult.Failure(new EngineMessage(EngineMessageCodes.EmbeddingDeviceLost)),
        };
        var options = new EmbeddingDispatcherOptions { DeviceRetryDelay = TimeSpan.Zero };
        AssertEachOnce(9, await RunAsync(Dispatcher(Plan(2, "lost"), new TestPool([lost, new TestExecutor("other")]), options: options), new TestWork(9)));
        Assert.Single(lost.Calls);
    }

    [Fact(Timeout = Limit)]
    public async Task Cancelling_does_not_wait_for_a_retry()
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var clock = new VirtualTimeProvider();
        var device = new TestExecutor("a", _ => throw new IOException());
        var options = new EmbeddingDispatcherOptions { TimeProvider = clock, DeviceRetryDelay = TimeSpan.FromMinutes(1) };
        var next = Dispatcher(Plan(2, "a"), new TestPool([device]), options: options)
            .RunAsync(new TestWork(2).ItemsAsync(), stop.Token).GetAsyncEnumerator(stop.Token).MoveNextAsync().AsTask();
        await UntilAsync(() => device.Calls.Count == 1 && device.Running == 0);
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => next);
        Assert.Single(device.Calls);
    }

    [Fact]
    public void The_delay_of_a_retry_has_limits()
    {
        foreach (var wrong in (TimeSpan[])[TimeSpan.FromTicks(-1), TimeSpan.FromMinutes(1) + TimeSpan.FromTicks(1)])
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => Dispatcher(Plan(1, "a"), new TestPool([]), options: new() { DeviceRetryDelay = wrong }));
        }
        _ = Dispatcher(Plan(1, "a"), new TestPool([]), options: new() { DeviceRetryDelay = TimeSpan.FromMinutes(1) });
    }

    // The rule for the last batches.

    /// <summary>Two devices that never finish by themselves and one that is free at the end, with one batch of two texts each.</summary>
    private static (TestExecutor[] Devices, Func<EmbeddingRouteRequest, EmbeddingRoute> Route) TwoSlowOnes(Func<EmbeddingCall, Task>? fast = null)
    {
        var routed = 0;
        string[] order = ["s1", "s2", "fast"];
        return (
            [new TestExecutor("s1", TestExecutor.UntilCancelled), new TestExecutor("s2", TestExecutor.UntilCancelled), new TestExecutor("fast", fast)],
            _ => EmbeddingRoute.To(order[routed++]));
    }

    [Fact(Timeout = Limit)]
    public async Task The_scheduler_chooses_which_batch_is_repeated()
    {
        var (devices, route) = TwoSlowOnes();
        // The youngest one first; the rule of the dispatcher takes the oldest.
        var scheduler = new TestScheduler(route) { OnRepeat = request => EmbeddingRepeat.On(request.Batches.Count - 1, "fast") };
        var events = new RecordingEventSink();
        var plan = Plan(2, "s1", "s2", "fast") with { RepeatLastBatches = true };
        AssertEachOnce(6, await RunAsync(Dispatcher(plan, new TestPool(devices), scheduler, new() { Events = events }), new TestWork(6)));
        Assert.Equal([TestWork.TextOf(4), TestWork.TextOf(2), TestWork.TextOf(0)], devices[2].Calls.Select(call => call.Texts[0]));
        var both = scheduler.RepeatRequests.First(request => request.Batches.Count == 2);
        Assert.Equal([("s1", 2, 3L), ("s2", 2, 7L)], both.Batches.Select(batch => (batch.DeviceId, batch.Texts, batch.Characters)));
        Assert.All(both.Batches, batch => Assert.True(batch.Elapsed >= TimeSpan.Zero));
        Assert.Equal([("s1", 1), ("s2", 1), ("fast", 0)], both.Devices.Select(device => (device.DeviceId, device.Running)));
        Assert.Empty(events.OfType<EmbeddingSchedulerIssue>());
    }

    [Fact(Timeout = Limit)]
    public async Task The_scheduler_can_leave_the_last_batches_alone_and_be_asked_again_later()
    {
        var clock = new VirtualTimeProvider();
        var (devices, route) = TwoSlowOnes();
        var fast = devices[2];
        var due = TimeSpan.FromSeconds(3);
        var scheduler = new TestScheduler(route)
        {
            // The time that is left, not the whole time: anything that happens in the run makes it ask again earlier, and the wait counts from there.
            OnRepeat = request => request.Batches[0].Elapsed < due ? EmbeddingRepeat.NotBefore(due - request.Batches[0].Elapsed) : EmbeddingRepeat.On(0, "fast"),
        };
        var plan = Plan(2, "s1", "s2", "fast") with { RepeatLastBatches = true };
        var dispatcher = Dispatcher(plan, new TestPool(devices), scheduler, new() { TimeProvider = clock });
        var run = RunAsync(dispatcher, new TestWork(6));
        await UntilAsync(() => scheduler.RepeatRequests.Any(request => request.Devices[2].Running == 0) && clock.ActiveTimers == 1);
        var early = TimeSpan.FromSeconds(2.9);
        clock.Advance(early);
        // Something happens in between, on every machine and not only on a busy one.
        dispatcher.ChangePlan(plan);
        await UntilAsync(() => scheduler.RepeatRequests.Any(request => request.Batches[0].Elapsed == early));
        Assert.Single(fast.Calls);
        clock.Advance(due - early);
        while (!run.IsCompleted)
        {
            // The loop may have set its timer while or after the clock moved. It is then due up to the rest of the wait later, never the whole wait.
            if (clock.ActiveTimers > 0)
            {
                clock.Advance(TimeSpan.FromMilliseconds(1));
                Assert.InRange(TimeSpan.FromTicks(clock.GetTimestamp()), due, due + (due - early) + TimeSpan.FromMilliseconds(20));
            }
            await Task.Delay(2, Token);
        }
        AssertEachOnce(6, await run);
        Assert.Equal(3, fast.Calls.Count);
    }

    [Fact(Timeout = Limit)]
    public async Task Without_a_repeat_the_run_waits_for_the_slow_device()
    {
        var gate = NewGate();
        var (slow, fast) = (new TestExecutor("slow", _ => gate.Task), new TestExecutor("fast", _ => Task.Delay(1, Token)));
        var scheduler = new TestScheduler { OnRepeat = _ => EmbeddingRepeat.None };
        var plan = Plan(2, "slow", "fast") with { RepeatLastBatches = true };
        var run = RunAsync(Dispatcher(plan, new TestPool([slow, fast]), scheduler), new TestWork(10));
        await UntilAsync(() => !scheduler.RepeatRequests.IsEmpty);
        await Task.Delay(50, Token);
        gate.SetResult();
        AssertEachOnce(10, await run);
        Assert.Equal((1, 4), (slow.Calls.Count, fast.Calls.Count));
    }

    [Fact(Timeout = Limit)]
    public async Task A_scheduler_is_not_asked_when_the_plan_repeats_nothing()
    {
        var scheduler = new TestScheduler { OnRepeat = _ => EmbeddingRepeat.On(0, "fast") };
        var pool = new TestPool([new TestExecutor("slow", _ => Task.Delay(20, Token)), new TestExecutor("fast")]);
        AssertEachOnce(10, await RunAsync(Dispatcher(Plan(2, "slow", "fast"), pool, scheduler), new TestWork(10)));
        Assert.Empty(scheduler.RepeatRequests);
    }

    [Theory(Timeout = Limit)]
    [InlineData("throws", EmbeddingSchedulerProblem.RepeatFailed)]
    [InlineData("no batch", EmbeddingSchedulerProblem.RepeatInvalid)]
    [InlineData("unknown", EmbeddingSchedulerProblem.RepeatInvalid)]
    [InlineData("busy", EmbeddingSchedulerProblem.RepeatInvalid)]
    [InlineData("small", EmbeddingSchedulerProblem.RepeatInvalid)]
    public async Task A_mistake_at_the_end_is_reported_once_and_the_rule_of_the_dispatcher_applies(string mistake, EmbeddingSchedulerProblem problem)
    {
        var clock = new VirtualTimeProvider();
        var (devices, route) = TwoSlowOnes(_ =>
        {
            clock.Advance(TimeSpan.FromMilliseconds(10));
            return Task.CompletedTask;
        });
        var scheduler = new TestScheduler(route)
        {
            OnRepeat = _ => mistake switch
            {
                "throws" => throw new FormatException("secret text"),
                "no batch" => EmbeddingRepeat.On(2, "fast"),
                "unknown" => EmbeddingRepeat.On(0, "nonsense"),
                "busy" => EmbeddingRepeat.On(0, "s2"),
                _ => EmbeddingRepeat.On(0, "small"),
            },
        };
        var small = new TestExecutor("small") { MaxConcurrentBatches = 1 };
        var events = new ContentScanningEventSink("secret text");
        var plan = Plan(2, "s1", "s2", "fast", "small") with { RepeatLastBatches = true, MaxBatchTexts = new Dictionary<string, int> { ["small"] = 1 } };
        AssertEachOnce(6, await RunAsync(Dispatcher(plan, new TestPool([.. devices, small]), scheduler, new() { TimeProvider = clock, Events = events }), new TestWork(6)));
        // The oldest batch first.
        Assert.Equal([TestWork.TextOf(4), TestWork.TextOf(0), TestWork.TextOf(2)], devices[2].Calls.Select(call => call.Texts[0]));
        Assert.Empty(small.Calls);
        Assert.Equal(problem, Assert.Single(events.Events.OfType<EmbeddingSchedulerIssue>()).Problem);
        Assert.Empty(events.Findings);
    }

    [Fact]
    public void An_answer_for_the_last_batches_is_checked()
    {
        Assert.Equal(EmbeddingRepeat.Automatic, default(EmbeddingRepeat));
        Assert.False(EmbeddingRepeat.Automatic.IsNone);
        Assert.True(EmbeddingRepeat.None.IsNone);
        Assert.Null(EmbeddingRepeat.None.AskAgainAfter);
        var later = EmbeddingRepeat.NotBefore(TimeSpan.FromSeconds(1));
        Assert.True(later.IsNone);
        Assert.Equal(TimeSpan.FromSeconds(1), later.AskAgainAfter);
        var chosen = EmbeddingRepeat.On(1, "a");
        Assert.False(chosen.IsNone);
        Assert.Equal(1, chosen.Batch);
        Assert.Equal("a", chosen.DeviceId);
        Assert.Throws<ArgumentOutOfRangeException>(() => EmbeddingRepeat.NotBefore(TimeSpan.Zero));
        Assert.Throws<ArgumentOutOfRangeException>(() => EmbeddingRepeat.On(-1, "a"));
        Assert.Throws<ArgumentException>(() => EmbeddingRepeat.On(0, ""));
    }

    /// <summary>The example of docs/PACKAGES.md, "Several devices".</summary>
    private static EmbeddingRepeat RepeatWhenItSavesAThird(EmbeddingRepeatRequest request)
    {
        var speeds = request.Devices.ToDictionary(device => device.DeviceId, device => device.PassagesPerSecond / device.MaxConcurrentBatches);
        var free = request.Devices.Where(device => device.Running == 0 && device.PassagesPerSecond > 0).MaxBy(device => speeds[device.DeviceId]);
        for (var i = 0; free is not null && i < request.Batches.Count; i++)
        {
            var batch = request.Batches[i];
            var left = batch.Texts / speeds.GetValueOrDefault(batch.DeviceId) - batch.Elapsed.TotalSeconds;
            if (left > 1.5 * batch.Texts / speeds[free.DeviceId])
            {
                return EmbeddingRepeat.On(i, free.DeviceId);
            }
        }
        return EmbeddingRepeat.NotBefore(TimeSpan.FromMilliseconds(200));
    }

    [Theory]
    [InlineData(6, 0)] // the slow device needs 4 of its 10 seconds more, the fast one 2
    [InlineData(8, null)] // 2 seconds each
    public void The_example_of_the_documentation_repeats_what_is_worth_it(int elapsed, int? repeated)
    {
        EmbeddingExecutorLoad Load(string id, int running, double? speed) => new(id, EmbeddingDeviceKind.Gpu, running, 1) { PassagesPerSecond = speed };
        var answer = RepeatWhenItSavesAThird(new(
            [new("slow", 10, 10, TimeSpan.FromSeconds(elapsed)), new("gone", 10, 10, TimeSpan.FromHours(1))],
            [Load("slow", 1, 1), Load("fast", 0, 5), Load("new", 0, null)]));
        Assert.Equal(repeated, answer.Batch);
        Assert.Equal(repeated is null, answer.IsNone);
    }

    // What a scheduler knows about the rest of the work.

    [Fact(Timeout = Limit)]
    public async Task The_scheduler_sees_what_waits_behind_a_batch_and_what_has_no_result()
    {
        var work = new TestWork(9);
        // Seven texts were read, so the first six of them wait or run.
        var device = new TestExecutor("a", call => call.Number == 1 ? UntilAsync(() => work.Read >= 7) : Task.CompletedTask);
        var scheduler = new TestScheduler();
        AssertEachOnce(9, await RunAsync(Dispatcher(Plan(2, "a"), new TestPool([device]), scheduler), work));
        Assert.InRange(scheduler.Requests[1].QueuedPassages, 2, 5);
        Assert.Null(scheduler.Requests[0].UnfinishedPassages);
        Assert.All(scheduler.Requests.Where(request => request.RemainingPassages is not null), request =>
        {
            Assert.Equal(request.RemainingPassages, request.Texts + request.QueuedPassages);
            // One device, so nothing runs while it is free.
            Assert.Equal(request.RemainingPassages, request.UnfinishedPassages);
        });
        Assert.Equal(1, scheduler.Requests[^1].UnfinishedPassages);
    }

    // Everything together.

    /// <summary>
    /// Plans that change at any time from another thread, devices that fail once or for good, retries, and a scheduler that chooses, holds and makes
    /// mistakes. Every item still comes back once.
    /// </summary>
    [Theory(Timeout = Limit)]
    [MemberData(nameof(Seeds))]
    public async Task Nothing_is_lost_or_doubled_while_plans_change(int seed)
    {
        const int count = 500;
        var random = new Random(seed);
        var numbers = new ConcurrentQueue<int>(Enumerable.Range(0, 20_000).Select(_ => random.Next(1_000)));
        int Next(int below) => numbers.TryDequeue(out var number) ? number % below : 0;
        Func<EmbeddingCall, Task> Behave(params int[] failures) => async call =>
        {
            if (Next(5) == 0)
            {
                await Task.Delay(Next(4), call.Token);
            }
            if (failures.Contains(call.Number))
            {
                throw call.Number % 5 == 0 ? TestExecutor.Lost() : new IOException();
            }
        };
        string[] ids = ["steady", "once", "twice", "wide", "reserve"];
        var executors = new[]
        {
            new TestExecutor("steady", Behave()), new TestExecutor("once", Behave(3, 7)), new TestExecutor("twice", Behave(4, 5, 6)),
            new TestExecutor("wide", Behave(6)) { MaxConcurrentBatches = 3 }, new TestExecutor("reserve", Behave()),
        };
        EmbeddingPoolPlan NextPlan()
        {
            var chosen = ids.Where(_ => Next(2) == 0).ToArray();
            return Plan(1 + Next(12), chosen.Length == 0 ? ["twice"] : chosen) with
            {
                RepeatLastBatches = Next(2) == 0,
                MaxBatchTexts = new Dictionary<string, int> { ["wide"] = 1 + Next(6) },
            };
        }
        var pool = new TestPool([.. executors.Take(4)], joining: true);
        var scheduler = new TestScheduler(request => Next(8) switch
        {
            0 when request.Holds < 3 => EmbeddingRoute.Hold,
            1 => EmbeddingRoute.To("once"),
            2 => throw new InvalidOperationException(),
            _ => EmbeddingRoute.Automatic,
        })
        {
            OnRepeat = request => Next(5) switch
            {
                0 => EmbeddingRepeat.None,
                1 => EmbeddingRepeat.NotBefore(TimeSpan.FromMilliseconds(1)),
                2 => EmbeddingRepeat.On(Next(3), ids[Next(ids.Length)]),
                3 => throw new InvalidOperationException(),
                _ => EmbeddingRepeat.Automatic,
            },
        };
        var dispatcher = Dispatcher(NextPlan(), pool, scheduler, new() { DeviceRetryDelay = seed % 3 == 0 ? null : TimeSpan.FromMilliseconds(seed % 3) });
        var isDone = false;
        var changes = Task.Run(async () =>
        {
            while (!Volatile.Read(ref isDone))
            {
                dispatcher.ChangePlan(NextPlan());
                await Task.Delay(1, Token);
            }
        }, Token);
        var batches = new List<IReadOnlyList<EmbeddedWork>>();
        try
        {
            await foreach (var batch in dispatcher.RunAsync(new TestWork(count).ItemsAsync(), Token))
            {
                batches.Add(batch);
                if (batches.Count == 10)
                {
                    pool.Change(executors);
                }
            }
        }
        finally
        {
            Volatile.Write(ref isDone, true);
            await changes;
        }
        AssertEachOnce(count, batches);
        Assert.All(executors, executor => Assert.Equal(0, executor.Running));
        Assert.All(executors, executor => Assert.InRange(executor.MostRunning, 0, executor.MaxConcurrentBatches));
    }

    public static TheoryData<int> Seeds() => [.. Enumerable.Range(1, 40)];
}
