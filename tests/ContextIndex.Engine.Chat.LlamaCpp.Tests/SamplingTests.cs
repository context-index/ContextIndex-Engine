// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using LLama.Sampling;

namespace ContextIndex.Engine.Chat.LlamaCpp.Tests;

/// <summary>Sampling parameters and the reasoning switch: passed to llama.cpp, refused when they cannot work, unchanged when not set.</summary>
public sealed class SamplingTests
{
    /// <summary>A template that writes a reasoning block, as the templates of reasoning models do.</summary>
    private const string ReasoningTemplate = "{% if enable_thinking is false %}<think>\n\n</think>\n\n{% endif %}{{ content.split('</think>')[-1] }}";

    [Fact]
    public async Task Without_sampling_values_a_generation_is_set_up_as_before()
    {
        var backend = new FakeBackend();
        await using var model = await backend.OpenAsync(Model.Options with { ContextTokens = 64, Threads = 3 });
        await model.AskAsync(Model.Question with { MaxOutputTokens = 5, Temperature = 0.7 });
        Assert.Equal(new GenerationSettings(17 + 5, 3, 0.7), backend.Settings);
        Assert.Equal("[ system ] Be brief. [end]\n[ user ] Who is there? [end]\n[ assistant ] ", backend.Prompt);

        // The samplers of LLamaSharp with their own defaults, and greedy for a temperature of 0.
        using var sampler = Assert.IsType<DefaultSamplingPipeline>(LlamaSharpBackend.CreateSampler(new GenerationSettings(64, 1, 0.7), null));
        using var defaults = new DefaultSamplingPipeline();
        Assert.Equal(
            (0.7f, defaults.TopP, defaults.TopK, defaults.MinP, defaults.RepeatPenalty, defaults.PenaltyCount, defaults.TypicalP),
            (sampler.Temperature, sampler.TopP, sampler.TopK, sampler.MinP, sampler.RepeatPenalty, sampler.PenaltyCount, sampler.TypicalP));
        using var greedy = LlamaSharpBackend.CreateSampler(new GenerationSettings(64, 1, 0), null);
        Assert.IsType<GreedySamplingPipeline>(greedy);
    }

    [Fact]
    public async Task Threads_on_the_processor_alone_can_differ_from_threads_beside_a_graphics_processor()
    {
        var onProcessor = new FakeBackend();
        await using var processorOnly =
            await onProcessor.OpenAsync(Model.Options with { Threads = 5, ThreadsOnProcessor = 2, GpuLayers = 0 });
        await processorOnly.AskAsync(Model.Question);
        Assert.Equal(2, onProcessor.Settings!.Threads);

        var onGpu = new FakeBackend { HasGpu = true, Layers = 4 };
        await using var besideGpu =
            await onGpu.OpenAsync(Model.Options with { Threads = 5, ThreadsOnProcessor = 2, GpuLayers = LlamaCppModelOptions.AllGpuLayers });
        await besideGpu.AskAsync(Model.Question);
        Assert.Equal(5, onGpu.Settings!.Threads);

        // Null: the same as Threads, on the processor too.
        var sameAsThreads = new FakeBackend();
        await using var withoutOverride = await sameAsThreads.OpenAsync(Model.Options with { Threads = 5, GpuLayers = 0 });
        await withoutOverride.AskAsync(Model.Question);
        Assert.Equal(5, sameAsThreads.Settings!.Threads);
    }

    [Fact]
    public async Task Sampling_values_reach_the_sampler_of_llama_cpp()
    {
        var backend = new FakeBackend();
        await using var model = await backend.OpenAsync();
        await model.AskAsync(Model.Question with { Temperature = 0.8, TopP = 0.95, TopK = 20, MinP = 0.05, RepeatPenalty = 1.1, Seed = 42 });
        var settings = backend.Settings!;
        Assert.Equal((0.95, 20, 0.05, 1.1), (settings.TopP!.Value, settings.TopK!.Value, settings.MinP!.Value, settings.RepeatPenalty!.Value));

        using var sampler = Assert.IsType<DefaultSamplingPipeline>(LlamaSharpBackend.CreateSampler(settings, null));
        Assert.Equal((0.8f, 0.95f, 20, 0.05f, 1.1f), (sampler.Temperature, sampler.TopP, sampler.TopK, sampler.MinP, sampler.RepeatPenalty));
        Assert.Equal(42u, sampler.Seed);

        // A repeat penalty also works without randomness: the chain keeps only the most likely token at a temperature of 0.
        using var penalized = Assert.IsType<DefaultSamplingPipeline>(
            LlamaSharpBackend.CreateSampler(new GenerationSettings(64, 1, 0) { RepeatPenalty = 1.3 }, null));
        Assert.Equal((0f, 1.3f), (penalized.Temperature, penalized.RepeatPenalty));
    }

    public static TheoryData<string, ChatModelRequest> Refused() => new()
    {
        { "TopP", Model.Question with { TopP = 0 } },
        { "TopP", Model.Question with { TopP = 1.01 } },
        { "TopP", Model.Question with { TopP = double.NaN } },
        { "TopK", Model.Question with { TopK = 0 } },
        { "TopK", Model.Question with { TopK = -5 } },
        { "MinP", Model.Question with { MinP = -0.1 } },
        { "MinP", Model.Question with { MinP = 1.5 } },
        { "MinP", Model.Question with { MinP = double.NaN } },
        { "RepeatPenalty", Model.Question with { RepeatPenalty = 0 } },
        { "RepeatPenalty", Model.Question with { RepeatPenalty = double.PositiveInfinity } },
        { "RepeatPenalty", Model.Question with { RepeatPenalty = double.NaN } },
        { "temperature", Model.Question with { Temperature = double.NaN } },
        { "Seed", Model.Question with { Seed = -1 } },
        { "temperature above 0", Model.Question with { Temperature = 0, TopP = 0.9 } },
        { "temperature above 0", Model.Question with { Temperature = 0, TopK = 40 } },
        { "temperature above 0", Model.Question with { Temperature = -1, MinP = 0.1 } },
        { "cannot reason", Model.Question with { Thinking = true } },
    };

    [Theory]
    [MemberData(nameof(Refused))]
    public async Task Values_that_cannot_work_are_refused_before_anything_is_loaded(string reason, ChatModelRequest request)
    {
        var backend = new FakeBackend();
        await using var model = await backend.OpenAsync();
        var refusal = Assert.Throws<ArgumentException>(() => model.GenerateAsync(request, Model.Ct));
        Assert.Contains(reason, refusal.Message, StringComparison.Ordinal);
        Assert.Equal(0, backend.Loads);
    }

    [Fact]
    public async Task A_repeat_penalty_is_allowed_with_a_temperature_of_0()
    {
        var backend = new FakeBackend();
        await using var model = await backend.OpenAsync();
        Assert.Equal("Hello world", (await model.AskAsync(Model.Question with { Temperature = 0, RepeatPenalty = 1.2 })).Text);
        Assert.Equal(1.2, backend.Settings!.RepeatPenalty);
    }

    [Fact]
    public async Task A_reasoning_model_answers_without_reasoning_when_it_is_turned_off()
    {
        var backend = new FakeBackend { ChatTemplate = ReasoningTemplate, Answer = ["Paris"] };
        await using var model = await backend.OpenAsync();
        Assert.True(model.Info.SupportsReasoning);
        await using (var plain = await new FakeBackend().OpenAsync())
        {
            Assert.False(plain.Info.SupportsReasoning);
        }

        var (text, usage) = await model.AskAsync(Model.Question with { Thinking = false });
        Assert.Equal("Paris", text);
        Assert.EndsWith("[ assistant ] <think>\n\n</think>\n\n", backend.Prompt, StringComparison.Ordinal);
        // The empty block is part of the prompt and of its tokens.
        Assert.Equal(17 + 2, usage!.PromptTokens);

        // Default: the prompt as the template wrote it. On: the block is open. The reasoning stays out of the answer.
        backend.Answer = ["<think>", "Capital", " of", " France", "</think>", "\n\n", "Paris"];
        foreach (var (thinking, end) in new (bool?, string)[] { (null, "[ assistant ] "), (true, "[ assistant ] <think>\n") })
        {
            Assert.Equal("Paris", (await model.AskAsync(Model.Question with { Thinking = thinking })).Text);
            Assert.EndsWith(end, backend.Prompt, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task A_template_that_opens_the_reasoning_block_gets_only_its_end()
    {
        var backend = new FakeBackend
        {
            ChatTemplate = ReasoningTemplate,
            Template = messages => string.Concat(messages.Select(message => message.Content + "\n")) + "Assistant: <think>\n",
            Answer = ["Paris"],
        };
        await using var model = await backend.OpenAsync();
        Assert.Equal("Paris", (await model.AskAsync(Model.Question with { Thinking = false })).Text);
        Assert.EndsWith("Assistant: <think>\n\n</think>\n\n", backend.Prompt, StringComparison.Ordinal);
        backend.Answer = ["So.", "</think>", "Paris"];
        Assert.Equal("Paris", (await model.AskAsync(Model.Question with { Thinking = true })).Text);
        Assert.EndsWith("Assistant: <think>\n", backend.Prompt, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Turning_reasoning_off_on_a_model_that_cannot_reason_changes_nothing()
    {
        var backend = new FakeBackend();
        await using var model = await backend.OpenAsync();
        await model.AskAsync(Model.Question with { Thinking = false });
        Assert.Equal("[ system ] Be brief. [end]\n[ user ] Who is there? [end]\n[ assistant ] ", backend.Prompt);
    }
}
