// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Resources;

namespace ContextIndex.Engine.Chat.LlamaCpp.Tests;

/// <summary>
/// A pool on a real graphics processor: the first model of <c>CONTEXTINDEX_ENGINE_TEST_GPU_GGUF</c> with the native folder of
/// <c>CONTEXTINDEX_ENGINE_TEST_GPU_NATIVE</c> (<see cref="RealGpuShareTests"/>). Without them it is skipped.
/// </summary>
[Collection(RealModelTests.Name)]
public sealed class RealModelPoolTests
{
    private static readonly ChatModelRequest Count =
        new([new ChatMessage(ChatRole.User, "Count from 1 to 20.")]) { MaxOutputTokens = 40, Temperature = 0 };

    [Fact]
    public async Task Models_and_replicas_share_a_real_graphics_processor()
    {
        var path = Environment.GetEnvironmentVariable("CONTEXTINDEX_ENGINE_TEST_GPU_GGUF")?.Split(';')[0];
        Assert.SkipWhen(
            string.IsNullOrEmpty(path) || string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CONTEXTINDEX_ENGINE_TEST_GPU_NATIVE")),
            "No model or no native folder for the graphics processor is named.");
        LlamaCppNativeLibrary.ChooseGpuBuild(RealGpuShareTests.Build);
        var gpu = LlamaCppGpus.List().First(adapter => adapter.Kind == GpuKind.Discrete);
        var budget = new GpuMemoryBudget();
        await using var pool = new LlamaCppModelPool(budget);
        var options = new LlamaCppPooledModelOptions(new LlamaCppModelOptions(path!) { ContextTokens = 2048, GpuLayers = LlamaCppModelOptions.AllGpuLayers });
        var pair = await pool.AddAsync(options with { Replicas = 2 }, Model.Ct);
        var other = await pool.AddAsync(options, Model.Ct);

        var text = await AskAsync(pair);
        Assert.Contains("5", text, StringComparison.Ordinal);
        var one = budget.GetUsage(gpu).EstimatedBytes;
        budget.SetMaxBytes(gpu.Id, one * 5 / 2);

        // Two at the same time, each with weights of its own, answer like one alone.
        Assert.Equal([text, text], await Task.WhenAll(AskAsync(pair), AskAsync(pair)));
        Assert.All(pair.Replicas, replica => Assert.True(replica is { IsLoaded: true, UsesGpu: true }));
        Assert.Equal(2 * one, budget.GetUsage(gpu).EstimatedBytes);

        // A third one takes the place of the replica that was used longest ago.
        Assert.Equal(text, await AskAsync(other));
        Assert.Single(pair.Replicas, replica => replica.IsLoaded);
        Assert.Equal(2 * one, budget.GetUsage(gpu).EstimatedBytes);
        TestContext.Current.TestOutputHelper?.WriteLine($"{gpu.Name}: {one / (1 << 20)} MiB for each, '{text}'");
    }

    private static async Task<string> AskAsync(LlamaCppPooledModel model)
    {
        var text = string.Empty;
        await foreach (var update in model.GenerateAsync(Count, Model.Ct))
        {
            text += (update as ChatModelText)?.Text;
        }
        return text;
    }
}
