// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Resources;

namespace ContextIndex.Engine.Chat.LlamaCpp.Tests;

/// <summary>The share of the time a device computes for answers, with a clock that jumps, so that every number is exact.</summary>
public sealed class BusyTimeTests
{
    [Fact]
    public void A_gpu_with_its_own_limit_of_the_time_does_not_take_the_general_one()
    {
        var limits = new ResourceLimits { MaxGpuTimePercent = 80, GpuLimits = [new GpuLimit("a", 100) { MaxTimePercent = 30 }, new GpuLimit("b", 50)] };
        Assert.Equal((30, 80, 80), (limits.GetMaxGpuTimePercent("a"), limits.GetMaxGpuTimePercent("b"), limits.GetMaxGpuTimePercent(null)));
        Assert.Equal(30, TimeLimit.Of(limits, 1, 1, "a").Gpu);
        Assert.Throws<ArgumentOutOfRangeException>(() => new GpuLimit("a", 100) { MaxTimePercent = 0 });
    }

    private const string Card = "gpu-card";
    private const string Second = "gpu-second";

    private static readonly TimeSpan Step = TimeSpan.FromMilliseconds(10);

    private readonly ResourceBudget _budget = new();
    private readonly JumpingTime _time = new() { Late = TimeSpan.FromMilliseconds(15) };
    private readonly FakeBackend _backend;
    private readonly Dictionary<string, TimeSpan> _busy = [];
    private int _computing;
    private int _mostComputing;

    public BusyTimeTests()
    {
        _backend = new FakeBackend
        {
            Layers = 25,
            Answer = [.. Enumerable.Repeat("a", 400)],
            Gpus = [new(Card, "Card") { Kind = GpuKind.Discrete }, new(Second, "Second") { Kind = GpuKind.Discrete }],
            OnNextOn = target => Compute(target, Step),
        };
    }

    private LlamaCppModelOptions OnProcessor => Model.Options with { Budget = _budget, TimeProvider = _time };

    private LlamaCppModelOptions OnGpu => OnProcessor with { GpuLayers = LlamaCppModelOptions.AllGpuLayers };

    private static ChatModelRequest Long => Model.Question with { MaxOutputTokens = 1000 };

    private void Limit(ResourceLimits limits) => _budget.SetLimits(WorkKind.Chat, limits);

    private void Compute(LlamaTarget target, TimeSpan time)
    {
        var computing = Interlocked.Increment(ref _computing);
        lock (_busy)
        {
            _mostComputing = Math.Max(_mostComputing, computing);
            _busy[target.Key] = _busy.GetValueOrDefault(target.Key) + time;
        }
        _time.Spend(time);
        Interlocked.Decrement(ref _computing);
    }

    /// <summary>The share of all the time since the test began. The device may be ahead by its share of the window, and by one step.</summary>
    private void AssertShare(int percent, string device)
    {
        var busy = _busy[device].TotalSeconds;
        var all = _time.Now.TotalSeconds;
        var most = ((all + BusyTimeDevice.Window.TotalSeconds) * percent / 100) + Step.TotalSeconds;
        Assert.True(busy <= most + 1e-6, $"{busy} s of {all} s are more than {percent} %");
        Assert.True(busy >= all * percent / 100 * 0.98, $"{busy} s of {all} s are far less than {percent} %");
    }

    [Theory]
    [InlineData(5)]
    [InlineData(30)]
    [InlineData(50)]
    [InlineData(90)]
    public async Task An_answer_keeps_a_graphics_processor_busy_for_its_share_of_the_time_although_every_timer_is_late(int percent)
    {
        Limit(new ResourceLimits { MaxGpuTimePercent = percent });
        await using var model = await _backend.OpenAsync(OnGpu);
        var (text, usage) = await model.AskAsync(Long);
        Assert.Equal((400, 400), (text.Length, usage?.OutputTokens));
        AssertShare(percent, Card);
        Assert.Equal((percent, null), (model.Status.MaxGpuTimePercent, model.Status.MaxCpuTimePercent));
    }

    [Theory]
    [InlineData(25)]
    [InlineData(75)]
    public async Task The_same_counts_for_the_processor(int percent)
    {
        Limit(new ResourceLimits { MaxCpuTimePercent = percent, MaxGpuTimePercent = 1 });
        await using var model = await _backend.OpenAsync(OnProcessor);
        await model.AskAsync(Long);
        AssertShare(percent, LlamaTarget.Processor.Key);
        Assert.Equal((null, percent), (model.Status.MaxGpuTimePercent, model.Status.MaxCpuTimePercent));
    }

    [Theory]
    [InlineData(30)]
    [InlineData(70)]
    public async Task Answers_at_the_same_time_share_one_limit_and_take_turns(int percent)
    {
        Limit(new ResourceLimits { MaxGpuTimePercent = percent });
        await using var model = await _backend.OpenAsync(OnGpu with { MaxParallelGenerations = 3 });
        // The first tokens wait for each other, so that all three run at the same time from then on.
        using var together = new Barrier(3);
        _backend.OnStart = () => Assert.True(together.SignalAndWait(TimeSpan.FromSeconds(30)));
        var usages = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => Task.Run(() => model.AskAsync(Long))));
        Assert.All(usages, answer => Assert.Equal(400, answer.Usage?.OutputTokens));
        Assert.Equal((3, 1), (_backend.MostGenerations, _mostComputing));
        AssertShare(percent, Card);
    }

    [Fact]
    public async Task The_turns_go_from_answer_to_answer()
    {
        var device = BusyTimeDevice.Of(_budget, WorkKind.Chat, Card, _time, maxConcurrent: 1);
        await device.EnterAsync(Model.Ct);
        // Three answers queue up. Each one whose step ended queues up again, behind the others.
        var queue = new Queue<Task>([device.EnterAsync(Model.Ct), device.EnterAsync(Model.Ct), device.EnterAsync(Model.Ct)]);
        for (var step = 0; step < 9; step++)
        {
            device.Leave();
            await queue.Dequeue().WaitAsync(TimeSpan.FromSeconds(30), Model.Ct);
            Assert.All(queue, waiting => Assert.False(waiting.IsCompleted));
            queue.Enqueue(device.EnterAsync(Model.Ct));
        }
    }

    [Fact]
    public async Task A_device_with_several_permits_lets_that_many_turns_run_at_once_and_holds_back_the_next()
    {
        var device = BusyTimeDevice.Of(_budget, WorkKind.Embedding, Card, _time, maxConcurrent: 3);
        await Task.WhenAll(device.EnterAsync(Model.Ct), device.EnterAsync(Model.Ct), device.EnterAsync(Model.Ct));
        var fourth = device.EnterAsync(Model.Ct);
        await Task.Delay(50, Model.Ct);
        Assert.False(fourth.IsCompleted);
        device.Leave();
        await fourth.WaitAsync(TimeSpan.FromSeconds(30), Model.Ct);
    }

    [Fact]
    public async Task A_later_caller_that_asks_for_more_turns_widens_the_device_for_everyone()
    {
        var first = BusyTimeDevice.Of(_budget, WorkKind.Embedding, "grows", _time, maxConcurrent: 1);
        var wider = BusyTimeDevice.Of(_budget, WorkKind.Embedding, "grows", _time, maxConcurrent: 3);
        Assert.Same(first, wider);
        await Task.WhenAll(wider.EnterAsync(Model.Ct), wider.EnterAsync(Model.Ct), wider.EnterAsync(Model.Ct));
        var fourth = wider.EnterAsync(Model.Ct);
        await Task.Delay(50, Model.Ct);
        Assert.False(fourth.IsCompleted);

        // A later ask for fewer turns than were already given never takes any away.
        var narrower = BusyTimeDevice.Of(_budget, WorkKind.Embedding, "grows", _time, maxConcurrent: 1);
        Assert.Same(first, narrower);
        wider.Leave();
        await fourth.WaitAsync(TimeSpan.FromSeconds(30), Model.Ct);
    }

    /// <summary>
    /// With a frozen clock, every <see cref="BusyTimeDevice.Computed"/> call adds exactly its own duration to the device's used time (the time
    /// before and after it cancel out). Enough concurrent calls make a lost update from a missing lock near-certain to show up as less used time
    /// than every call's duration adds up to.
    /// </summary>
    [Fact]
    public void Concurrent_calls_to_Computed_do_not_lose_time_to_a_race()
    {
        var device = BusyTimeDevice.Of(new ResourceBudget(), WorkKind.Embedding, "race-device", new ManualTime(), maxConcurrent: 16);
        const int threads = 16;
        const int perThread = 2_000;
        var duration = TimeSpan.FromMilliseconds(1);
        Parallel.For(0, threads, _ =>
        {
            for (var i = 0; i < perThread; i++)
            {
                device.Computed(duration, 100);
            }
        });
        var expectedUsedMs = threads * perThread * duration.TotalMilliseconds;
        var expectedRestMs = expectedUsedMs - BusyTimeDevice.Window.TotalMilliseconds;
        Assert.InRange(device.Rest(100).TotalMilliseconds, expectedRestMs - 1, expectedRestMs + 1);
    }

    [Fact]
    public async Task Models_with_the_same_budget_share_a_device_and_other_devices_and_budgets_are_free()
    {
        Limit(new ResourceLimits { MaxGpuTimePercent = 40 });
        await using var one = await _backend.OpenAsync(OnGpu);
        await using var two = await _backend.OpenAsync(OnGpu);
        await Task.WhenAll(one.AskAsync(Long), two.AskAsync(Long));
        Assert.Equal((2, 1), (_backend.Loads, _mostComputing));
        AssertShare(40, Card);

        Assert.Same(
            BusyTimeDevice.Of(_budget, WorkKind.Chat, Card, _time, maxConcurrent: 1),
            BusyTimeDevice.Of(_budget, WorkKind.Chat, Card, _time, maxConcurrent: 1));
        Assert.NotSame(
            BusyTimeDevice.Of(_budget, WorkKind.Chat, Card, _time, maxConcurrent: 1),
            BusyTimeDevice.Of(_budget, WorkKind.Chat, Second, _time, maxConcurrent: 1));
        Assert.NotSame(
            BusyTimeDevice.Of(_budget, WorkKind.Chat, Card, _time, maxConcurrent: 1),
            BusyTimeDevice.Of(new ResourceBudget(), WorkKind.Chat, Card, _time, maxConcurrent: 1));
        Assert.NotSame(
            BusyTimeDevice.Of(_budget, WorkKind.Chat, Card, _time, maxConcurrent: 1),
            BusyTimeDevice.Of(_budget, WorkKind.Embedding, Card, _time, maxConcurrent: 1));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(100)]
    public async Task Without_a_limit_nothing_waits_and_answers_compute_at_the_same_time(int? percent)
    {
        Limit(new ResourceLimits { MaxGpuTimePercent = percent, MaxCpuTimePercent = percent });
        _backend.Answer = ["Hello"];
        _backend.PromptParts = 3;
        _backend.OnPromptPart = _ => Assert.Fail("The prompt is read as a whole.");
        using var together = new Barrier(2);
        _backend.OnNextOn = _ => Assert.True(together.SignalAndWait(TimeSpan.FromSeconds(30)));
        await using var model = await _backend.OpenAsync(OnGpu with { MaxParallelGenerations = 2 });
        await Task.WhenAll(Task.Run(() => model.AskAsync()), Task.Run(() => model.AskAsync()));
        Assert.Equal(TimeSpan.Zero, _time.Now);
        Assert.Equal((null, null), (model.Status.MaxGpuTimePercent, model.Status.MaxCpuTimePercent));
    }

    /// <summary>Which of the two computed cannot be told apart, so a step counts for both and the lower share wins.</summary>
    [Theory]
    [InlineData(20, 60, 20)]
    [InlineData(60, 20, 20)]
    [InlineData(30, null, 30)]
    [InlineData(null, 30, 30)]
    public async Task A_model_on_both_devices_keeps_both_limits(int? gpu, int? processor, int percent)
    {
        Limit(new ResourceLimits { MaxGpuTimePercent = gpu, MaxCpuTimePercent = processor });
        await using var model = await _backend.OpenAsync(OnGpu with { GpuLayers = 10, MaxParallelGenerations = 2 });
        await Task.WhenAll(model.AskAsync(Long), model.AskAsync(Long));
        AssertShare(percent, Card);
        Assert.Equal((gpu, processor), (model.Status.MaxGpuTimePercent, model.Status.MaxCpuTimePercent));
    }

    [Fact]
    public async Task The_status_shows_the_limit_that_counts_now()
    {
        _backend.Answer = ["Hello"];
        Limit(new ResourceLimits { MaxGpuTimePercent = 30, MaxCpuTimePercent = 60 });
        await using var model = await _backend.OpenAsync(OnGpu);
        Assert.Equal((false, null, null), (model.Status.IsLoaded, model.Status.MaxGpuTimePercent, model.Status.MaxCpuTimePercent));
        await model.AskAsync();
        Assert.Equal((30, null), (model.Status.MaxGpuTimePercent, model.Status.MaxCpuTimePercent));
        // It does not ask for another place: the model stays loaded.
        Limit(new ResourceLimits { MaxGpuTimePercent = 45 });
        Assert.Equal(45, model.Status.MaxGpuTimePercent);
        await model.AskAsync();
        Assert.Equal(1, _backend.Loads);
        Limit(new ResourceLimits { MaxGpuTimePercent = 45, MaxCpuTimePercent = 60, AllowGpu = false });
        await model.AskAsync();
        Assert.Equal((null, 60), (model.Status.MaxGpuTimePercent, model.Status.MaxCpuTimePercent));
        await model.UnloadAsync(Model.Ct);
        Assert.Null(model.Status.MaxCpuTimePercent);
    }

    [Fact]
    public async Task It_counts_beside_the_share_of_the_memory()
    {
        _backend.Memory = new LlamaModelMemory([.. Enumerable.Repeat(80L, 24)], 100, 20, 50);
        _backend.Gpus = [new(Card, "Card") { Kind = GpuKind.Discrete, MemoryBytes = 2_000 }];
        Limit(new ResourceLimits { GpuLimits = [new GpuLimit(Card, 70)], MaxGpuTimePercent = 50 });
        await using var model = await _backend.OpenAsync(OnGpu);
        await model.AskAsync(Long);
        Assert.Equal((13, 50), (model.Status.GpuLayers, model.Status.MaxGpuTimePercent));
        AssertShare(50, Card);
    }

    [Fact]
    public async Task The_device_rests_between_the_parts_of_a_long_prompt()
    {
        var parts = new List<TimeSpan>();
        _backend.Answer = ["Hello"];
        _backend.PromptParts = 4;
        _backend.OnPromptPart = target =>
        {
            parts.Add(_time.Now);
            Compute(target, TimeSpan.FromSeconds(1));
        };
        _time.Late = TimeSpan.Zero;
        Limit(new ResourceLimits { MaxGpuTimePercent = 25 });
        await using var model = await _backend.OpenAsync(OnGpu);
        Assert.Equal("Hello", (await model.AskAsync()).Text);
        // One second of computing is one of four, less the window at the beginning.
        Assert.Equal([0, 3.75, 7.75, 11.75], parts.Select(part => Math.Round(part.TotalSeconds, 2)));
    }

    [Fact]
    public async Task A_higher_limit_ends_a_long_rest_and_the_time_before_counts()
    {
        _backend.Answer = ["Hello", "world"];
        _backend.OnNextOn = target => Compute(target, TimeSpan.FromSeconds(10));
        // 10 seconds of 1 percent would be a rest of more than 16 minutes.
        Limit(new ResourceLimits { MaxGpuTimePercent = 1 });
        _time.OnWait = number =>
        {
            if (number == 5)
            {
                Limit(ResourceLimits.None);
            }
        };
        await using var model = await _backend.OpenAsync(OnGpu);
        await model.AskAsync();
        Assert.InRange(_time.Now.TotalSeconds, 30, 36);
    }

    [Fact]
    public async Task A_resting_answer_can_be_cancelled_and_paused_and_leaves_the_device_to_others()
    {
        var resting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var time = new ManualTime();
        var steps = 0;
        _backend.OnNextOn = _ =>
        {
            time.Advance(TimeSpan.FromSeconds(10));
            if (Interlocked.Increment(ref steps) == 1)
            {
                resting.SetResult();
            }
        };
        Limit(new ResourceLimits { MaxGpuTimePercent = 1 });
        var model = await _backend.OpenAsync(OnGpu with { TimeProvider = time, MaxParallelGenerations = 2 });
        using var cancel = new CancellationTokenSource();
        var cancelled = model.AskAsync(Long, cancel.Token);
        await resting.Task;
        var waiting = model.AskAsync(Long);
        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled);
        // The other answer has its turn now, and rests as well: the time of the first one counts for both.
        await Task.Delay(50, Model.Ct);
        Assert.Equal((false, 1), (waiting.IsCompleted, steps));
        await model.DisposeAsync();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => waiting);
        Assert.Equal((0, 0), (_backend.LiveWeights, _backend.LiveGenerations));
        await BusyTimeDevice.Of(_budget, WorkKind.Chat, Card, time, maxConcurrent: 1).EnterAsync(Model.Ct).WaitAsync(TimeSpan.FromSeconds(10), Model.Ct);
    }

    [Fact]
    public async Task Work_that_is_paused_while_the_device_rests_does_not_go_on()
    {
        var steps = 0;
        _backend.OnNextOn = target =>
        {
            steps++;
            Compute(target, TimeSpan.FromSeconds(1));
        };
        _time.OnWait = number =>
        {
            if (number == 1)
            {
                _budget.Pause(WorkKind.Chat);
            }
        };
        _backend.Answer = ["Hello", "world"];
        Limit(new ResourceLimits { MaxGpuTimePercent = 50 });
        await using var model = await _backend.OpenAsync(OnGpu);
        var answer = model.AskAsync();
        await Task.Delay(100, Model.Ct);
        Assert.Equal((false, 1), (answer.IsCompleted, steps));
        _budget.Resume(WorkKind.Chat);
        Assert.Equal("Helloworld", (await answer).Text);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public async Task After_a_failure_the_answer_begins_again_and_the_limit_of_the_new_device_counts(int promptParts)
    {
        void Fail(LlamaTarget target)
        {
            if (target.IsGpu)
            {
                throw new ChatFailureException(new EngineMessage(EngineMessageCodes.ChatModelFailed));
            }
            Compute(target, Step);
        }
        _backend.PromptParts = promptParts;
        _backend.OnPromptPart = Fail;
        _backend.OnNextOn = Fail;
        Limit(new ResourceLimits { MaxGpuTimePercent = 10, MaxCpuTimePercent = 50 });
        await using var model = await _backend.OpenAsync(OnGpu with { GpuFallback = LlamaCppGpuFallback.Processor });
        Assert.Equal(400, (await model.AskAsync(Long)).Text.Length);
        AssertShare(50, LlamaTarget.Processor.Key);
        Assert.Equal((null, 50), (model.Status.MaxGpuTimePercent, model.Status.MaxCpuTimePercent));
    }
}
