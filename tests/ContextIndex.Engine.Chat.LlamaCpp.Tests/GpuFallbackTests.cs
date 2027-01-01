// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Events;
using ContextIndex.Engine.Hardware;
using ContextIndex.Engine.Testing;

namespace ContextIndex.Engine.Chat.LlamaCpp.Tests;

/// <summary>Which device a model gets, and what happens when a graphics processor fails.</summary>
public sealed class GpuFallbackTests
{
    private const string Card = "gpu-card";
    private const string Second = "gpu-second";
    private const string Inside = "gpu-inside";

    private static readonly LlamaCppModelOptions OnGpu = Model.Options with { GpuLayers = LlamaCppModelOptions.AllGpuLayers };

    /// <summary>The integrated one comes first in the order of llama.cpp.</summary>
    private readonly FakeBackend _backend = new()
    {
        Layers = 25,
        Gpus =
        [
            new(Inside, "Inside") { Kind = GpuKind.Integrated, SharedMemoryBytes = 32 },
            new(Card, "Card") { Kind = GpuKind.Discrete },
            new(Second, "Second") { Kind = GpuKind.Discrete },
        ],
    };

    private static ChatFailureException Failure(string code = EngineMessageCodes.ChatModelFailed) => new(EngineMessage.Create(code, ("Error", "lost")));

    private void Lose(params string[] ids) => _backend.OnNextOn = target =>
    {
        if (ids.Contains(target.Key))
        {
            throw Failure();
        }
    };

    [Fact]
    public async Task A_discrete_card_is_taken_before_an_integrated_one_and_the_status_says_what_runs_where()
    {
        await using var model = await _backend.OpenAsync(OnGpu);
        await model.AskAsync();
        Assert.Equal([Card], _backend.Targets);
        Assert.Equal((Card, GpuKind.Discrete, 25, 25, 2500L), (
            model.Status.Gpu?.Id, model.Status.Gpu?.Kind, model.Status.GpuLayers, model.Status.ModelLayers, model.Status.GpuMemoryBytes));
        Assert.True(model.Status.UsesGpu);
        Assert.Null(model.Status.Warning);
        await model.UnloadAsync();
        Assert.Equal((null, 0, null), (model.Status.Gpu, model.Status.GpuLayers, model.Status.GpuMemoryBytes));
    }

    [Fact]
    public async Task MaxGpuMemoryBytes_limits_the_layers_of_a_model_opened_without_a_pool()
    {
        _backend.Memory = new LlamaModelMemory([.. Enumerable.Repeat(80L, 24)], 100, 20, 50);
        var expected = _backend.Memory.LayersWithin(1_100);
        Assert.InRange(expected, 1, 24);

        await using var model = await _backend.OpenAsync(OnGpu with { MaxGpuMemoryBytes = 1_100 });
        await model.AskAsync();

        Assert.Equal(expected, model.Status.GpuLayers);
        Assert.Equal(EngineMessageCodes.ChatGpuLimited, model.Status.Warning?.Code);
    }

    [Fact]
    public async Task A_card_without_the_free_memory_for_the_estimate_is_skipped_before_the_native_load()
    {
        _backend.Memory = new LlamaModelMemory([.. Enumerable.Repeat(80L, 24)], 100, 20, 50);
        var required = _backend.Memory.BytesFor(25);
        _backend.Gpus = [.. _backend.Gpus.Select(gpu => gpu.Id == Card ? gpu with { FreeMemoryBytes = required - 1 } : gpu)];

        await using var model = await _backend.OpenAsync(OnGpu with { GpuFallback = LlamaCppGpuFallback.NextGpu });
        await model.AskAsync();

        // The card was never asked to load the weights: only the next one, without its own free memory reported, was.
        Assert.Equal([Second], _backend.Targets);
    }

    [Fact]
    public async Task An_integrated_cards_free_memory_is_kept_within_what_is_free_of_the_computer()
    {
        _backend.Memory = new LlamaModelMemory([.. Enumerable.Repeat(80L, 24)], 100, 20, 50);
        var required = _backend.Memory.BytesFor(25);
        // The card reports plenty of its own, but the computer itself has less free than the estimate needs: not enough anywhere, so
        // falling back to the processor does not help either.
        _backend.Gpus = [.. _backend.Gpus.Select(gpu => gpu.Id == Inside ? gpu with { FreeMemoryBytes = required + (1 << 20) } : gpu)];
        try
        {
            SystemMemory.Override = required - 1;
            await using var model = await _backend.OpenAsync(OnGpu with { GpuId = Inside, GpuFallback = LlamaCppGpuFallback.Processor });
            var failure = await Assert.ThrowsAsync<ChatFailureException>(() => model.AskAsync());
            Assert.Equal(EngineMessageCodes.ChatModelOutOfMemory, failure.ErrorCode);
            Assert.Empty(_backend.Targets);
        }
        finally
        {
            SystemMemory.Override = null;
        }
    }

    [Fact]
    public async Task An_integrated_cards_own_report_still_counts_when_the_computer_has_enough_free()
    {
        _backend.Memory = new LlamaModelMemory([.. Enumerable.Repeat(80L, 24)], 100, 20, 50);
        var required = _backend.Memory.BytesFor(25);
        _backend.Gpus = [.. _backend.Gpus.Select(gpu => gpu.Id == Inside ? gpu with { FreeMemoryBytes = required + (1 << 20) } : gpu)];
        try
        {
            SystemMemory.Override = required + (1 << 20);
            await using var model = await _backend.OpenAsync(OnGpu with { GpuId = Inside });
            await model.AskAsync();
            Assert.Equal([Inside], _backend.Targets);
        }
        finally
        {
            SystemMemory.Override = null;
        }
    }

    [Fact]
    public async Task A_computer_without_the_free_memory_for_the_whole_model_fails_before_the_native_load()
    {
        _backend.Gpus = [];
        _backend.Memory = new LlamaModelMemory([.. Enumerable.Repeat(80L, 24)], 100, 20, 50);
        var required = _backend.Memory.BytesFor(_backend.Memory.Layers);
        try
        {
            SystemMemory.Override = required - 1;
            await using var model = await _backend.OpenAsync(Model.Options);
            var failure = await Assert.ThrowsAsync<ChatFailureException>(() => model.AskAsync());
            Assert.Equal(EngineMessageCodes.ChatModelOutOfMemory, failure.ErrorCode);
            Assert.Empty(_backend.Targets);
        }
        finally
        {
            SystemMemory.Override = null;
        }
    }

    [Fact]
    public async Task A_computer_with_enough_free_memory_for_the_whole_model_loads_it()
    {
        _backend.Gpus = [];
        _backend.Memory = new LlamaModelMemory([.. Enumerable.Repeat(80L, 24)], 100, 20, 50);
        var required = _backend.Memory.BytesFor(_backend.Memory.Layers);
        try
        {
            SystemMemory.Override = required + (1 << 20);
            await using var model = await _backend.OpenAsync(Model.Options);
            await model.AskAsync();
            Assert.Equal(["cpu"], _backend.Targets);
        }
        finally
        {
            SystemMemory.Override = null;
        }
    }

    [Fact]
    public async Task A_discrete_cards_free_memory_is_not_capped_by_the_computers_memory()
    {
        _backend.Memory = new LlamaModelMemory([.. Enumerable.Repeat(80L, 24)], 100, 20, 50);
        var required = _backend.Memory.BytesFor(25);
        _backend.Gpus = [.. _backend.Gpus.Select(gpu => gpu.Id == Card ? gpu with { FreeMemoryBytes = required + (1 << 20) } : gpu)];
        try
        {
            // The computer itself has almost no free memory left, but a discrete card has memory of its own.
            SystemMemory.Override = 1;
            await using var model = await _backend.OpenAsync(OnGpu with { GpuId = Card });
            await model.AskAsync();
            Assert.Equal([Card], _backend.Targets);
        }
        finally
        {
            SystemMemory.Override = null;
        }
    }

    [Fact]
    public async Task A_part_of_the_layers_is_reported_as_such()
    {
        await using var model = await _backend.OpenAsync(OnGpu with { GpuLayers = 10 });
        await model.AskAsync();
        Assert.Equal((10, 25), (model.Status.GpuLayers, model.Status.ModelLayers));
    }

    [Fact]
    public async Task The_integrated_one_is_used_when_it_is_the_only_one_or_was_chosen()
    {
        await using var chosen = await _backend.OpenAsync(OnGpu with { GpuId = Inside });
        await chosen.AskAsync();
        Assert.Equal(GpuKind.Integrated, chosen.Status.Gpu?.Kind);
        _backend.Gpus = [_backend.Gpus[0]];
        await using var only = await _backend.OpenAsync(OnGpu);
        await only.AskAsync();
        Assert.Equal([Inside, Inside], _backend.Targets);
    }

    [Fact]
    public void A_place_that_was_set_is_left_to_llama_cpp_also_when_it_is_0()
    {
        GpuAdapter[] gpus = [.. _backend.Gpus];
        // llama.cpp does not count the integrated one beside others.
        Assert.Equal(new LlamaTarget(gpus[1], 0), GpuChoice.Plan(OnGpu with { GpuIndex = 0 }, gpus, []).Targets[0]);
        Assert.Equal(new LlamaTarget(gpus[2], 1), GpuChoice.Plan(OnGpu with { GpuIndex = 1 }, gpus, []).Targets[0]);
        Assert.Equal(new LlamaTarget(gpus[0], 0), GpuChoice.Plan(OnGpu with { GpuIndex = 0 }, gpus[..1], []).Targets[0]);
        Assert.Equal(new LlamaTarget(null, 7), GpuChoice.Plan(OnGpu with { GpuIndex = 7 }, gpus, []).Targets[0]);
        // A library that does not describe its devices is still used.
        Assert.Equal(new LlamaTarget(null, 0), GpuChoice.Plan(OnGpu, null, []).Targets[0]);
        Assert.Equal((0, null), (OnGpu.GpuIndex, OnGpu.ChosenGpuIndex));
    }

    [Theory]
    [InlineData(LlamaCppGpuFallback.None, new[] { Card })]
    [InlineData(LlamaCppGpuFallback.Processor, new[] { Card, "cpu" })]
    [InlineData(LlamaCppGpuFallback.NextGpu, new[] { Card, Second, Inside, "cpu" })]
    public void The_fallback_decides_which_devices_follow(LlamaCppGpuFallback fallback, string[] expected)
    {
        var plan = GpuChoice.Plan(OnGpu with { GpuFallback = fallback }, _backend.Gpus, []);
        Assert.Equal(expected, plan.Targets.Select(target => target.IsGpu ? target.Key : "cpu"));
        Assert.Null(plan.Warning);
        Assert.Equal([LlamaTarget.Processor], GpuChoice.Plan(Model.Options with { GpuFallback = fallback }, _backend.Gpus, []).Targets);
    }

    [Theory]
    [InlineData(LlamaCppGpuFallback.None, new[] { Card })]
    [InlineData(LlamaCppGpuFallback.Processor, new[] { Card, "cpu" })]
    // Discrete only, chosen automatically: straight to the processor, never another card (not even another discrete one).
    [InlineData(LlamaCppGpuFallback.NextGpu, new[] { Card, "cpu" })]
    public void Discrete_only_automatic_selection_never_falls_back_to_another_card(LlamaCppGpuFallback fallback, string[] expected)
    {
        var plan = GpuChoice.Plan(OnGpu with { GpuFallback = fallback, DiscreteGpuOnly = true }, _backend.Gpus, []);
        Assert.Equal(expected, plan.Targets.Select(target => target.IsGpu ? target.Key : "cpu"));
    }

    [Fact]
    public void Discrete_only_automatic_selection_skips_an_integrated_card_entirely()
    {
        GpuAdapter[] onlyIntegrated = [.. _backend.Gpus.Where(gpu => gpu.Kind == GpuKind.Integrated)];
        var plan = GpuChoice.Plan(OnGpu with { DiscreteGpuOnly = true }, onlyIntegrated, []);
        Assert.Equal([LlamaTarget.Processor], plan.Targets);
        Assert.Equal(EngineMessageCodes.ChatGpuUnavailable, plan.Warning);
    }

    [Fact]
    public void Discrete_only_has_no_effect_on_an_explicit_choice_even_an_integrated_one()
    {
        var plan = GpuChoice.Plan(OnGpu with { GpuId = Inside, DiscreteGpuOnly = true, GpuFallback = LlamaCppGpuFallback.NextGpu }, _backend.Gpus, []);
        Assert.Equal((Inside, true), (plan.Targets[0].Key, plan.Targets[0].IsGpu));
        // An explicit choice still falls back to the other cards, integrated ones included: DiscreteGpuOnly has no effect on it.
        Assert.Equal([Inside, Card, Second, "cpu"], plan.Targets.Select(target => target.IsGpu ? target.Key : "cpu"));
    }

    [Fact]
    public async Task Discrete_only_automatic_selection_falls_back_to_the_processor_when_the_discrete_card_fails()
    {
        Lose(Card);
        await using var model = await _backend.OpenAsync(OnGpu with { GpuFallback = LlamaCppGpuFallback.NextGpu, DiscreteGpuOnly = true });
        var (text, _) = await model.AskAsync();
        Assert.Equal("Hello world", text);
        // Never the other discrete card, and never the integrated one.
        Assert.Equal([Card, "cpu"], _backend.Targets);
    }

    [Fact]
    public async Task Without_a_fallback_a_failure_is_passed_on_and_the_same_card_is_tried_again()
    {
        Lose(Card);
        await using var model = await _backend.OpenAsync(OnGpu);
        Assert.Equal(EngineMessageCodes.ChatModelFailed, (await Assert.ThrowsAsync<ChatFailureException>(() => model.AskAsync())).ErrorCode);
        Assert.True(model.Status is { IsLoaded: true, UsesGpu: true });
        Lose();
        Assert.Equal("Hello world", (await model.AskAsync()).Text);
        Assert.Equal([Card], _backend.Targets);
    }

    [Fact]
    public async Task An_answer_whose_card_is_lost_before_its_first_text_begins_again_on_the_next_device()
    {
        var sink = new RecordingEventSink();
        Lose(Card, Second, Inside);
        await using var model = await _backend.OpenAsync(OnGpu with { GpuFallback = LlamaCppGpuFallback.NextGpu, Events = sink });
        var (text, usage) = await model.AskAsync();
        Assert.Equal(("Hello world", 3), (text, usage?.OutputTokens));
        Assert.Equal([Card, Second, Inside, "cpu"], _backend.Targets);
        Assert.Equal((1, 0), (_backend.LiveWeights, _backend.LiveGenerations));
        Assert.Equal(EngineMessageCodes.ChatGpuFailed, model.Status.Warning?.Code);
        Assert.True(model.Status is { IsLoaded: true, UsesGpu: false, Gpu: null, GpuLayers: 0 });
        Assert.Equal(3, sink.Events.OfType<ModelUnloaded>().Count(unloaded => unloaded.Reason == ModelUnloadReason.DeviceLost));

        // The next answer does not try the lost ones again.
        await model.AskAsync();
        Assert.Equal(4, _backend.Loads);
    }

    [Fact]
    public async Task An_answer_that_has_begun_fails_and_the_next_one_runs_elsewhere()
    {
        var tokens = 0;
        _backend.OnNextOn = target =>
        {
            if (target.IsGpu && ++tokens == 2)
            {
                throw Failure();
            }
        };
        await using var model = await _backend.OpenAsync(OnGpu with { GpuFallback = LlamaCppGpuFallback.Processor });
        var text = "";
        await Assert.ThrowsAsync<ChatFailureException>(async () =>
        {
            await foreach (var update in model.GenerateAsync(Model.Question, Model.Ct))
            {
                text += (update as ChatModelText)?.Text;
            }
        });
        Assert.Equal(("Hello", 0), (text, _backend.LiveWeights));
        Assert.False(model.Status.IsLoaded);
        Assert.Equal("Hello world", (await model.AskAsync()).Text);
        Assert.Equal([Card, "cpu"], _backend.Targets);
    }

    [Theory]
    [InlineData(EngineMessageCodes.ChatModelOutOfMemory)]
    [InlineData(EngineMessageCodes.ChatModelLoadFailed)]
    public async Task A_card_that_cannot_load_the_model_is_left_out(string code)
    {
        _backend.OnLoadOn = target =>
        {
            if (target.IsGpu)
            {
                throw Failure(code);
            }
        };
        var sink = new RecordingEventSink();
        await using var model = await _backend.OpenAsync(OnGpu with { GpuFallback = LlamaCppGpuFallback.Processor, Events = sink });
        Assert.Equal("Hello world", (await model.AskAsync()).Text);
        Assert.Equal([Card, "cpu"], _backend.Targets);
        Assert.Equal(
            [(ModelLoadOutcome.Failed, code), (ModelLoadOutcome.Loaded, null)],
            sink.Events.OfType<ModelLoadMeasured>().Select(load => (load.Outcome, load.ErrorCode)));
        Assert.Equal((EngineMessageCodes.ChatGpuFailed, code), (model.Status.Warning?.Code, model.Status.Warning?.Args["Error"]));
    }

    [Fact]
    public async Task A_context_that_does_not_fit_moves_the_model_only_when_no_other_answer_holds_the_memory()
    {
        var full = false;
        _backend.OnStartOn = target =>
        {
            if (full && target.IsGpu)
            {
                throw Failure(EngineMessageCodes.ChatModelOutOfMemory);
            }
        };
        await using var model = await _backend.OpenAsync(OnGpu with { GpuFallback = LlamaCppGpuFallback.Processor, MaxParallelGenerations = 2 });
        await foreach (var _ in model.GenerateAsync(Model.Question, Model.Ct))
        {
            full = true;
            var failure = await Assert.ThrowsAsync<ChatFailureException>(() => model.AskAsync());
            Assert.Equal(EngineMessageCodes.ChatModelOutOfMemory, failure.ErrorCode);
            break;
        }
        Assert.Equal([Card], _backend.Targets);
        Assert.Equal("Hello world", (await model.AskAsync()).Text);
        Assert.Equal([Card, "cpu"], _backend.Targets);
    }

    [Fact]
    public async Task Weights_of_a_lost_card_stay_until_their_last_answer_ended()
    {
        var lost = false;
        _backend.OnStartOn = target =>
        {
            if (lost && target.IsGpu)
            {
                throw Failure();
            }
        };
        await using var model = await _backend.OpenAsync(OnGpu with { GpuFallback = LlamaCppGpuFallback.Processor, MaxParallelGenerations = 2 });
        await using (var running = model.GenerateAsync(Model.Question, Model.Ct).GetAsyncEnumerator())
        {
            Assert.True(await running.MoveNextAsync());
            lost = true;
            Assert.Equal("Hello world", (await model.AskAsync()).Text);
            Assert.Equal(2, _backend.LiveWeights);
            Assert.False(await model.UnloadAsync());
        }
        Assert.Equal(1, _backend.LiveWeights);
        Assert.True(await model.UnloadAsync());
        Assert.Equal(0, _backend.LiveWeights);
    }

    [Fact]
    public async Task Unloading_gives_a_failed_card_another_chance_and_idle_time_does_not()
    {
        var time = new ManualTime();
        Lose(Card);
        await using var model = await _backend.OpenAsync(
            OnGpu with { GpuFallback = LlamaCppGpuFallback.Processor, TimeProvider = time, IdleUnloadDelay = TimeSpan.FromMinutes(1) });
        await model.AskAsync();
        time.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(0, _backend.LiveWeights);
        await model.AskAsync();
        Assert.Equal([Card, "cpu", "cpu"], _backend.Targets);
        Lose();
        Assert.True(await model.UnloadAsync());
        await model.AskAsync();
        Assert.Equal(Card, model.Status.Gpu?.Id);
        Assert.Null(model.Status.Warning);
    }

    [Fact]
    public async Task A_model_that_loads_nowhere_blames_no_card()
    {
        _backend.OnLoadOn = _ => throw Failure(EngineMessageCodes.ChatModelLoadFailed);
        await using var model = await _backend.OpenAsync(OnGpu with { GpuFallback = LlamaCppGpuFallback.NextGpu });
        await Assert.ThrowsAsync<ChatFailureException>(() => model.AskAsync());
        Assert.Equal([Card, Second, Inside, "cpu"], _backend.Targets);
        _backend.OnLoadOn = _ => { };
        await model.AskAsync();
        Assert.Equal((Card, null), (model.Status.Gpu?.Id, model.Status.Warning));
    }

    [Fact]
    public async Task A_missing_file_or_a_cancellation_is_no_failure_of_the_card()
    {
        await using var model = await _backend.OpenAsync(OnGpu with { GpuFallback = LlamaCppGpuFallback.NextGpu });
        _backend.OnLoadOn = _ => throw Failure(EngineMessageCodes.ChatModelNotFound);
        await Assert.ThrowsAsync<ChatFailureException>(() => model.AskAsync());
        _backend.OnLoadOn = _ => throw new OperationCanceledException();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => model.AskAsync());
        Assert.Equal([Card, Card], _backend.Targets);
    }

    [Fact]
    public async Task A_missing_chosen_card_is_replaced_only_with_the_fallback_to_the_next_one()
    {
        await using var model = await _backend.OpenAsync(OnGpu with { GpuId = "gpu-gone", GpuFallback = LlamaCppGpuFallback.NextGpu });
        await model.AskAsync();
        Assert.Equal((Card, EngineMessageCodes.GpuAdapterMissing), (model.Status.Gpu?.Id, model.Status.Warning?.Code));
        await using var strict = await _backend.OpenAsync(OnGpu with { GpuId = "gpu-gone", GpuFallback = LlamaCppGpuFallback.Processor });
        await strict.AskAsync();
        Assert.Equal((false, EngineMessageCodes.GpuAdapterMissing), (strict.Status.UsesGpu, strict.Status.Warning?.Code));
    }
}
