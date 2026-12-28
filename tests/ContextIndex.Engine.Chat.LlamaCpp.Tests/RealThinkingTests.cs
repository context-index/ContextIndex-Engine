// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Chat.LlamaCpp.Tests;

/// <summary>
/// Thinking with real models on the processor. A small hybrid model such as Qwen3 1.7B is named by <c>CONTEXTINDEX_ENGINE_TEST_THINKING_GGUF</c>, one
/// that does not reason by <c>CONTEXTINDEX_ENGINE_TEST_GGUF</c>, and one that always does by <c>CONTEXTINDEX_ENGINE_TEST_ALWAYS_THINKING_GGUF</c>
/// (only its header is read). Without them the tests are skipped.
/// </summary>
[Collection(RealModelTests.Name)]
public sealed class RealThinkingTests
{
    private static LlamaCppModelOptions Options(string variable)
    {
        var path = Environment.GetEnvironmentVariable(variable);
        Assert.SkipWhen(string.IsNullOrEmpty(path), $"{variable} names no model.");
        return new LlamaCppModelOptions(path!) { GpuLayers = 0, ContextTokens = 2048 };
    }

    [Fact]
    public async Task A_hybrid_model_thinks_as_the_request_says_and_never_in_the_answer()
    {
        await using var model = await LlamaCppChatModel.OpenAsync(Options("CONTEXTINDEX_ENGINE_TEST_THINKING_GGUF"), Model.Ct);
        Assert.True(model.Info is { SupportsReasoning: true, AlwaysReasons: false, CanSwitchReasoning: true });
        foreach (var thinking in new[] { true, false })
        {
            // Turned off, a mark in the question changes nothing.
            var request = new ChatModelRequest([new ChatMessage(ChatRole.User, "What is 2 + 2? Answer with the number only." + (thinking ? "" : " /think"))])
            {
                MaxOutputTokens = 700, Temperature = 0, Thinking = thinking, IncludeReasoning = true,
            };
            var (reasoning, answer) = (string.Empty, string.Empty);
            await foreach (var update in model.GenerateAsync(request, Model.Ct))
            {
                reasoning += (update as ChatModelReasoning)?.Text;
                answer += (update as ChatModelText)?.Text;
            }
            TestContext.Current.TestOutputHelper?.WriteLine($"{thinking}: '{reasoning}' -> '{answer}'");
            Assert.Equal(thinking, reasoning.Length > 0);
            Assert.Contains("4", answer, StringComparison.Ordinal);
            Assert.DoesNotContain("think>", answer, StringComparison.Ordinal);
            Assert.True(reasoning.Length == 0 || !answer.Contains(reasoning, StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task A_model_without_reasoning_has_no_switch()
    {
        await using var model = await LlamaCppChatModel.OpenAsync(Options("CONTEXTINDEX_ENGINE_TEST_GGUF"), Model.Ct);
        Assert.True(model.Info is { SupportsReasoning: false, CanSwitchReasoning: false });
        Assert.Throws<ArgumentException>(() => { _ = model.GenerateAsync(Model.Question with { Thinking = true }, Model.Ct); });
    }

    [Fact]
    public async Task A_model_that_always_reasons_has_no_switch()
    {
        await using var model = await LlamaCppChatModel.OpenAsync(Options("CONTEXTINDEX_ENGINE_TEST_ALWAYS_THINKING_GGUF"), Model.Ct);
        Assert.True(model.Info is { SupportsReasoning: true, AlwaysReasons: true, CanSwitchReasoning: false });
    }
}
