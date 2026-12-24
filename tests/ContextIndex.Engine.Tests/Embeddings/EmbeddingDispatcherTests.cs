// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using ContextIndex.Engine.Embeddings;
using ContextIndex.Engine.Events;
using ContextIndex.Engine.Resources;
using ContextIndex.Engine.Testing;

// Every run gets the token of the test through the property Token and the helper RunAsync, which the analyzer does not follow.
#pragma warning disable xUnit1069

namespace ContextIndex.Engine.Tests.Embeddings;

/// <summary>
/// The dispatcher over devices without a model. Every test has a time limit, so a run that waits for ever fails. Where time matters, the clock
/// is the test's.
/// </summary>
public sealed class EmbeddingDispatcherTests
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

    // Order and distribution.

    [Fact(Timeout = Limit)]
    public async Task Each_item_comes_back_once_with_its_own_vector()
    {
        Func<EmbeddingCall, Task> uneven = async call =>
        {
            if (call.Number % 3 == 0)
            {
                await Task.Delay(call.Number % 4, call.Token);
            }
        };
        var pool = new TestPool([new TestExecutor("a", uneven), new TestExecutor("b", uneven) { MaxConcurrentBatches = 3 }, new TestExecutor("c")]);
        var batches = await RunAsync(Dispatcher(Plan(7, "a", "b", "c"), pool), new TestWork(2_000));
        AssertEachOnce(2_000, batches);
        Assert.All(batches, batch => Assert.InRange(batch.Count, 1, 7));
        Assert.All(batches.SelectMany(batch => batch), item => Assert.Contains(item.Result.DeviceId, new[] { "a", "b", "c" }));
    }

    [Fact(Timeout = Limit)]
    public async Task One_device_gets_the_batches_in_the_order_of_the_work()
    {
        var device = new TestExecutor("a");
        var batches = await RunAsync(Dispatcher(Plan(4, "a"), new TestPool([device])), new TestWork(10));
        Assert.Equal([4, 4, 2], batches.Select(batch => batch.Count));
        Assert.Equal(Enumerable.Range(0, 10).Select(i => (long)i), batches.SelectMany(batch => batch).Select(item => item.Id));
        Assert.Equal(1, device.MostRunning);
    }

    [Fact(Timeout = Limit)]
    public async Task Batches_come_back_in_the_order_in_which_they_finish()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pool = new TestPool([new TestExecutor("slow", _ => gate.Task), new TestExecutor("fast")]);
        var ids = new List<long>();
        await foreach (var batch in Dispatcher(Plan(1, "slow", "fast"), pool).RunAsync(new TestWork(20).ItemsAsync(), Token))
        {
            ids.Add(batch[0].Id);
            if (ids.Count == 19)
            {
                gate.SetResult(); // all others are back while the slow device still has its first batch
            }
        }
        Assert.Equal([.. Enumerable.Range(1, 19).Select(i => (long)i), 0], ids);
    }

    [Fact(Timeout = Limit)]
    public async Task Devices_compute_at_the_same_time_also_when_they_block_their_thread()
    {
        using var both = new Barrier(2);
        Func<EmbeddingCall, Task> meet = call => both.SignalAndWait(TimeSpan.FromSeconds(30), call.Token)
            ? Task.CompletedTask
            : throw new InvalidOperationException("The other device did not start.");
        var pool = new TestPool([new TestExecutor("a", meet), new TestExecutor("b", meet)]);
        AssertEachOnce(2, await RunAsync(Dispatcher(Plan(1, "a", "b"), pool), new TestWork(2)));
    }

    [Fact(Timeout = Limit)]
    public async Task A_device_gets_at_most_as_many_batches_as_it_takes()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var device = new TestExecutor("a", _ => gate.Task) { MaxConcurrentBatches = 3 };
        var run = RunAsync(Dispatcher(Plan(1, "a"), new TestPool([device])), new TestWork(30));
        await UntilAsync(() => device.Running == 3);
        gate.SetResult();
        AssertEachOnce(30, await run);
        Assert.Equal(3, device.MostRunning);
    }

    [Fact(Timeout = Limit)]
    public async Task A_device_with_smaller_batches_leaves_the_rest_for_the_next_one()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var (small, large) = (new TestExecutor("small", _ => gate.Task), new TestExecutor("large", _ => gate.Task));
        var plan = Plan(8, "small", "large") with { MaxBatchTexts = new Dictionary<string, int> { ["small"] = 3, ["unknown"] = 1 } };
        var run = RunAsync(Dispatcher(plan, new TestPool([small, large])), new TestWork(11));
        await UntilAsync(() => small.Running + large.Running == 2);
        gate.SetResult();
        AssertEachOnce(11, await run);
        Assert.Equal(3, small.Calls[0].Texts.Count);
        Assert.Equal(Enumerable.Range(3, 8).Select(i => TestWork.TextOf(i)), large.Calls[0].Texts);
    }

    [Theory(Timeout = Limit)]
    [InlineData(null, 32)]
    [InlineData(0, 1)]
    [InlineData(5_000, 1_000)]
    public async Task The_batch_size_stays_within_its_limits(int? batchTexts, int expected)
    {
        var device = new TestExecutor("a");
        await RunAsync(Dispatcher(Plan(1, "a") with { BatchTexts = batchTexts }, new TestPool([device])), new TestWork(1_100));
        Assert.Equal(expected, device.Calls[0].Texts.Count);
    }

    [Fact(Timeout = Limit)]
    public async Task A_device_that_is_not_in_the_plan_gets_no_work()
    {
        var other = new TestExecutor("other");
        AssertEachOnce(20, await RunAsync(Dispatcher(Plan(2, "a"), new TestPool([other, new TestExecutor("a")])), new TestWork(20)));
        Assert.Empty(other.Calls);
    }

    [Fact(Timeout = Limit)]
    public async Task While_no_device_of_the_plan_is_there_another_one_stands_in()
    {
        var events = new RecordingEventSink();
        TestPool pool = null!;
        var (planned, standIn, late) = (new TestExecutor("a"), new TestExecutor("other"), new TestExecutor("late"));
        // The device of the plan is closed after its second batch, and comes back after the third one of the stand-in.
        Func<EmbeddingCall, Task> before = call =>
        {
            if (call.Number == 2)
            {
                pool.Change(standIn);
            }
            // Later it is busy most of the time, so the other one would get work if it were allowed to.
            return call.Number > 2 ? Task.Delay(20, call.Token) : Task.CompletedTask;
        };
        planned = new TestExecutor("a", before);
        standIn = new TestExecutor("other", call =>
        {
            if (call.Number == 3)
            {
                pool.Change(standIn, late, planned);
            }
            return Task.CompletedTask;
        });
        pool = new TestPool([planned], joining: true);
        var dispatcher = Dispatcher(Plan(1, "a"), pool, options: new() { Events = events });
        // One item at a time: the change of the pool is seen before the next one. From the twentieth on the device of the plan is back.
        var callsBefore = 0;
        var work = new TestWork(40)
        {
            Before = async (item, token) =>
            {
                await Task.Delay(5, token);
                if (item == 20)
                {
                    await UntilAsync(() => planned.Calls.Count >= 3);
                    callsBefore = standIn.Calls.Count;
                }
            },
        };

        AssertEachOnce(40, await RunAsync(dispatcher, work));

        Assert.InRange(callsBefore, 3, 18);
        Assert.Equal(callsBefore, standIn.Calls.Count);
        // It joined together with the device of the plan.
        Assert.Empty(late.Calls);
        Assert.Equal(["a", "other"], events.OfType<EmbeddingDeviceMeasured>().Select(device => device.DeviceId));
        Assert.Equal(40, dispatcher.LastWork.Sum(device => device.Passages));
    }

    [Fact(Timeout = Limit)]
    public async Task A_stand_in_also_takes_over_when_every_device_of_the_plan_was_lost()
    {
        var other = new TestExecutor("other");
        var batches = await RunAsync(
            Dispatcher(Plan(2, "a"), new TestPool([new TestExecutor("a", _ => throw TestExecutor.Lost()), other])), new TestWork(9));
        AssertEachOnce(9, batches);
        Assert.Equal(5, other.Calls.Count);
    }

    [Fact(Timeout = Limit)]
    public async Task Without_work_nothing_is_computed_and_no_device_is_needed()
    {
        var device = new TestExecutor("a");
        Assert.Empty(await RunAsync(Dispatcher(Plan(2, "a"), new TestPool([device])), new TestWork(0)));
        Assert.Empty(device.Calls);
        Assert.Empty(await RunAsync(Dispatcher(Plan(2, "a"), new TestPool([])), new TestWork(0)));
    }

    // Texts and devices that fail.

    [Fact(Timeout = Limit)]
    public async Task A_text_that_fails_keeps_its_error_and_is_not_tried_again()
    {
        var bad = TestWork.TextOf(3);
        Func<string, EmbeddingResult> result = text => text == bad
            ? EmbeddingResult.Failure(new EngineMessage(EngineMessageCodes.EmbeddingTextFailed))
            : EmbeddingResult.Success(new float[] { text.Length });
        var (a, b) = (new TestExecutor("a") { Result = result }, new TestExecutor("b") { Result = result });
        var events = new RecordingEventSink();
        var batches = await RunAsync(Dispatcher(Plan(2, "a", "b"), new TestPool([a, b]), options: new() { Events = events }), new TestWork(10));
        var items = batches.SelectMany(batch => batch).ToList();
        Assert.Equal(10, items.Count);
        var failed = Assert.Single(items, item => item.Result.Error is not null);
        Assert.Equal((3L, EngineMessageCodes.EmbeddingTextFailed), (failed.Id, failed.Result.Error!.Code));
        Assert.NotNull(failed.Result.DeviceId);
        Assert.Equal(1, a.Calls.Concat(b.Calls).Sum(call => call.Texts.Count(text => text == bad)));
        Assert.Equal(9, events.Events.OfType<EmbeddingDeviceMeasured>().Sum(device => device.Passages));
    }

    [Theory(Timeout = Limit)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_batch_of_a_lost_device_goes_to_another_one(bool asResult)
    {
        var lostNow = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var isLost = false;
        var weak = new TestExecutor("weak", call =>
        {
            isLost = call.Number == 3;
            if (isLost)
            {
                lostNow.TrySetResult();
            }
            return isLost && !asResult ? throw TestExecutor.Lost() : Task.CompletedTask;
        })
        {
            Result = text => isLost
                ? EmbeddingResult.Failure(new EngineMessage(EngineMessageCodes.EmbeddingDeviceLost))
                : EmbeddingResult.Success(new float[] { text.Length }),
        };
        // The good device waits with its second batch, so that the weak one certainly comes to its third.
        var good = new TestExecutor("good", call => call.Number == 2 ? lostNow.Task : Task.CompletedTask);
        var events = new RecordingEventSink();
        var scheduler = new TestScheduler();
        var batches = await RunAsync(
            Dispatcher(Plan(5, "weak", "good"), new TestPool([weak, good]), scheduler, new() { Events = events }), new TestWork(200));
        AssertEachOnce(200, batches);
        Assert.Equal(3, weak.Calls.Count);
        Assert.Contains(good.Calls, call => call.Texts.SequenceEqual(weak.Calls[2].Texts));
        var failure = Assert.Single(scheduler.Completions, completion => completion.Error is not null);
        Assert.Equal(("weak", 5, EngineMessageCodes.EmbeddingDeviceLost), (failure.DeviceId, failure.Texts, failure.Error!.Code));
        Assert.Equal(
            [("weak", 10L, EmbeddingDeviceState.Lost), ("good", 190L, EmbeddingDeviceState.Active)],
            events.Events.OfType<EmbeddingDeviceMeasured>().Select(device => (device.DeviceId, device.Passages, device.State)));
    }

    [Fact(Timeout = Limit)]
    public async Task A_device_with_several_batches_is_lost_once_and_all_of_them_move()
    {
        var both = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var told = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var wide = new TestExecutor("wide", async call =>
        {
            if (call.Number == 2)
            {
                both.SetResult();
                await told.Task;
                throw new IOException(); // what the second call sees of the same loss
            }
            await both.Task;
            throw TestExecutor.Lost();
        })
        {
            MaxConcurrentBatches = 2,
        };
        var events = new RecordingEventSink();
        var scheduler = new TestScheduler { OnCompleted = completion => _ = completion.Error is not null && told.TrySetResult() };
        // The other device finishes nothing until the wide one has both batches.
        var good = new TestExecutor("good", _ => both.Task);
        var batches = await RunAsync(Dispatcher(Plan(2, "wide", "good"), new TestPool([wide, good]), scheduler, new() { Events = events }), new TestWork(20));
        AssertEachOnce(20, batches);
        Assert.Equal(2, wide.Calls.Count);
        Assert.Equal(EmbeddingDeviceState.Lost, events.OfType<EmbeddingDeviceMeasured>()[0].State);
    }

    [Fact(Timeout = Limit)]
    public async Task A_device_that_throws_or_returns_too_little_leaves_the_run_as_failed()
    {
        var events = new RecordingEventSink();
        var throwing = new TestExecutor("throwing", _ => throw new IOException("secret text"));
        var pool = new TestPool([throwing, new ShortExecutor(), new TestExecutor("good")]);
        AssertEachOnce(60, await RunAsync(Dispatcher(Plan(3, "throwing", "short", "good"), pool, options: new() { Events = events }), new TestWork(60)));
        Assert.Single(throwing.Calls);
        Assert.Equal(
            [("throwing", EmbeddingDeviceState.Failed), ("short", EmbeddingDeviceState.Failed), ("good", EmbeddingDeviceState.Active)],
            events.Events.OfType<EmbeddingDeviceMeasured>().Select(device => (device.DeviceId, device.State)));
    }

    [Fact(Timeout = Limit)]
    public async Task When_the_last_device_is_lost_the_finished_results_come_before_the_error()
    {
        var device = new TestExecutor("a", call => call.Number == 4 ? throw TestExecutor.Lost() : Task.CompletedTask);
        var ids = new List<long>();
        var error = await Assert.ThrowsAsync<EmbeddingException>(async () =>
        {
            await foreach (var batch in Dispatcher(Plan(2, "a"), new TestPool([device])).RunAsync(new TestWork(100).ItemsAsync(), Token))
            {
                ids.AddRange(batch.Select(item => item.Id));
            }
        });
        Assert.Equal(EngineMessageCodes.EmbeddingDeviceLost, error.ErrorCode);
        Assert.Equal([0, 1, 2, 3, 4, 5], ids);
    }

    [Fact(Timeout = Limit)]
    public async Task Another_error_of_the_last_device_has_a_code_and_keeps_its_cause()
    {
        var pool = new TestPool([new TestExecutor("a", _ => throw new IOException("secret text"))]);
        var error = await Assert.ThrowsAsync<EmbeddingException>(() => RunAsync(Dispatcher(Plan(2, "a"), pool), new TestWork(5)));
        Assert.Equal(EngineMessageCodes.EmbeddingDeviceUnavailable, error.ErrorCode);
        Assert.Equal(nameof(IOException), error.EngineMessage.Args["Error"]);
        Assert.IsType<IOException>(error.InnerException);
        Assert.DoesNotContain("secret", error.Message, StringComparison.Ordinal);
    }

    [Theory(Timeout = Limit)]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Without_a_device_that_works_or_will_join_the_run_ends(bool hasIdleDevice)
    {
        var pool = new TestPool(hasIdleDevice ? [new TestExecutor("a") { MaxConcurrentBatches = 0 }] : []);
        var error = await Assert.ThrowsAsync<EmbeddingException>(() => RunAsync(Dispatcher(Plan(2, "a"), pool), new TestWork(5)));
        Assert.Equal(EngineMessageCodes.EmbeddingDeviceUnavailable, error.ErrorCode);
    }

    [Fact(Timeout = Limit)]
    public async Task A_pool_that_cannot_wait_for_changes_goes_on_with_what_it_has()
    {
        var pool = new TestPool([new TestExecutor("a")], joining: true) { WaitFailure = new IOException() };
        AssertEachOnce(9, await RunAsync(Dispatcher(Plan(2, "a"), pool), new TestWork(9)));
        var empty = new TestPool([], joining: true) { WaitFailure = new IOException() };
        var error = await Assert.ThrowsAsync<EmbeddingException>(() => RunAsync(Dispatcher(Plan(2, "a"), empty), new TestWork(9)));
        Assert.IsType<IOException>(error.InnerException);
    }

    // Devices that join, leave and change.

    [Fact(Timeout = Limit)]
    public async Task A_device_that_joins_late_takes_over_from_one_that_was_lost()
    {
        var first = new TestExecutor("first", call => call.Number == 2 ? throw TestExecutor.Lost() : Task.CompletedTask);
        var late = new TestExecutor("late");
        var pool = new TestPool([first], joining: true);
        var scheduler = new TestScheduler
        {
            OnCompleted = completion =>
            {
                if (completion.Error is not null)
                {
                    pool.Change(first, late); // the lost device is still in the list
                }
            },
        };
        AssertEachOnce(50, await RunAsync(Dispatcher(Plan(5, "first", "late"), pool, scheduler), new TestWork(50)));
        Assert.Equal(2, first.Calls.Count);
        Assert.Equal(9, late.Calls.Count);
    }

    [Fact(Timeout = Limit)]
    public async Task When_all_devices_are_lost_and_none_joins_the_run_ends()
    {
        var pool = new TestPool([new TestExecutor("a", _ => throw TestExecutor.Lost())], joining: true);
        var scheduler = new TestScheduler { OnCompleted = _ => pool.NoMore() };
        var error = await Assert.ThrowsAsync<EmbeddingException>(() => RunAsync(Dispatcher(Plan(5, "a", "b"), pool, scheduler), new TestWork(50)));
        Assert.Equal(EngineMessageCodes.EmbeddingDeviceLost, error.ErrorCode);
    }

    [Fact(Timeout = Limit)]
    public async Task A_device_that_leaves_the_pool_finishes_its_batch_and_can_come_back()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var device = new TestExecutor("a", call => call.Number == 1 ? gate.Task : Task.CompletedTask);
        var pool = new TestPool([device], joining: true);
        var results = new List<IReadOnlyList<EmbeddedWork>>();
        await using var run = Dispatcher(Plan(2, "a"), pool).RunAsync(new TestWork(6).ItemsAsync(), Token).GetAsyncEnumerator(Token);
        var next = run.MoveNextAsync().AsTask();
        await UntilAsync(() => device.Running == 1);
        pool.Change();
        gate.SetResult();
        Assert.True(await next);
        results.Add(run.Current);
        next = run.MoveNextAsync().AsTask();
        await Task.Delay(50, Token);
        Assert.Single(device.Calls);
        pool.Change(device);
        while (await next)
        {
            results.Add(run.Current);
            next = run.MoveNextAsync().AsTask();
        }
        AssertEachOnce(6, results);
    }

    [Fact(Timeout = Limit)]
    public async Task A_device_that_takes_no_work_gets_some_when_the_pool_says_so()
    {
        var device = new TestExecutor("a") { MaxConcurrentBatches = 0 };
        var pool = new TestPool([device], joining: true);
        var run = RunAsync(Dispatcher(Plan(2, "a"), pool), new TestWork(6));
        await Task.Delay(50, Token);
        Assert.Empty(device.Calls);
        device.MaxConcurrentBatches = 1;
        pool.Change(device);
        AssertEachOnce(6, await run);
    }

    // Cancelling and leaving.

    [Fact(Timeout = Limit)]
    public async Task Cancelling_stops_the_devices_and_leaves_nothing_running()
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var (a, b) = (new TestExecutor("a"), new TestExecutor("b", TestExecutor.UntilCancelled) { MaxConcurrentBatches = 2 });
        var events = new RecordingEventSink();
        // Both batches of b are certain, and it has begun them long before the work ends.
        var routed = 0;
        var scheduler = new TestScheduler(_ => routed++ < 2 ? EmbeddingRoute.To("b") : EmbeddingRoute.Automatic);
        var work = new TestWork(1_000) { Before = (i, _) => i == 500 ? UntilAsync(() => b.Running == 2) : Task.CompletedTask };
        var taken = 0;
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await foreach (var batch in Dispatcher(Plan(2, "a", "b"), new TestPool([a, b], joining: true), scheduler, new() { Events = events })
                .RunAsync(work.ItemsAsync(), stop.Token))
            {
                taken++;
                if (b.Running == 2)
                {
                    await stop.CancelAsync();
                }
            }
        });
        Assert.Equal(stop.Token, error.CancellationToken);
        Assert.True(taken > 0);
        Assert.Equal((0, 0), (a.Running, b.Running));
        Assert.True(work.Disposed);
        Assert.InRange(work.Read, 1, 999);
        // A cancelled device has not failed.
        Assert.All(events.Events.OfType<EmbeddingDeviceMeasured>(), device => Assert.Equal(EmbeddingDeviceState.Active, device.State));
        Assert.Equal(2, events.Events.Count);
    }

    [Fact(Timeout = Limit)]
    public async Task A_run_that_is_cancelled_before_it_starts_computes_nothing()
    {
        var device = new TestExecutor("a");
        var dispatcher = Dispatcher(Plan(2, "a"), new TestPool([device]));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await foreach (var batch in dispatcher.RunAsync(new TestWork(5).ItemsAsync(), new CancellationToken(canceled: true)))
            {
                Assert.Fail("No result was expected.");
            }
        });
        Assert.Empty(device.Calls);
        AssertEachOnce(5, await RunAsync(dispatcher, new TestWork(5)));
    }

    [Fact(Timeout = Limit)]
    public async Task Leaving_the_loop_waits_for_a_device_that_cannot_be_stopped()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var (stubborn, fast) = (new TestExecutor("stubborn", _ => gate.Task), new TestExecutor("fast"));
        var work = new TestWork(100);
        var run = Task.Run(async () =>
        {
            await foreach (var batch in Dispatcher(Plan(1, "stubborn", "fast"), new TestPool([stubborn, fast])).RunAsync(work.ItemsAsync(), Token))
            {
                break;
            }
        }, Token);
        await UntilAsync(() => stubborn.Running == 1 && stubborn.Calls[0].Token.IsCancellationRequested);
        Assert.False(run.IsCompleted);
        gate.SetResult();
        await run;
        Assert.Equal(0, stubborn.Running);
        Assert.True(work.Disposed);
    }

    [Fact(Timeout = Limit)]
    public async Task Cancelling_waits_for_a_source_that_does_not_stop_at_once()
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var work = new TestWork(10) { Before = (i, _) => i == 3 ? gate.Task : Task.CompletedTask };
        var next = Dispatcher(Plan(4, "a"), new TestPool([new TestExecutor("a", TestExecutor.UntilCancelled)]))
            .RunAsync(work.ItemsAsync(), stop.Token).GetAsyncEnumerator(stop.Token).MoveNextAsync().AsTask();
        await UntilAsync(() => work.Read == 3);
        await stop.CancelAsync();
        await Task.Delay(30, Token);
        Assert.False(next.IsCompleted);
        gate.SetResult();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => next);
        Assert.True(work.Disposed);
    }

    [Fact(Timeout = Limit)]
    public async Task One_dispatcher_does_one_run_after_the_other()
    {
        var dispatcher = Dispatcher(Plan(2, "a"), new TestPool([new TestExecutor("a")]));
        await foreach (var batch in dispatcher.RunAsync(new TestWork(4).ItemsAsync(), Token))
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => RunAsync(dispatcher, new TestWork(4)));
        }
        AssertEachOnce(4, await RunAsync(dispatcher, new TestWork(4)));
    }

    [Fact]
    public void Wrong_arguments_are_refused()
    {
        var (pool, scheduler, plan) = (new TestPool([]), EmbeddingSchedulers.AllDevices, Plan(1, "a"));
        Assert.Throws<ArgumentNullException>(() => new EmbeddingDispatcher(null!, scheduler, plan));
        Assert.Throws<ArgumentNullException>(() => new EmbeddingDispatcher(pool, null!, plan));
        Assert.Throws<ArgumentNullException>(() => new EmbeddingDispatcher(pool, scheduler, null!));
        Assert.Throws<ArgumentException>(() => new EmbeddingDispatcher(pool, scheduler, new EmbeddingPoolPlan([])));
        Assert.Throws<ArgumentOutOfRangeException>(() => new EmbeddingDispatcher(pool, scheduler, plan, new() { MaxWaitingBatches = 0 }));
        Assert.Throws<ArgumentNullException>(() => new EmbeddingDispatcher(pool, scheduler, plan, new() { Budget = null! }));
        Assert.Throws<ArgumentNullException>(() => new EmbeddingDispatcher(pool, scheduler, plan).RunAsync(null!));
    }

    // Reading and memory.

    [Theory(Timeout = Limit)]
    [InlineData(1)]
    [InlineData(4)]
    public async Task Reading_stops_while_the_caller_takes_nothing(int maxWaitingBatches)
    {
        var pool = new TestPool([new TestExecutor("a"), new TestExecutor("b") { MaxConcurrentBatches = 2 }]);
        var work = new TestWork(1_000);
        var batches = new List<IReadOnlyList<EmbeddedWork>>();
        var most = (maxWaitingBatches + 3) * 5; // what waits and what is finished, and the running batches
        await foreach (var batch in Dispatcher(Plan(5, "a", "b"), pool, options: new() { MaxWaitingBatches = maxWaitingBatches })
            .RunAsync(work.ItemsAsync(), Token))
        {
            if (batches.Count % 40 == 0)
            {
                await Task.Delay(100, Token); // long enough to read everything, if nothing held it back
            }
            // The batch in hand counts as well: the caller has it until it asks for the next one.
            Assert.InRange(work.Read - batches.Sum(done => done.Count), batch.Count, most);
            batches.Add(batch);
        }
        AssertEachOnce(1_000, batches);
    }

    [Fact(Timeout = Limit)]
    public async Task A_slow_source_does_not_hold_up_what_it_has_given()
    {
        var clock = new VirtualTimeProvider();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var device = new TestExecutor("a");
        var work = new TestWork(5) { Before = (i, token) => i == 3 ? gate.Task.WaitAsync(token) : Task.CompletedTask };
        await using var run = Dispatcher(Plan(4, "a"), new TestPool([device]), options: new() { TimeProvider = clock })
            .RunAsync(work.ItemsAsync(), Token).GetAsyncEnumerator(Token);
        var next = run.MoveNextAsync().AsTask();
        await UntilAsync(() => clock.ActiveTimers == 1);
        clock.Advance(EmbeddingDispatcherRun.FillTime - TimeSpan.FromMilliseconds(1));
        await Task.Delay(30, Token);
        Assert.Empty(device.Calls);
        clock.Advance(TimeSpan.FromMilliseconds(1));
        Assert.True(await next);
        Assert.Equal([0, 1, 2], run.Current.Select(item => item.Id));
        gate.SetResult();
        Assert.True(await run.MoveNextAsync());
        Assert.Equal([3, 4], run.Current.Select(item => item.Id));
        Assert.False(await run.MoveNextAsync());
    }

    [Fact(Timeout = Limit)]
    public async Task The_rest_of_a_batch_does_not_wait_for_a_source_that_waits_for_its_results()
    {
        // The device takes 3 of 4 texts, and the source gives the next one only after all 4 are back.
        var done = 0;
        var work = new TestWork(8) { Before = async (i, token) => await UntilAsync(() => i < 4 || Volatile.Read(ref done) >= 4 || token.IsCancellationRequested) };
        var plan = Plan(4, "a") with { MaxBatchTexts = new Dictionary<string, int> { ["a"] = 3 } };
        var batches = new List<IReadOnlyList<EmbeddedWork>>();
        await foreach (var batch in Dispatcher(plan, new TestPool([new TestExecutor("a")])).RunAsync(work.ItemsAsync(), Token))
        {
            batches.Add(batch);
            Volatile.Write(ref done, done + batch.Count);
        }
        AssertEachOnce(8, batches);
    }

    [Fact(Timeout = Limit)]
    public async Task An_error_of_the_source_ends_the_run_with_that_error()
    {
        var device = new TestExecutor("a", TestExecutor.UntilCancelled);
        var work = new TestWork(100)
        {
            Before = async (i, token) =>
            {
                if (i == 7)
                {
                    await UntilAsync(() => device.Running == 1);
                    throw new IOException("the disk");
                }
            },
        };
        var error = await Assert.ThrowsAsync<IOException>(() => RunAsync(Dispatcher(Plan(2, "a"), new TestPool([device])), work));
        Assert.Equal("the disk", error.Message);
        Assert.Equal(0, device.Running);
        Assert.True(work.Disposed);
        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await foreach (var batch in Dispatcher(Plan(2, "a"), new TestPool([device])).RunAsync(NoTextAsync(), Token))
            {
            }
        });
    }

    private static async IAsyncEnumerable<EmbeddingWork> NoTextAsync([EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await Task.CompletedTask;
        yield return new EmbeddingWork(1, null!);
    }

    // Resource budget.

    [Fact(Timeout = Limit)]
    public async Task A_paused_budget_stops_new_batches_only()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var budget = new ResourceBudget();
        var device = new TestExecutor("a", _ => gate.Task);
        await using var run = Dispatcher(Plan(2, "a"), new TestPool([device]), options: new() { Budget = budget })
            .RunAsync(new TestWork(6).ItemsAsync(), Token).GetAsyncEnumerator(Token);
        var next = run.MoveNextAsync().AsTask();
        await UntilAsync(() => device.Running == 1);
        budget.Pause(WorkKind.Embedding);
        gate.SetResult();
        Assert.True(await next);
        next = run.MoveNextAsync().AsTask();
        await Task.Delay(50, Token);
        Assert.Single(device.Calls);
        Assert.False(next.IsCompleted);
        budget.Resume(WorkKind.Embedding);
        Assert.True(await next);
        Assert.True(await run.MoveNextAsync());
        Assert.False(await run.MoveNextAsync());
        Assert.Equal(3, device.Calls.Count);
    }

    [Fact(Timeout = Limit)]
    public async Task A_paused_run_can_be_cancelled()
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var budget = new ResourceBudget();
        budget.Pause(WorkKind.Embedding);
        var device = new TestExecutor("a");
        var next = Dispatcher(Plan(2, "a"), new TestPool([device]), options: new() { Budget = budget })
            .RunAsync(new TestWork(6).ItemsAsync(), stop.Token).GetAsyncEnumerator(stop.Token).MoveNextAsync().AsTask();
        await Task.Delay(30, Token);
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => next);
        Assert.Empty(device.Calls);
    }

    [Fact(Timeout = Limit)]
    public async Task The_thread_limit_counts_the_batches_of_all_devices()
    {
        var budget = new ResourceBudget();
        budget.SetLimits(WorkKind.Embedding, new ResourceLimits { MaxThreads = 2 });
        int running = 0, most = 0;
        Func<EmbeddingCall, Task> count = async _ =>
        {
            var now = Interlocked.Increment(ref running);
            InterlockedMax(ref most, now);
            await Task.Delay(1, Token);
            Interlocked.Decrement(ref running);
        };
        var pool = new TestPool([new TestExecutor("a", count) { MaxConcurrentBatches = 4 }, new TestExecutor("b", count) { MaxConcurrentBatches = 4 }]);
        AssertEachOnce(60, await RunAsync(Dispatcher(Plan(1, "a", "b"), pool, options: new() { Budget = budget }), new TestWork(60)));
        Assert.Equal(2, most);
    }

    private static void InterlockedMax(ref int target, int value)
    {
        int seen;
        while ((seen = Volatile.Read(ref target)) < value && Interlocked.CompareExchange(ref target, value, seen) != seen)
        {
        }
    }

    // The scheduler.

    [Fact(Timeout = Limit)]
    public async Task The_scheduler_sees_the_batch_and_the_devices_and_decides()
    {
        var scheduler = new TestScheduler(request => request.Devices.Any(device => device is { DeviceId: "b", Running: 0 })
            ? EmbeddingRoute.To("b")
            : EmbeddingRoute.Automatic);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var a = new TestExecutor("a", _ => gate.Task) { Info = new(EmbeddingDeviceKind.Cpu) };
        var b = new TestExecutor("b", _ => gate.Task) { MaxConcurrentBatches = 2 };
        var run = RunAsync(Dispatcher(Plan(3, "a", "b"), new TestPool([b, a]), scheduler), new TestWork(8));
        await UntilAsync(() => a.Running + b.Running == 3);
        gate.SetResult();
        AssertEachOnce(8, await run);
        Assert.Contains(b.Calls, call => call.Texts[0] == TestWork.TextOf(0));
        Assert.Equal(TestWork.TextOf(3), a.Calls[0].Texts[0]);
        var first = scheduler.Requests[0];
        Assert.Equal((3, 6L, 0), (first.Texts, first.Characters, first.Holds));
        Assert.Equal<EmbeddingExecutorLoad>([new("a", EmbeddingDeviceKind.Cpu, 0, 1), new("b", EmbeddingDeviceKind.Gpu, 0, 2)], first.Devices);
        Assert.Equal(2, scheduler.Requests[2].RemainingPassages);
        Assert.Equal(0, scheduler.Requests[2].QueuedPassages);
        Assert.Equal(8, scheduler.Requests[2].UnfinishedPassages); // both devices compute three
        Assert.Equal([3, 3, 2], scheduler.Completions.Select(completion => completion.Texts).OrderDescending());
        Assert.All(scheduler.Completions, completion => Assert.Equal(completion.Texts, completion.Tokens));
    }

    [Fact(Timeout = Limit)]
    public async Task A_held_batch_waits_for_the_busy_device()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var (fast, slow) = (new TestExecutor("fast", _ => gate.Task), new TestExecutor("slow"));
        var scheduler = new TestScheduler(request =>
            request.Devices[0].Running == 0 ? EmbeddingRoute.To("fast") : EmbeddingRoute.Hold);
        var run = RunAsync(
            Dispatcher(Plan(1, "fast", "slow"), new TestPool([fast, slow]), scheduler, new() { TimeProvider = new VirtualTimeProvider() }), new TestWork(5));
        await UntilAsync(() => scheduler.RequestCount == 2);
        gate.SetResult();
        AssertEachOnce(5, await run);
        Assert.Empty(slow.Calls);
        Assert.Contains(scheduler.Requests, request => request.Holds == 1);
        Assert.DoesNotContain(scheduler.Requests, request => request.Holds > 1);
    }

    [Fact(Timeout = Limit)]
    public async Task A_hold_ends_after_two_seconds()
    {
        var clock = new VirtualTimeProvider();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var (a, b) = (new TestExecutor("a", _ => gate.Task), new TestExecutor("b", _ => gate.Task));
        var scheduler = new TestScheduler(_ => EmbeddingRoute.Hold);
        var run = RunAsync(Dispatcher(Plan(1, "a", "b"), new TestPool([a, b]), scheduler, new() { TimeProvider = clock }), new TestWork(2));
        await UntilAsync(() => a.Running == 1 && clock.ActiveTimers == 1); // the first one cannot be held: no device was busy
        clock.Advance(TimeSpan.FromSeconds(1.9));
        await Task.Delay(30, Token);
        Assert.Empty(b.Calls);
        clock.Advance(TimeSpan.FromSeconds(0.1));
        await UntilAsync(() => b.Running == 1);
        gate.SetResult();
        AssertEachOnce(2, await run);
        Assert.Equal(2, scheduler.RequestCount);
    }

    [Fact(Timeout = Limit)]
    public async Task A_scheduler_that_always_holds_does_not_stop_a_run()
    {
        var scheduler = new TestScheduler(_ => EmbeddingRoute.Hold);
        var pool = new TestPool([new TestExecutor("a"), new TestExecutor("b")]);
        AssertEachOnce(100, await RunAsync(Dispatcher(Plan(1, "a", "b"), pool, scheduler), new TestWork(100)));
    }

    [Fact(Timeout = Limit)]
    public async Task Mistakes_of_a_scheduler_are_reported_once_and_change_nothing()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var a = new TestExecutor("a", call => call.Number == 1 ? gate.Task : Task.CompletedTask);
        var calls = 0;
        var scheduler = new TestScheduler(request => (calls++ % 3) switch
        {
            0 => EmbeddingRoute.To("nonsense"),
            1 => request.Devices.FirstOrDefault(device => device.Running > 0) is { } busy ? EmbeddingRoute.To(busy.DeviceId) : EmbeddingRoute.Automatic,
            _ => throw new FormatException("secret text"),
        })
        {
            OnCompleted = _ => throw new IOException("secret text"),
        };
        var events = new ContentScanningEventSink("secret text");
        var run = RunAsync(Dispatcher(Plan(1, "a", "b"), new TestPool([a, new TestExecutor("b")]), scheduler, new() { Events = events }), new TestWork(30));
        await UntilAsync(() => scheduler.RequestCount > 10);
        gate.SetResult();
        AssertEachOnce(30, await run);
        Assert.Equal<EmbeddingSchedulerIssue>(
            [
                new(EmbeddingSchedulerProblem.RouteFailed, nameof(FormatException)),
                new(EmbeddingSchedulerProblem.CompletedFailed, nameof(IOException)),
                new(EmbeddingSchedulerProblem.DeviceUnknown, EngineMessageCodes.EmbeddingSchedulerFailed),
                new(EmbeddingSchedulerProblem.DeviceBusy, EngineMessageCodes.EmbeddingSchedulerFailed),
            ],
            events.Events.OfType<EmbeddingSchedulerIssue>().OrderBy(issue => issue.Problem));
        Assert.Empty(events.Findings);
    }

    // The end of a run.

    [Fact(Timeout = Limit)]
    public async Task The_last_batch_of_a_slow_device_is_repeated_by_a_faster_one()
    {
        var clock = new VirtualTimeProvider();
        var slow = new TestExecutor("slow", TestExecutor.UntilCancelled);
        var fast = new TestExecutor("fast", _ =>
        {
            clock.Advance(TimeSpan.FromMilliseconds(10));
            return Task.CompletedTask;
        });
        var events = new RecordingEventSink();
        var scheduler = new TestScheduler();
        var batches = await RunAsync(
            Dispatcher(Plan(2, "slow", "fast") with { RepeatLastBatches = true }, new TestPool([slow, fast]), scheduler, new() { TimeProvider = clock, Events = events }),
            new TestWork(10));
        AssertEachOnce(10, batches);
        Assert.All(batches.SelectMany(batch => batch), item => Assert.Equal("fast", item.Result.DeviceId));
        Assert.Equal(slow.Calls[0].Texts, fast.Calls[^1].Texts);
        Assert.Equal(
            [("slow", 0L, 0L), ("fast", 10L, 10L)],
            events.Events.OfType<EmbeddingDeviceMeasured>().Select(device => (device.DeviceId, device.Passages, device.Tokens)));
        Assert.DoesNotContain(scheduler.Completions, completion => completion.DeviceId == "slow");
    }

    [Fact(Timeout = Limit)]
    public async Task A_device_that_was_fast_enough_gets_its_time_before_its_batch_is_repeated()
    {
        var clock = new VirtualTimeProvider();
        var secondOfB = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        // One text in 2 seconds; the other device had one per second and hangs then.
        var a = new TestExecutor("a", async call =>
        {
            if (call.Number == 1)
            {
                await secondOfB.Task;
                clock.Advance(TimeSpan.FromSeconds(1));
            }
        });
        var b = new TestExecutor("b", async call =>
        {
            if (call.Number == 1)
            {
                await UntilAsync(() => a.Running == 1);
                clock.Advance(TimeSpan.FromSeconds(1));
                return;
            }
            secondOfB.SetResult();
            await TestExecutor.UntilCancelled(call);
        });
        var plan = Plan(1, "b", "a") with { RepeatLastBatches = true };
        var run = RunAsync(Dispatcher(plan, new TestPool([b, a]), options: new() { TimeProvider = clock }), new TestWork(3));
        await UntilAsync(() => a.Calls.Count == 1 && a.Running == 0 && clock.ActiveTimers == 1);
        Assert.Single(a.Calls);
        clock.Advance(TimeSpan.FromSeconds(2));
        AssertEachOnce(3, await run);
        Assert.Equal(b.Calls[1].Texts, a.Calls[1].Texts);
    }

    [Fact(Timeout = Limit)]
    public async Task Without_the_option_nothing_is_computed_twice()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var (slow, fast) = (new TestExecutor("slow", _ => gate.Task), new TestExecutor("fast", _ => Task.Delay(1, Token)));
        var run = RunAsync(Dispatcher(Plan(2, "slow", "fast"), new TestPool([slow, fast])), new TestWork(10));
        await UntilAsync(() => fast.Calls.Count == 4 && fast.Running == 0);
        await Task.Delay(50, Token);
        gate.SetResult();
        AssertEachOnce(10, await run);
        Assert.Equal((1, 4), (slow.Calls.Count, fast.Calls.Count));
    }

    [Theory(Timeout = Limit)]
    [InlineData("slow")]
    [InlineData("fast")]
    public async Task A_repeated_batch_survives_the_loss_of_either_device(string lost)
    {
        var clock = new VirtualTimeProvider();
        var twice = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task EndAsync(string id)
        {
            await twice.Task;
            if (id == lost)
            {
                throw TestExecutor.Lost();
            }
            await gone.Task;
        }
        var slow = new TestExecutor("slow", _ => EndAsync("slow"));
        var fast = new TestExecutor("fast", call =>
        {
            clock.Advance(TimeSpan.FromMilliseconds(10));
            if (call.Number < 3)
            {
                return Task.CompletedTask;
            }
            twice.TrySetResult();
            return EndAsync("fast");
        });
        var scheduler = new TestScheduler
        {
            OnCompleted = completion =>
            {
                if (completion.Error is not null)
                {
                    gone.SetResult();
                }
            },
        };
        var plan = Plan(2, "slow", "fast") with { RepeatLastBatches = true };
        var batches = await RunAsync(Dispatcher(plan, new TestPool([slow, fast]), scheduler, new() { TimeProvider = clock }), new TestWork(6));
        AssertEachOnce(6, batches);
        Assert.Single(batches, batch => batch[0].Id == 0 && batch[0].Result.DeviceId != lost);
    }

    [Fact(Timeout = Limit)]
    public async Task The_loss_of_a_repeat_leaves_the_batch_to_the_device_that_still_computes_it()
    {
        var clock = new VirtualTimeProvider();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var slow = new TestExecutor("slow", _ => gate.Task) { MaxConcurrentBatches = 2 };
        var fast = new TestExecutor("fast", call =>
        {
            clock.Advance(TimeSpan.FromMilliseconds(10));
            return call.Number == 1 ? Task.CompletedTask : throw TestExecutor.Lost();
        });
        var late = new TestExecutor("late");
        var pool = new TestPool([slow, fast]);
        var lost = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        string[] order = ["slow", "slow", "fast"];
        var routed = 0;
        var scheduler = new TestScheduler(_ => routed < order.Length ? EmbeddingRoute.To(order[routed++]) : EmbeddingRoute.Automatic)
        {
            OnCompleted = completion =>
            {
                if (completion.Error is not null)
                {
                    // A free device is there from now on; it would take the batch if the batch waited again.
                    pool.Change(slow, late);
                    lost.SetResult();
                }
            },
        };
        var plan = Plan(1, "slow", "fast", "late") with { RepeatLastBatches = true };
        var run = RunAsync(Dispatcher(plan, pool, scheduler, new() { TimeProvider = clock }), new TestWork(3));
        await lost.Task;
        await Task.Delay(50, Token);
        gate.SetResult();
        AssertEachOnce(3, await run);
        Assert.Equal([TestWork.TextOf(0)], fast.Calls[1].Texts);
        Assert.Empty(late.Calls);
    }

    // What is reported.

    [Fact(Timeout = Limit)]
    public async Task Each_device_that_was_tried_is_measured_once()
    {
        var clock = new VirtualTimeProvider();
        var events = new RecordingEventSink();
        var a = new TestExecutor("a", _ =>
        {
            clock.Advance(TimeSpan.FromSeconds(1));
            return Task.CompletedTask;
        });
        var pool = new TestPool([a])
        {
            Devices =
            [
                new("a", EmbeddingDeviceState.Active), new("broken", EmbeddingDeviceState.Failed), new("different", EmbeddingDeviceState.Inconsistent),
                new("not planned", EmbeddingDeviceState.Failed),
            ],
        };
        await RunAsync(Dispatcher(Plan(5, "a", "broken", "different", "never seen"), pool, options: new() { TimeProvider = clock, Events = events }), new TestWork(12));
        Assert.Equal<EngineEvent>(
            [
                new EmbeddingDeviceMeasured("a", 12, 12, TimeSpan.FromSeconds(3), EmbeddingDeviceState.Active),
                new EmbeddingDeviceMeasured("broken", 0, 0, TimeSpan.Zero, EmbeddingDeviceState.Failed),
                new EmbeddingDeviceMeasured("different", 0, 0, TimeSpan.Zero, EmbeddingDeviceState.Inconsistent),
            ],
            events.Events);
    }

    // Everything together.

    /// <summary>
    /// Devices of different speed that join late, are lost, take a part of a batch or compute several at once; a scheduler that holds and makes
    /// mistakes; a budget that pauses; a source and a caller that stop now and then. Every item still comes back once, and memory stays bounded.
    /// </summary>
    [Theory(Timeout = Limit)]
    [MemberData(nameof(Seeds))]
    public async Task Nothing_is_lost_or_doubled_whatever_happens(int seed)
    {
        const int count = 600;
        var random = new Random(seed);
        var numbers = new ConcurrentQueue<int>(Enumerable.Range(0, 20_000).Select(_ => random.Next(1_000)));
        int Next(int below) => numbers.TryDequeue(out var number) ? number % below : 0;
        Func<EmbeddingCall, Task> Behave(int loss) => async call =>
        {
            switch (Next(6))
            {
                case 0:
                    await Task.Delay(Next(4), call.Token);
                    break;
                case 1:
                    await Task.Yield();
                    break;
            }
            if (call.Number == loss)
            {
                throw call.Number % 2 == 0 ? TestExecutor.Lost() : new IOException();
            }
        };
        var steady = new TestExecutor("steady", Behave(0));
        var executors = new[]
        {
            steady, new TestExecutor("weak", Behave(2 + (seed % 7))), new TestExecutor("wide", Behave(5 + (seed % 11))) { MaxConcurrentBatches = 3 },
            new TestExecutor("late", Behave(0)) { MaxConcurrentBatches = 2 },
        };
        var pool = new TestPool([.. executors.Take(3)], joining: true);
        var budget = new ResourceBudget();
        var scheduler = new TestScheduler(request => Next(8) switch
        {
            0 when request.Holds < 3 => EmbeddingRoute.Hold,
            1 => EmbeddingRoute.To("weak"),
            2 => throw new InvalidOperationException(),
            _ => EmbeddingRoute.Automatic,
        });
        var plan = Plan(6, "steady", "weak", "wide", "late") with
        {
            RepeatLastBatches = seed % 2 == 0,
            MaxBatchTexts = new Dictionary<string, int> { ["wide"] = 4 },
        };
        var work = new TestWork(count) { Before = async (_, token) => await (Next(60) == 0 ? Task.Delay(Next(3), token) : Task.CompletedTask) };
        var batches = new List<IReadOnlyList<EmbeddedWork>>();
        var taken = 0;
        await foreach (var batch in Dispatcher(plan, pool, scheduler, new() { MaxWaitingBatches = 1 + (seed % 5), Budget = budget })
            .RunAsync(work.ItemsAsync(), Token))
        {
            Assert.InRange(work.Read - taken, batch.Count, (1 + (seed % 5) + 7) * 6);
            batches.Add(batch);
            taken += batch.Count;
            switch (Next(20))
            {
                case 0:
                    budget.Pause(WorkKind.Embedding);
                    _ = Task.Delay(2, Token).ContinueWith(_ => budget.Resume(WorkKind.Embedding), TaskScheduler.Default);
                    break;
                case 1:
                    await Task.Delay(Next(5), Token);
                    break;
            }
            if (batches.Count == 10)
            {
                pool.Change(executors);
            }
            if (batches.Count == 30)
            {
                pool.NoMore();
            }
        }
        AssertEachOnce(count, batches);
        Assert.All(executors, executor => Assert.Equal(0, executor.Running));
        Assert.All(executors, executor => Assert.InRange(executor.MostRunning, 0, executor.MaxConcurrentBatches));
    }

    public static TheoryData<int> Seeds() => [.. Enumerable.Range(1, 40)];

    private sealed class ShortExecutor : IEmbeddingExecutor
    {
        public string DeviceId => "short";

        public EmbeddingDeviceInfo Info { get; } = new(EmbeddingDeviceKind.Unknown);

        public int MaxConcurrentBatches => 1;

        public ValueTask<IReadOnlyList<EmbeddingResult>> EmbedPassagesAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken = default) =>
            new([EmbeddingResult.Success(new float[] { 1 })]);
    }
}
