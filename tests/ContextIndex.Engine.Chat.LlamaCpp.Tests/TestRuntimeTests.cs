// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Chat.LlamaCpp.Tests;

/// <summary>The public test runtime, used as an application uses it: only public members.</summary>
public sealed class TestRuntimeTests
{
    private static readonly GpuAdapter Card = new("gpu-card", "Card") { Kind = GpuKind.Discrete };
    private static readonly LlamaCppModelOptions Options =
        new("there is no such file.gguf") { GpuLayers = LlamaCppModelOptions.AllGpuLayers, GpuFallback = LlamaCppGpuFallback.Processor };

    [Fact]
    public async Task An_application_can_test_an_answer_without_a_file_or_a_native_library()
    {
        var runtime = new LlamaCppTestRuntime { Answer = prompt => prompt.Contains("Who", StringComparison.Ordinal) ? ["It", " is", " me."] : [] };
        await using var model = await runtime.OpenAsync(new LlamaCppModelOptions("none.gguf"), Model.Ct);
        var (text, usage) = await model.AskAsync();
        Assert.Equal(("It is me.", 3), (text, usage?.OutputTokens));
        Assert.Equal([null], runtime.Loads);
        Assert.Contains("[ user ] Who is there? [end]", Assert.Single(runtime.Prompts), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_lost_card_can_be_played_through()
    {
        var runtime = new LlamaCppTestRuntime { Gpus = [Card] };
        await using var model = await runtime.OpenAsync(Options, Model.Ct);
        await model.AskAsync();
        Assert.Equal((Card, 25, 25), (model.Status.Gpu, model.Status.GpuLayers, model.Status.ModelLayers));
        runtime.LoseGpu(Card.Id);
        Assert.Equal("Hello world", (await model.AskAsync()).Text);
        Assert.Equal(EngineMessageCodes.ChatGpuFailed, model.Status.Warning?.Code);
        runtime.RestoreGpu(Card.Id);
        Assert.True(await model.UnloadAsync(Model.Ct));
        await model.AskAsync();
        Assert.Equal(["gpu-card", null, "gpu-card"], runtime.Loads);
    }

    [Fact]
    public async Task A_card_without_enough_memory_and_a_failing_answer_can_be_played_through()
    {
        var runtime = new LlamaCppTestRuntime { Gpus = [Card] };
        runtime.LoseGpu(Card.Id, EngineMessageCodes.ChatModelOutOfMemory);
        await using var model = await runtime.OpenAsync(Options with { GpuFallback = LlamaCppGpuFallback.None }, Model.Ct);
        Assert.Equal(EngineMessageCodes.ChatModelOutOfMemory, (await Assert.ThrowsAsync<ChatFailureException>(() => model.AskAsync())).ErrorCode);
        runtime.RestoreGpu(Card.Id);
        runtime.Answer = _ => throw new ChatFailureException(new EngineMessage(EngineMessageCodes.ChatModelFailed));
        Assert.Equal(EngineMessageCodes.ChatModelFailed, (await Assert.ThrowsAsync<ChatFailureException>(() => model.AskAsync())).ErrorCode);
    }

    [Fact]
    public async Task Tools_and_reasoning_work_as_with_a_model()
    {
        var runtime = new LlamaCppTestRuntime
        {
            SupportsTools = true,
            SupportsReasoning = true,
            Answer = _ => ["<think>", "Look.", "</think>", "<tool_call>", "{\"name\": \"look\", \"arguments\": {}}", "</tool_call>"],
        };
        await using var model = await runtime.OpenAsync(new LlamaCppModelOptions("none.gguf"), Model.Ct);
        Assert.True(model.Info is { SupportsTools: true, SupportsReasoning: true });
        var updates = new List<ChatModelUpdate>();
        var request = Model.Question with { IncludeReasoning = true, Tools = [new ChatToolDefinition("look", "Looks.", "{\"type\":\"object\"}")] };
        await foreach (var update in model.GenerateAsync(request, Model.Ct))
        {
            updates.Add(update);
        }
        Assert.Equal(new ChatModelReasoning("Look."), updates[0]);
        Assert.Equal("look", Assert.IsType<ChatModelToolCall>(updates[1]).Call.ToolName);
        await using var plain = await new LlamaCppTestRuntime().OpenAsync(new LlamaCppModelOptions("none.gguf"), Model.Ct);
        Assert.True(plain.Info is { SupportsTools: false, SupportsReasoning: false });
        foreach (var always in new[] { false, true })
        {
            await using var reasoner = await new LlamaCppTestRuntime { SupportsReasoning = true, AlwaysReasons = always }.OpenAsync(new LlamaCppModelOptions("none.gguf"), Model.Ct);
            Assert.Equal(!always, reasoner.Info.CanSwitchReasoning);
        }
    }

    [Fact]
    public async Task Invalid_options_are_refused_as_in_production() =>
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => new LlamaCppTestRuntime().OpenAsync(Options with { ContextTokens = 1 }, Model.Ct));
}
