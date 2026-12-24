// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Chat.LlamaCpp.Tests;

/// <summary>The reasoning of a model as updates of their own, only when asked for.</summary>
public sealed class ReasoningTests
{
    private readonly FakeBackend _backend = new()
    {
        ChatTemplate = "<think></think>", Answer = ["<think>", "\n", "One", " two.", "\n</think>", "\n\n", "Yes", "."],
    };

    private static async Task<List<ChatModelUpdate>> ReadAsync(LlamaCppChatModel model, ChatModelRequest request)
    {
        var updates = new List<ChatModelUpdate>();
        await foreach (var update in model.GenerateAsync(request, Model.Ct))
        {
            updates.Add(update);
        }
        return updates;
    }

    [Fact]
    public async Task Reasoning_arrives_piece_by_piece_before_the_answer()
    {
        await using var model = await _backend.OpenAsync();
        Assert.Equal(
            [new ChatModelReasoning("One"), new ChatModelReasoning(" two."), new ChatModelText("Yes"), new ChatModelText("."), new ChatModelUsage(_promptTokens, 8)],
            await ReadAsync(model, Model.Question with { IncludeReasoning = true }));
    }

    [Fact]
    public async Task Without_asking_the_updates_are_those_of_before()
    {
        await using var model = await _backend.OpenAsync();
        Assert.Equal(
            [new ChatModelText("Yes"), new ChatModelText("."), new ChatModelUsage(_promptTokens, 8)], await ReadAsync(model, Model.Question));
    }

    [Fact]
    public async Task Reasoning_before_a_tool_call_is_passed_on_too()
    {
        _backend.ChatTemplate = FakeBackend.ToolTemplate + "<think></think>";
        _backend.ControlTokens = ["<tool_call>"];
        _backend.Answer = ["<think>I need it.</think>", "<tool_call>{\"name\": \"look\", \"arguments\": {}}</tool_call>"];
        await using var model = await _backend.OpenAsync();
        var updates = await ReadAsync(
            model, Model.Question with { IncludeReasoning = true, Tools = [new ChatToolDefinition("look", "Looks.", "{\"type\":\"object\"}")] });
        Assert.Equal(new ChatModelReasoning("I need it."), updates[0]);
        Assert.Equal("look", Assert.IsType<ChatModelToolCall>(updates[1]).Call.ToolName);
    }

    [Fact]
    public async Task A_model_that_does_not_reason_ignores_the_wish()
    {
        _backend.ChatTemplate = null;
        _backend.Answer = ["Yes."];
        await using var model = await _backend.OpenAsync();
        Assert.Equal("Yes.", (await model.AskAsync(Model.Question with { IncludeReasoning = true })).Text);
    }

    private readonly int _promptTokens = 1 + "[ system ] Be brief. [end] [ user ] Who is there? [end] [ assistant ]".Split(' ').Length;
}
