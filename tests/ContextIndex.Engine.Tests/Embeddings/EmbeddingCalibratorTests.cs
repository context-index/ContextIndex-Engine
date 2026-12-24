// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Collections.Concurrent;
using ContextIndex.Engine.Embeddings;
using ContextIndex.Engine.Embeddings.Onnx;
using ContextIndex.Engine.Testing;

// Every comparison gets the token of the test through the helper CompareAsync, which the analyzer does not follow.
#pragma warning disable xUnit1069

namespace ContextIndex.Engine.Tests.Embeddings;

/// <summary>
/// Comparing devices without a model, on a clock of the test: a call takes as long as the test says, so noise is a table of numbers and no result
/// depends on the computer.
/// </summary>
public sealed class EmbeddingCalibratorTests
{
    private const int Limit = 60_000;

    /// <summary>The calls of one batch that warm a device up.</summary>
    private const int WarmUp = 2;

    /// <summary>One batch, and each round is one pass.</summary>
    private static readonly EmbeddingCalibrationOptions OnePass = new() { MinRoundTime = TimeSpan.Zero };

    private readonly VirtualTimeProvider _clock = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string[] Texts(int count) => [.. Enumerable.Range(1, count).Select(i => new string('x', i))];

    /// <summary>A device whose n-th measured round takes the n-th number of seconds; the last one repeats. Warming up takes a second.</summary>
    private TestExecutor Device(string id, params double[] rounds) => new(id, call =>
    {
        _clock.Advance(TimeSpan.FromSeconds(call.Number <= WarmUp ? 1 : rounds[Math.Min(call.Number - WarmUp, rounds.Length) - 1]));
        return Task.CompletedTask;
    });

    private Task<EmbeddingCalibration> CompareAsync(EmbeddingCalibrationOptions options, int texts, params IEmbeddingExecutor[] devices) =>
        EmbeddingCalibrator.CompareAsync(devices, Texts(texts), options with { TimeProvider = _clock }, Token);

    private static (string, double[]) Speeds(string id, params double[] speeds) => (id, speeds);

    // The choice of a winner: numbers only.

    [Theory]
    [InlineData("equal speeds", new[] { 10d, 10, 10 }, new[] { 10d, 10, 10 }, null)]
    [InlineData("less than the lead", new[] { 10.4, 10.4, 10.4 }, new[] { 10d, 10, 10 }, null)]
    [InlineData("a narrow lead in all rounds", new[] { 10.6, 10.7, 10.6 }, new[] { 10d, 10, 10 }, "a")]
    [InlineData("a narrow lead without one round", new[] { 10.6, 10.3, 10.7 }, new[] { 10d, 10, 10 }, null)]
    [InlineData("just narrow, one round lost", new[] { 11.9, 9.0, 11.9 }, new[] { 10d, 10, 10 }, null)]
    [InlineData("just large, one round lost", new[] { 12.1, 9.0, 12.1 }, new[] { 10d, 10, 10 }, "a")]
    [InlineData("the other one is faster", new[] { 10d, 10, 10 }, new[] { 20d, 19, 21 }, "b")]
    [InlineData("one lucky round", new[] { 10d, 50, 10 }, new[] { 10d, 10, 10 }, null)]
    [InlineData("a slow moment of the whole computer", new[] { 20d, 5, 20 }, new[] { 10d, 2.5, 10 }, "a")]
    [InlineData("the medians lead, the rounds do not", new[] { 10d, 12, 30 }, new[] { 10d, 11.9, 11 }, null)]
    [InlineData("the rounds lead, the medians do not", new[] { 12d, 30, 12.5 }, new[] { 10d, 14, 13 }, null)]
    [InlineData("a large lead in two rounds, but nearly equal medians", new[] { 13d, 9, 26 }, new[] { 10d, 12.9, 20 }, null)]
    [InlineData("two rounds are not enough", new[] { 20d, 20 }, new[] { 10d, 10 }, null)]
    [InlineData("no time was measured", new[] { 20d, 0, 20 }, new[] { 10d, 10, 10 }, null)]
    [InlineData("a large lead may lose one round of seven", new[] { 9d, 20, 20, 20, 20, 20, 20 }, new[] { 10d, 10, 10, 10, 10, 10, 10 }, "a")]
    [InlineData("a large lead may not lose two rounds of seven", new[] { 9d, 9, 20, 20, 20, 20, 20 }, new[] { 10d, 10, 10, 10, 10, 10, 10 }, null)]
    [InlineData("a large lead may lose two rounds of eight", new[] { 9d, 9, 20, 20, 20, 20, 20, 20 }, new[] { 10d, 10, 10, 10, 10, 10, 10, 10 }, "a")]
    public void The_winner_leads_by_more_than_the_noise(string why, double[] a, double[] b, string? winner)
    {
        Assert.True(winner == EmbeddingCalibrator.FindFastest([Speeds("a", a), Speeds("b", b)], 0.05), why);
        // The order of the devices never decides.
        Assert.True(winner == EmbeddingCalibrator.FindFastest([Speeds("b", b), Speeds("a", a)], 0.05), why);
    }

    [Fact]
    public void A_winner_leads_every_other_device()
    {
        var (fast, close, slow) = (Speeds("fast", 30, 30, 30), Speeds("close", 29.5, 29.5, 29.5), Speeds("slow", 10, 10, 10));
        Assert.Equal("fast", EmbeddingCalibrator.FindFastest([slow, fast], 0.05));
        Assert.Null(EmbeddingCalibrator.FindFastest([slow, close, fast], 0.05));
        Assert.Equal("fast", EmbeddingCalibrator.FindFastest([slow, close, fast], 0.01));
        Assert.Null(EmbeddingCalibrator.FindFastest([fast], 0.05));
        Assert.Null(EmbeddingCalibrator.FindFastest([], 0.05));
    }

    /// <summary>Random noise with fixed seeds: up to 15 % per measurement, and in every fifth round another program takes half of the computer.</summary>
    [Theory]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(7)]
    public void Noise_does_not_make_a_slower_device_win(int rounds)
    {
        var random = new Random(9 + rounds);
        var (wrong, right, equal) = (0, 0, 0);
        const int Comparisons = 10_000;
        for (var i = 0; i < Comparisons; i++)
        {
            double[] load = [.. Enumerable.Range(0, rounds).Select(_ => random.Next(5) == 0 ? 0.5 : 1)];
            wrong += Winner(11, 10) == "b" ? 1 : 0;
            right += Winner(13, 10) == "a" ? 1 : 0;
            equal += Winner(10, 10) is null ? 0 : 1;

            string? Winner(double a, double b) => EmbeddingCalibrator.FindFastest([Measured("a", a, load), Measured("b", b, load)], 0.05);
        }
        Assert.True(wrong < Comparisons * 0.01, $"A device that is a tenth slower won {wrong} times.");
        Assert.True(right > Comparisons * 0.85, $"A device that is 30 % faster was found {right} times.");
        // Between equal devices a wrong winner costs nothing, but it should be rare.
        Assert.True(equal < Comparisons * 0.13, $"Equal devices had a winner {equal} times.");

        (string, double[]) Measured(string id, double speed, double[] load) =>
            (id, [.. load.Select(share => speed * share * (0.85 + random.NextDouble() * 0.3))]);
    }

    // The measurement.

    [Fact(Timeout = Limit)]
    public async Task The_faster_device_wins_and_each_one_has_its_median_round()
    {
        var started = _clock.GetUtcNow();
        var result = await CompareAsync(OnePass, 10, Device("cpu", 4, 5, 8), Device("gpu", 2.5, 2, 1));
        Assert.Equal("gpu", result.Fastest);
        Assert.Equal(3, result.Rounds);
        Assert.Empty(result.Failures);
        Assert.Equal(
            [new("cpu", 10, 10, TimeSpan.FromSeconds(5)), new EmbeddingDeviceMeasurement("gpu", 10, 10, TimeSpan.FromSeconds(2))], result.Devices);
        Assert.Equal(started + TimeSpan.FromSeconds(4 + 17 + 5.5), result.MeasuredAt);
    }

    [Fact(Timeout = Limit)]
    public async Task An_even_number_of_rounds_gives_the_lower_of_the_two_middle_ones()
    {
        var result = await CompareAsync(OnePass with { Rounds = 4 }, 12, Device("a", 1, 2, 3, 4), Device("b", 12));
        Assert.Equal((4, TimeSpan.FromSeconds(3)), (result.Rounds, result.Devices[0].Duration));
    }

    [Fact(Timeout = Limit)]
    public async Task Two_rounds_warm_up_and_the_order_alternates()
    {
        var order = new ConcurrentQueue<string>();
        var result = await CompareAsync(OnePass, 5, Recorded("a"), Recorded("b"), Recorded("c"));
        Assert.Equal("abc abc abc cba abc", string.Join(' ', order.Chunk(3).Select(round => string.Concat(round))));
        // The first two calls take ten seconds each; none of that is in the result.
        Assert.All(result.Devices, device => Assert.Equal(TimeSpan.FromSeconds(1), device.Duration));

        TestExecutor Recorded(string id) => new(id, call =>
        {
            order.Enqueue(id);
            _clock.Advance(TimeSpan.FromSeconds(call.Number <= WarmUp ? 10 : 1));
            return Task.CompletedTask;
        });
    }

    [Fact(Timeout = Limit)]
    public async Task Devices_never_work_at_the_same_time()
    {
        TestExecutor[] devices = [];
        var most = 0;
        devices = [.. new[] { "a", "b" }.Select(id => new TestExecutor(id, async _ =>
        {
            most = Math.Max(most, devices.Count(device => device.Running > 0));
            await Task.Yield();
            _clock.Advance(TimeSpan.FromSeconds(1));
        })
        { MaxConcurrentBatches = 3 })];
        await CompareAsync(OnePass with { BatchTexts = 1 }, 9, devices);
        Assert.Equal(1, most);
        Assert.All(devices, device => Assert.Equal(9 * (WarmUp + 3), device.Calls.Count));
    }

    [Fact(Timeout = Limit)]
    public async Task A_fast_device_repeats_the_texts_until_the_round_is_long_enough()
    {
        var options = new EmbeddingCalibrationOptions { MinRoundTime = TimeSpan.FromSeconds(1) };
        var fast = Device("fast", 0.3);
        var slow = Device("slow", 3);
        var result = await CompareAsync(options, 10, fast, slow);
        // Four passes of 0.3 seconds, and one of three.
        Assert.Equal([(40, 1.2), (10, 3)], result.Devices.Select(device => (device.Texts, device.Duration.TotalSeconds)));
        Assert.Equal((WarmUp + 3 * 4, WarmUp + 3), (fast.Calls.Count, slow.Calls.Count));
        Assert.Equal(40, result.Devices[0].Tokens);
        Assert.Equal("fast", result.Fastest);
    }

    [Theory(Timeout = Limit)]
    [InlineData(32, new[] { 32, 32, 6 })]
    [InlineData(70, new[] { 70 })]
    [InlineData(1_000, new[] { 70 })]
    public async Task The_texts_go_to_the_device_in_batches(int batchTexts, int[] expected)
    {
        var device = Device("a", 1);
        await CompareAsync(OnePass with { BatchTexts = batchTexts }, 70, device);
        Assert.Equal(expected, device.Calls.Take(expected.Length).Select(call => call.Texts.Count));
        Assert.Equal(Texts(70), device.Calls.Take(expected.Length).SelectMany(call => call.Texts));
    }

    /// <summary>Each call waits for the others: with fewer calls at the same time the test would end in its time limit.</summary>
    [Fact(Timeout = Limit)]
    public async Task A_device_gets_as_many_calls_at_the_same_time_as_it_takes()
    {
        var together = new Barrier(3);
        var device = new TestExecutor("a", call =>
        {
            Assert.True(together.SignalAndWait(Limit, call.Token));
            return Task.CompletedTask;
        })
        { MaxConcurrentBatches = 3 };
        await CompareAsync(OnePass with { BatchTexts = 1 }, 3, device);
        Assert.Equal((3, 3 * (WarmUp + 3)), (device.MostRunning, device.Calls.Count));
    }

    [Fact(Timeout = Limit)]
    public async Task The_calls_at_the_same_time_have_a_limit()
    {
        var device = new TestExecutor("a", _ => Task.Delay(1, Token)) { MaxConcurrentBatches = int.MaxValue };
        await CompareAsync(OnePass with { BatchTexts = 1 }, 200, device);
        Assert.InRange(device.MostRunning, 1, EmbeddingCalibrator.MaxCalls);
    }

    [Fact(Timeout = Limit)]
    public async Task One_device_alone_is_measured_but_does_not_win()
    {
        var result = await CompareAsync(OnePass, 10, Device("a", 1));
        Assert.Null(result.Fastest);
        Assert.Equal(10, Assert.Single(result.Devices).TextsPerSecond, 6);
    }

    [Fact(Timeout = Limit)]
    public async Task The_result_does_not_change_with_the_list_of_the_caller()
    {
        List<IEmbeddingExecutor> devices = [];
        List<string> texts = [.. Texts(4)];
        var changing = new TestExecutor("a", _ =>
        {
            devices.Clear();
            texts.Clear();
            return Task.CompletedTask;
        });
        devices.AddRange([changing, Device("b", 1)]);
        var result = await EmbeddingCalibrator.CompareAsync(devices, texts, OnePass with { TimeProvider = _clock }, Token);
        Assert.Equal(["a", "b"], result.Devices.Select(device => device.DeviceId));
        Assert.All(changing.Calls, call => Assert.Equal(4, call.Texts.Count));
    }

    // Devices that fail.

    /// <summary>A device that fails at once is the "fastest" one by the clock.</summary>
    [Fact(Timeout = Limit)]
    public async Task A_device_that_returns_errors_is_left_out()
    {
        var broken = new TestExecutor("broken")
        {
            Result = text => text.Length == 3
                ? EmbeddingResult.Failure(new EngineMessage(EngineMessageCodes.EmbeddingTextFailed))
                : EmbeddingResult.Success(new float[] { 1 }),
        };
        var result = await CompareAsync(OnePass, 5, broken, Device("a", 1), Device("b", 3));
        Assert.Equal("a", result.Fastest);
        Assert.Equal(["a", "b"], result.Devices.Select(device => device.DeviceId));
        Assert.Equal([new("broken", EmbeddingDeviceState.Failed) { Error = EngineMessageCodes.EmbeddingTextFailed }], result.Failures);
        Assert.Single(broken.Calls);
    }

    [Fact(Timeout = Limit)]
    public async Task Every_kind_of_failure_has_its_state_and_code()
    {
        TestExecutor[] devices =
        [
            new("lost", _ => throw TestExecutor.Lost()),
            new("lost text") { Result = _ => EmbeddingResult.Failure(new EngineMessage(EngineMessageCodes.EmbeddingDeviceLost)) },
            new("exception", _ => throw new InvalidDataException("secret path")),
            new("cancelled by itself", _ => throw new OperationCanceledException()),
            new("closed") { MaxConcurrentBatches = 0 },
        ];
        var result = await CompareAsync(OnePass, 5, [.. devices, new ShortExecutor()]);
        Assert.Equal(
            [
                new("lost", EmbeddingDeviceState.Lost) { Error = EngineMessageCodes.EmbeddingDeviceLost },
                new("lost text", EmbeddingDeviceState.Lost) { Error = EngineMessageCodes.EmbeddingDeviceLost },
                new("exception", EmbeddingDeviceState.Failed) { Error = nameof(InvalidDataException) },
                new("cancelled by itself", EmbeddingDeviceState.Failed) { Error = nameof(OperationCanceledException) },
                new("closed", EmbeddingDeviceState.Failed) { Error = EngineMessageCodes.EmbeddingDeviceUnavailable },
                new EmbeddingDeviceStatus("short", EmbeddingDeviceState.Failed) { Error = nameof(InvalidOperationException) },
            ],
            result.Failures);
        Assert.Empty(result.Devices);
        Assert.Equal((null, 0), (result.Fastest, result.Rounds));
    }

    [Fact(Timeout = Limit)]
    public async Task A_device_lost_on_the_way_drops_out_and_the_others_go_on()
    {
        var lost = new TestExecutor("lost", call =>
        {
            _clock.Advance(TimeSpan.FromSeconds(0.1));
            return call.Number == WarmUp + 3 ? throw TestExecutor.Lost() : Task.CompletedTask;
        });
        var result = await CompareAsync(OnePass with { Rounds = 5 }, 10, Device("a", 1), lost, Device("b", 2));
        Assert.Equal(("a", 5), (result.Fastest, result.Rounds));
        Assert.Equal(["a", "b"], result.Devices.Select(device => device.DeviceId));
        Assert.Equal(EmbeddingDeviceState.Lost, Assert.Single(result.Failures).State);
        Assert.Equal(WarmUp + 3, lost.Calls.Count);
    }

    /// <summary>The next device must not begin while calls of the failed one still run.</summary>
    [Fact(Timeout = Limit)]
    public async Task A_failure_stops_the_other_calls_of_the_device_and_is_the_one_reported()
    {
        var both = new Barrier(2);
        var failing = new TestExecutor("failing", async call =>
        {
            both.SignalAndWait(Limit, Token);
            if (call.Texts[0].Length == 1)
            {
                throw TestExecutor.Lost();
            }
            await TestExecutor.UntilCancelled(call);
        })
        { MaxConcurrentBatches = 2 };
        var running = -1;
        var next = new TestExecutor("next", _ =>
        {
            running = Math.Max(running, failing.Running);
            return Task.CompletedTask;
        });
        var result = await CompareAsync(OnePass with { BatchTexts = 1 }, 2, failing, next);
        Assert.Equal(EngineMessageCodes.EmbeddingDeviceLost, Assert.Single(result.Failures).Error);
        Assert.Equal((0, 2), (running, failing.Calls.Count));
    }

    [Fact(Timeout = Limit)]
    public async Task The_original_exception_of_each_failed_device_is_in_the_result_but_not_in_its_text()
    {
        var thrown = new InvalidDataException("secret path");
        var broken = new TestExecutor("broken", _ => throw thrown);
        var error = new EngineMessage(EngineMessageCodes.EmbeddingTextFailed);
        var refusing = new TestExecutor("refusing") { Result = _ => EmbeddingResult.Failure(error) };
        var result = await CompareAsync(OnePass, 5, broken, Device("a", 1), refusing);
        Assert.Equal(["broken", "refusing"], result.Exceptions.Keys.Order());
        Assert.Same(thrown, result.Exceptions["broken"]);
        Assert.Equal(error.Code, Assert.IsType<EmbeddingException>(result.Exceptions["refusing"]).ErrorCode);
        Assert.Equal(nameof(InvalidDataException), result.Failures[0].Error);
        Assert.DoesNotContain("secret", result.ToString() + string.Concat(result.Failures));

        Assert.Empty((await CompareAsync(OnePass, 5, Device("a", 1))).Exceptions);
        Assert.Equal(new EmbeddingCalibration([], null), new EmbeddingCalibration([], null));
    }

    /// <summary>The device fails in call <paramref name="at"/>; the devices before it in that round were measured, the ones after it were not.</summary>
    [Theory(Timeout = Limit)]
    [InlineData(1, 0, 1, 0)]
    [InlineData(WarmUp, 0, 2, 1)]
    [InlineData(WarmUp + 1, 0, 3, 2)]
    [InlineData(WarmUp + 2, 1, 3, 4)]
    [InlineData(WarmUp + 5, 4, 7, 6)]
    public async Task With_StopAtFirstFailure_no_device_is_measured_after_a_failure(int at, int complete, int before, int after)
    {
        var failing = new TestExecutor("failing", call =>
        {
            _clock.Advance(TimeSpan.FromSeconds(1));
            return call.Number == at ? throw TestExecutor.Lost() : Task.CompletedTask;
        });
        var (first, last) = (Device("first", 1), Device("last", 2));
        var options = OnePass with { Rounds = 5, StopAtFirstFailure = true };
        var result = await CompareAsync(options, 10, first, failing, last);

        Assert.Equal((before, at, after), (first.Calls.Count, failing.Calls.Count, last.Calls.Count));
        Assert.Equal(EmbeddingDeviceState.Lost, Assert.Single(result.Failures).State);
        Assert.Equal("failing", Assert.Single(result.Exceptions).Key);
        // Four complete rounds would be enough for "first" to win.
        Assert.Equal((null, complete), (result.Fastest, result.Rounds));
        string[] measured = complete == 0 ? [] : ["first", "last"];
        Assert.Equal(measured, result.Devices.Select(device => device.DeviceId));
    }

    [Fact(Timeout = Limit)]
    public async Task StopAtFirstFailure_changes_nothing_without_a_failure()
    {
        var result = await CompareAsync(OnePass with { StopAtFirstFailure = true }, 10, Device("cpu", 4, 5, 8), Device("gpu", 2.5, 2, 1));
        Assert.Equal(("gpu", 3, 2), (result.Fastest, result.Rounds, result.Devices.Count));
    }

    // Time limit and cancellation.

    [Theory(Timeout = Limit)]
    [InlineData(2, null)]
    [InlineData(3, "fast")]
    [InlineData(4, "fast")]
    public async Task After_the_time_limit_the_complete_rounds_count_when_there_are_enough(int complete, string? winner)
    {
        var fast = Device("fast", 1);
        // Hangs in the round after the complete ones; the clock then reaches the limit.
        var slow = new TestExecutor("slow", call =>
        {
            if (call.Number <= WarmUp + complete)
            {
                _clock.Advance(TimeSpan.FromSeconds(2));
                return Task.CompletedTask;
            }
            _clock.Advance(TimeSpan.FromSeconds(100));
            return TestExecutor.UntilCancelled(call);
        });
        var result = await CompareAsync(OnePass with { Rounds = 9 }, 10, fast, slow);
        Assert.Equal((winner, complete), (result.Fastest, result.Rounds));
        Assert.Equal([10, 5], result.Devices.Select(device => device.TextsPerSecond));
        // Stopped by the limit, not broken.
        Assert.Empty(result.Failures);
    }

    [Fact(Timeout = Limit)]
    public async Task The_time_limit_includes_the_warm_up()
    {
        var hanging = new TestExecutor("hanging", call =>
        {
            _clock.Advance(TimeSpan.FromSeconds(90));
            return TestExecutor.UntilCancelled(call);
        });
        var result = await CompareAsync(OnePass, 10, hanging, Device("a", 1));
        Assert.Equal((null, 0), (result.Fastest, result.Rounds));
        Assert.Empty(result.Devices);
        Assert.Empty(result.Failures);
        Assert.Equal(0, _clock.ActiveTimers);
    }

    /// <summary>The warm-up of both devices takes 160 seconds, more than the 90 seconds of the rounds; a round takes 20.</summary>
    [Theory(Timeout = Limit)]
    [InlineData(null, 0)]
    [InlineData(159, 0)]
    [InlineData(200, 4)]
    public async Task With_WarmUpTimeLimit_the_time_limit_begins_after_the_warm_up(int? warmUpSeconds, int complete)
    {
        var result = await CompareAsync(
            OnePass with { Rounds = 9, WarmUpTimeLimit = warmUpSeconds is { } seconds ? TimeSpan.FromSeconds(seconds) : null }, 10, Slow("a"), Slow("b"));
        Assert.Equal(complete, result.Rounds);
        Assert.Equal(complete == 0 ? 0 : 2, result.Devices.Count);
        Assert.Empty(result.Failures);
        Assert.Empty(result.Exceptions);
        Assert.Equal(0, _clock.ActiveTimers);

        TestExecutor Slow(string id) => new(id, call =>
        {
            _clock.Advance(TimeSpan.FromSeconds(call.Number <= WarmUp ? 40 : 10));
            call.Token.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        });
    }

    [Fact(Timeout = Limit)]
    public async Task A_device_that_hangs_in_the_warm_up_is_stopped_by_its_limit()
    {
        var started = _clock.GetUtcNow();
        var hanging = new TestExecutor("hanging", call =>
        {
            _clock.Advance(TimeSpan.FromSeconds(10));
            return TestExecutor.UntilCancelled(call);
        });
        var next = Device("next", 1);
        var options = OnePass with { WarmUpTimeLimit = TimeSpan.FromSeconds(10), StopAtFirstFailure = true };
        var result = await CompareAsync(options, 10, hanging, next);
        Assert.Equal((null, 0, 0), (result.Fastest, result.Rounds, result.Failures.Count));
        Assert.Equal((1, 0), (hanging.Calls.Count, next.Calls.Count));
        Assert.Equal(started + TimeSpan.FromSeconds(10), result.MeasuredAt);
    }

    [Theory(Timeout = Limit)]
    [InlineData(1)]
    [InlineData(WarmUp + 2)]
    public async Task Cancelling_gives_no_result_and_waits_for_the_device(int at)
    {
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var returned = false;
        var device = new TestExecutor("a", async call =>
        {
            if (call.Number == at)
            {
                await cancel.CancelAsync();
                await Task.Delay(20, Token);
                returned = true;
                // Not an exception of cancellation: it must not count as a fault of the device either.
                throw new InvalidDataException();
            }
        });
        var exception = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => EmbeddingCalibrator.CompareAsync([device, Device("b", 1)], Texts(3), OnePass with { TimeProvider = _clock }, cancel.Token));
        Assert.Equal(cancel.Token, exception.CancellationToken);
        Assert.True(returned);
        Assert.Equal(at, device.Calls.Count);
    }

    // Arguments.

    [Fact]
    public void Wrong_arguments_are_refused_before_a_device_works()
    {
        var device = Device("a", 1);
        Refused<ArgumentNullException>(null!, ["x"]);
        Refused<ArgumentNullException>([device], null!);
        Refused<ArgumentException>([], ["x"]);
        Refused<ArgumentException>([device, null!], ["x"]);
        Refused<ArgumentException>([device, Device("a", 1)], ["x"]);
        Refused<ArgumentException>([Device("", 1)], ["x"]);
        Refused<ArgumentException>([device], []);
        Refused<ArgumentException>([device], ["x", null!]);
        Refused<ArgumentNullException>([device], ["x"], new() { TimeProvider = null! });
        EmbeddingCalibrationOptions[] outside =
        [
            new() { Rounds = 2 }, new() { MinLead = 0.009 }, new() { MinLead = double.NaN }, new() { MinLead = double.PositiveInfinity },
            new() { MinRoundTime = TimeSpan.FromTicks(-1) }, new() { TimeLimit = TimeSpan.Zero }, new() { TimeLimit = Timeout.InfiniteTimeSpan },
            new() { TimeLimit = TimeSpan.FromDays(1.1) }, new() { WarmUpTimeLimit = TimeSpan.Zero },
            new() { WarmUpTimeLimit = Timeout.InfiniteTimeSpan }, new() { WarmUpTimeLimit = TimeSpan.FromDays(1.1) }, new() { BatchTexts = 0 }, new() { BatchTexts = 1_001 },
        ];
        Assert.All(outside, options => Refused<ArgumentOutOfRangeException>([device], ["x"], options));
        Assert.Empty(device.Calls);

        static void Refused<T>(IReadOnlyList<IEmbeddingExecutor> devices, IReadOnlyList<string> texts, EmbeddingCalibrationOptions? options = null)
            where T : ArgumentException =>
            Assert.Throws<T>(() => { _ = EmbeddingCalibrator.CompareAsync(devices, texts, options, Token); });
    }

    // The key of a stored result.

    private static readonly VectorSpace Space = new("model", "1", 4, EmbeddingPooling.Mean, EmbeddingNormalization.L2);

    [Fact]
    public void A_key_depends_on_every_value_but_not_on_the_order_of_the_devices()
    {
        var key = EmbeddingCalibrationKey.For(Space, ["cpu", "gpu:0"], ["driver 1", "tuning 8"]);
        Assert.Equal(key, EmbeddingCalibrationKey.For(Space, ["gpu:0", "cpu", "cpu"], ["driver 1", "tuning 8"]));
        string[] others =
        [
            EmbeddingCalibrationKey.For(new("model", "2", 4, EmbeddingPooling.Mean, EmbeddingNormalization.L2), ["cpu", "gpu:0"], ["driver 1", "tuning 8"]),
            EmbeddingCalibrationKey.For(Space, ["cpu", "gpu:1"], ["driver 1", "tuning 8"]),
            EmbeddingCalibrationKey.For(Space, ["cpu"], ["driver 1", "tuning 8"]),
            EmbeddingCalibrationKey.For(Space, ["cpu", "gpu:0"], ["driver 2", "tuning 8"]),
            EmbeddingCalibrationKey.For(Space, ["cpu", "gpu:0"], ["tuning 8", "driver 1"]),
            EmbeddingCalibrationKey.For(Space, ["cpu", "gpu:0"], ["driver 1"]),
            EmbeddingCalibrationKey.For(Space, ["cpu", "gpu:0"], []),
            // The same characters, cut at other places.
            EmbeddingCalibrationKey.For(Space, ["cpu", "gpu:0"], ["driver 1|8:tuning 8"]),
            EmbeddingCalibrationKey.For(Space, ["cpu", "gpu:0"], ["driver 1tuning 8"]),
            EmbeddingCalibrationKey.For(Space, ["cpu", "gpu:0", "driver 1"], ["tuning 8"]),
        ];
        Assert.Equal(others.Length + 1, others.Append(key).Distinct().Count());
    }

    /// <summary>A key is stored: another one after an update would make every application measure again.</summary>
    [Fact]
    public void A_key_stays_the_same_in_later_versions_and_contains_no_value()
    {
        var space = new VectorSpace("model", "1", 4, EmbeddingPooling.Mean, EmbeddingNormalization.L2, textFormat: "text-1");
        Assert.Equal(
            ContentHash.Compute("calibration-1|1|32:model|1|4|Mean|L2|default|text-1|2|3:cpu|5:gpu:0|1|8:driver 1"),
            EmbeddingCalibrationKey.For(space, ["gpu:0", "cpu"], ["driver 1"]));
    }

    [Fact]
    public void A_key_needs_a_device_and_no_value_may_be_null()
    {
        Assert.Throws<ArgumentException>(() => EmbeddingCalibrationKey.For(Space, [], []));
        Assert.Throws<ArgumentException>(() => EmbeddingCalibrationKey.For(Space, ["cpu", ""], []));
        Assert.Throws<ArgumentException>(() => EmbeddingCalibrationKey.For(Space, ["cpu"], [null!]));
        Assert.Throws<ArgumentNullException>(() => EmbeddingCalibrationKey.For(null!, ["cpu"], []));
        Assert.Throws<ArgumentNullException>(() => EmbeddingCalibrationKey.For(Space, null!, []));
        Assert.Throws<ArgumentNullException>(() => EmbeddingCalibrationKey.For(Space, ["cpu"], null!));
    }

    private sealed class ShortExecutor : IEmbeddingExecutor
    {
        public string DeviceId => "short";

        public EmbeddingDeviceInfo Info { get; } = new(EmbeddingDeviceKind.Gpu);

        public int MaxConcurrentBatches => 1;

        public ValueTask<IReadOnlyList<EmbeddingResult>> EmbedPassagesAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken = default) =>
            new([EmbeddingResult.Success(new float[] { 1 })]);
    }
}
