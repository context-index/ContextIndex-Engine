// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Events;
using ContextIndex.Engine.Resources;
using ContextIndex.Engine.Testing;

namespace ContextIndex.Engine.Chat.LlamaCpp.Tests;

/// <summary>What the resource budget of the host changes: where a model runs, how many layers a graphics processor gets, threads and pauses.</summary>
public sealed class ResourceBudgetTests
{
    private const string Card = "gpu-card";
    private const string Second = "gpu-second";
    private const string Inside = "gpu-inside";

    private readonly ResourceBudget _budget = new();

    /// <summary>25 layers of 100 bytes and 50 bytes for the buffers: all of them take 2,550 bytes. The first card has 2,000, the second one 10,000.</summary>
    private readonly FakeBackend _backend = new()
    {
        Layers = 25,
        Memory = new LlamaModelMemory([.. Enumerable.Repeat(80L, 24)], 100, 20, 50),
        Gpus =
        [
            new(Inside, "Inside") { Kind = GpuKind.Integrated, MemoryBytes = 100, SharedMemoryBytes = 4_000 },
            new(Card, "Card") { Kind = GpuKind.Discrete, MemoryBytes = 2_000, SharedMemoryBytes = 90_000 },
            new(Second, "Second") { Kind = GpuKind.Discrete, MemoryBytes = 10_000 },
        ],
    };

    private LlamaCppModelOptions OnGpu => Model.Options with { GpuLayers = LlamaCppModelOptions.AllGpuLayers, Budget = _budget };

    private static ResourceLimits Percent(string id, int percent) => new() { GpuLimits = [new GpuLimit(id, percent)] };

    private GpuPlan Plan(ResourceLimits limits, LlamaCppModelOptions? options = null) =>
        GpuChoice.Plan(options ?? OnGpu, _backend.Gpus, [], limits, _backend.Memory);

    private void Limit(ResourceLimits limits) => _budget.SetLimits(WorkKind.Chat, limits);

    [Fact]
    public async Task At_most_70_percent_of_a_card_are_the_layers_that_fit_into_them()
    {
        Limit(Percent(Card, 70));
        await using var model = await _backend.OpenAsync(OnGpu);
        await model.AskAsync();
        // 1,400 bytes: 50 for the buffers, 100 for each layer with its context, 20 more because the output is larger than a layer.
        Assert.Equal((Card, 13), (model.Status.Gpu?.Id, model.Status.GpuLayers));
        Assert.InRange(_backend.Memory!.BytesFor(13), 0, 1_400);
        Assert.True(_backend.Memory.BytesFor(14) > 1_400);
        Assert.Equal((true, 25), (model.Status.UsesGpu, model.Status.ModelLayers));
        Assert.Equal(EngineMessageCodes.ChatGpuLimited, model.Status.Warning?.Code);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(35)]
    [InlineData(70)]
    [InlineData(99)]
    public void No_card_ever_gets_more_than_its_share(int percent)
    {
        foreach (var gpu in _backend.Gpus)
        {
            var target = Plan(new ResourceLimits { GpuId = gpu.Id, MaxGpuMemoryPercent = percent }).Targets[0];
            var layers = target.IsGpu ? target.MaxLayers ?? 25 : 0;
            var share = ChatMemoryRules.MemoryOf(gpu) * percent / 100;
            Assert.True(_backend.Memory!.BytesFor(layers) <= share, $"{gpu.Id}: {layers} layers");
            Assert.True(layers == 25 || _backend.Memory.BytesFor(layers + 1) > share, $"{gpu.Id}: {layers} layers are too few");
        }
    }

    [Fact]
    public void The_limit_of_a_card_counts_before_the_one_for_all_and_never_adds_layers()
    {
        var limits = new ResourceLimits { MaxGpuMemoryPercent = 10, GpuLimits = [new GpuLimit(Second, 50)] };
        Assert.Null(Plan(limits with { GpuId = Second }).Targets[0].MaxLayers);
        Assert.Equal(1, Plan(limits with { GpuId = Card }).Targets[0].MaxLayers);
        // Fewer layers than the limit allows were asked for.
        var few = Plan(Percent(Card, 70), OnGpu with { GpuLayers = 5 });
        Assert.Equal((null, null), (few.Targets[0].MaxLayers, few.Warning));
        Assert.Equal(13, Plan(Percent(Card, 70), OnGpu with { GpuLayers = 20 }).Targets[0].MaxLayers);
    }

    [Fact]
    public void A_card_without_any_share_is_not_used_and_the_next_one_only_without_a_choice()
    {
        var free = Plan(Percent(Card, 0));
        Assert.Equal((Second, null), (free.Targets[0].Key, free.Warning));
        // The card was chosen: the model does not move to another one by itself.
        var chosen = Plan(Percent(Card, 0), OnGpu with { GpuId = Card });
        Assert.Equal((LlamaTarget.Processor, null), (Assert.Single(chosen.Targets), chosen.Warning));
        var next = Plan(Percent(Card, 0), OnGpu with { GpuId = Card, GpuFallback = LlamaCppGpuFallback.NextGpu });
        Assert.Equal([Second, Inside, LlamaTarget.Processor.Key], next.Targets.Select(target => target.Key));
        Assert.Equal([LlamaTarget.Processor], Plan(new ResourceLimits { MaxGpuMemoryPercent = 0 }).Targets);
    }

    [Fact]
    public void The_fallback_keeps_the_limits_of_every_card()
    {
        var limits = new ResourceLimits { GpuLimits = [new GpuLimit(Card, 70), new GpuLimit(Second, 10), new GpuLimit(Inside, 0)] };
        var plan = Plan(limits, OnGpu with { GpuFallback = LlamaCppGpuFallback.NextGpu });
        Assert.Equal([(Card, 13), (Second, 9), ("#", null)], plan.Targets.Select(target => (target.Key, target.MaxLayers)));
    }

    /// <summary>Whether a limit is kept cannot be known then, so the model stays off the graphics processor.</summary>
    [Fact]
    public void What_is_not_known_counts_as_too_much()
    {
        var limits = Percent(Card, 70);
        var options = OnGpu with { GpuId = Card };
        var withoutSizes = GpuChoice.Plan(options, _backend.Gpus, [], limits);
        Assert.Equal((LlamaTarget.Processor, EngineMessageCodes.ChatGpuLimited), (withoutSizes.Targets[0], withoutSizes.Warning));
        var withoutMemory = GpuChoice.Plan(options, [_backend.Gpus[1] with { MemoryBytes = 0 }], [], limits, _backend.Memory);
        Assert.Equal((LlamaTarget.Processor, EngineMessageCodes.ChatGpuLimited), (withoutMemory.Targets[0], withoutMemory.Warning));
        // A library that does not describe its devices: it can be the limited card.
        Assert.Equal(LlamaTarget.Processor, GpuChoice.Plan(OnGpu, null, [], limits, _backend.Memory).Targets[0]);
        Assert.Equal(LlamaTarget.Processor, GpuChoice.Plan(OnGpu, null, [], Percent(Card, 0), _backend.Memory).Targets[0]);
        Assert.Equal(new LlamaTarget(null, 0), GpuChoice.Plan(OnGpu, null, [], Percent(Card, 100), _backend.Memory).Targets[0]);
    }

    [Fact]
    public async Task The_choice_of_the_budget_counts_before_the_options()
    {
        Limit(new ResourceLimits { GpuId = Second });
        await using var model = await _backend.OpenAsync(OnGpu with { GpuIndex = 0 });
        await model.AskAsync();
        Assert.Equal((Second, 25, null), (model.Status.Gpu?.Id, model.Status.GpuLayers, model.Status.Warning));
        Limit(new ResourceLimits { GpuId = "gpu-gone" });
        await model.AskAsync();
        Assert.Equal((false, EngineMessageCodes.GpuAdapterMissing), (model.Status.UsesGpu, model.Status.Warning?.Code));
    }

    [Fact]
    public async Task A_changed_limit_moves_the_model_at_the_next_answer_and_only_when_it_matters()
    {
        var sink = new RecordingEventSink();
        await using var model = await _backend.OpenAsync(OnGpu with { Events = sink });
        await model.AskAsync();
        Assert.Equal((0, null), (_backend.MemoryCalls, model.Status.Warning));
        Limit(Percent(Card, 70));
        await model.AskAsync();
        await model.AskAsync();
        // The same number of layers: nothing is loaded again.
        Limit(Percent(Card, 71));
        await model.AskAsync();
        Limit(Percent(Second, 1));
        await model.AskAsync();
        Limit(new ResourceLimits { AllowGpu = false, MaxGpuMemoryPercent = 5 });
        await model.AskAsync();
        Limit(new ResourceLimits { AllowGpu = false });
        await model.AskAsync();
        Assert.Equal([25, 13, 25, 0], _backend.LoadedLayers);
        Assert.Equal([Card, Card, Card, "cpu"], _backend.Targets);
        Assert.Equal((1, null), (_backend.LiveWeights, model.Status.Warning));
        Assert.Equal(Enumerable.Repeat(ModelUnloadReason.Requested, 3), sink.Events.OfType<ModelUnloaded>().Select(unloaded => unloaded.Reason));
    }

    [Fact]
    public async Task A_model_that_another_answer_uses_stays_where_it_is()
    {
        await using var model = await _backend.OpenAsync(OnGpu with { MaxParallelGenerations = 2 });
        await using (var running = model.GenerateAsync(Model.Question, Model.Ct).GetAsyncEnumerator(Model.Ct))
        {
            Assert.True(await running.MoveNextAsync());
            Limit(Percent(Card, 70));
            Assert.Equal("Hello world", (await model.AskAsync()).Text);
            Assert.Equal((1, 1), (_backend.Loads, _backend.LiveWeights));
        }
        await model.AskAsync();
        Assert.Equal([25, 13], _backend.LoadedLayers);
        Assert.Equal(1, _backend.LiveWeights);
    }

    [Fact]
    public async Task A_model_without_layers_on_a_graphics_processor_ignores_their_limits()
    {
        await using var model = await _backend.OpenAsync(Model.Options with { Budget = _budget });
        await model.AskAsync();
        Limit(new ResourceLimits { GpuId = Card, MaxGpuMemoryPercent = 50 });
        await model.AskAsync();
        // The memory is asked once, at the one load: to check the whole model fits the computer's own memory, not for a graphics
        // processor's limits.
        Assert.Equal((1, 1, null), (_backend.Loads, _backend.MemoryCalls, model.Status.Warning));
    }

    [Fact]
    public async Task Loading_ahead_keeps_the_limits_too()
    {
        Limit(Percent(Card, 70));
        await using var model = await _backend.OpenAsync(OnGpu);
        await model.LoadAsync(Model.Ct);
        Assert.Equal([13], _backend.LoadedLayers);
    }

    [Fact]
    public async Task The_threads_are_limited_from_answer_to_answer()
    {
        await using var model = await _backend.OpenAsync(OnGpu with { Threads = 6 });
        await model.AskAsync();
        Assert.Equal(6, _backend.Settings?.Threads);
        Limit(new ResourceLimits { MaxThreads = 2 });
        await model.AskAsync();
        Assert.Equal(2, _backend.Settings?.Threads);
        Limit(new ResourceLimits { MaxThreads = 64 });
        await model.AskAsync();
        Assert.Equal((6, 1), (_backend.Settings?.Threads, _backend.Loads));
    }

    [Fact]
    public async Task While_the_work_is_paused_nothing_is_loaded_and_no_token_is_computed()
    {
        _budget.Pause(WorkKind.Chat);
        await using var model = await _backend.OpenAsync(OnGpu);
        var answer = model.AskAsync();
        await Task.Delay(50, Model.Ct);
        Assert.Equal((false, 0), (answer.IsCompleted, _backend.Loads));
        // The limits of the moment it goes on count.
        Limit(Percent(Card, 70));
        _budget.Resume(WorkKind.Chat);
        Assert.Equal("Hello world", (await answer).Text);
        Assert.Equal([13], _backend.LoadedLayers);

        await using var running = model.GenerateAsync(Model.Question, Model.Ct).GetAsyncEnumerator(Model.Ct);
        Assert.True(await running.MoveNextAsync());
        _budget.Pause(WorkKind.Chat);
        var next = running.MoveNextAsync().AsTask();
        await Task.Delay(50, Model.Ct);
        Assert.False(next.IsCompleted);
        _budget.Resume(WorkKind.Chat);
        Assert.True(await next);
    }

    [Fact]
    public async Task A_paused_answer_can_be_cancelled_and_does_not_keep_the_model_open()
    {
        _budget.Pause(WorkKind.Chat);
        var model = await _backend.OpenAsync(OnGpu);
        using var cancel = new CancellationTokenSource();
        var cancelled = model.AskAsync(cancellationToken: cancel.Token);
        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled);
        var waiting = model.AskAsync();
        await model.DisposeAsync();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => waiting);
        Assert.Equal(0, _backend.Loads);
    }

    [Fact]
    public async Task An_application_can_test_its_limits_with_the_made_up_runtime()
    {
        var card = new GpuAdapter(Card, "Card") { Kind = GpuKind.Discrete, MemoryBytes = 2_000L << 20 };
        var runtime = new LlamaCppTestRuntime { Gpus = [card] };
        Limit(Percent(Card, 70));
        await using var model = await runtime.OpenAsync(OnGpu, Model.Ct);
        await model.AskAsync();
        Assert.Equal((14, 25), (model.Status.GpuLayers, model.Status.ModelLayers));
        runtime.LayerMemoryBytes = 0;
        Limit(Percent(Card, 60));
        await model.AskAsync();
        Assert.Equal((false, EngineMessageCodes.ChatGpuLimited), (model.Status.UsesGpu, model.Status.Warning?.Code));
    }
}
