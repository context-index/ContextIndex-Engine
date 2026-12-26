// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Resources;

namespace ContextIndex.Engine.Chat.LlamaCpp.Tests;

/// <summary>Several chat models that share the memory budget of a graphics processor.</summary>
public sealed class GpuMemoryBudgetTests
{
    private readonly GpuMemoryBudget _budget = new();

    /// <summary>25 layers: all of them, with their contexts and buffers, take 2,550 bytes.</summary>
    private readonly FakeBackend _backend = new()
    {
        Layers = 25,
        Memory = new LlamaModelMemory([.. Enumerable.Repeat(80L, 24)], 100, 20, 50),
        Gpus = [new GpuAdapter("gpu-card", "Card") { Kind = GpuKind.Discrete, MemoryBytes = 10_000 }],
    };

    private GpuAdapter Card => _backend.Gpus[0];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private LlamaCppModelOptions OnGpu => Model.Options with { GpuLayers = LlamaCppModelOptions.AllGpuLayers, GpuMemory = _budget };

    [Fact]
    public async Task Two_models_load_within_the_budget_and_a_third_one_is_reported_to_exceed_it()
    {
        _budget.SetMaxBytes(Card.Id, 6_000);
        await using var first = await _backend.OpenAsync(OnGpu);
        await using var second = await _backend.OpenAsync(OnGpu);
        await using var third = await _backend.OpenAsync(OnGpu);

        Assert.True((await first.CheckGpuMemoryAsync(Ct))!.Fits);
        await first.LoadAsync(Ct);
        await second.LoadAsync(Ct);
        var check = (await third.CheckGpuMemoryAsync(Ct))!;

        Assert.Equal((2_550L, 5_100L, 6_000L, false), (check.RequiredBytes, check.UsedBytes, check.BudgetBytes, check.Fits));
        Assert.Equal(2, _backend.Loads);
        var usage = _budget.GetUsage(Card);
        Assert.Equal((5_100L, 900L, 2), (usage.EstimatedBytes, usage.AvailableBytes, usage.Models.Count));
        // What is loaded needs nothing more.
        var loaded = (await first.CheckGpuMemoryAsync(Ct))!;
        Assert.Equal((0L, true), (loaded.RequiredBytes, loaded.Fits));
        // Nothing is refused: the application decides.
        await third.LoadAsync(Ct);
        Assert.False((await third.CheckGpuMemoryAsync(Ct))!.Fits);
    }

    [Fact]
    public async Task The_memory_is_given_back_when_the_weights_leave()
    {
        var model = await _backend.OpenAsync(OnGpu);
        await model.LoadAsync(Ct);
        Assert.Equal(2_550, _budget.GetUsage(Card).EstimatedBytes);

        Assert.True(await model.UnloadAsync(Ct));
        Assert.Equal(0, _budget.GetUsage(Card).EstimatedBytes);

        await model.LoadAsync(Ct);
        await model.DisposeAsync();
        Assert.Equal(0, _budget.GetUsage(Card).EstimatedBytes);
    }

    [Fact]
    public async Task A_load_counts_already_while_it_runs_and_not_after_it_failed()
    {
        long during = 0;
        _backend.OnLoad = _ =>
        {
            during = _budget.GetUsage(Card).EstimatedBytes;
            throw new ChatFailureException(new EngineMessage(EngineMessageCodes.ChatModelLoadFailed));
        };
        await using var model = await _backend.OpenAsync(OnGpu with { GpuFallback = LlamaCppGpuFallback.None });

        await Assert.ThrowsAsync<ChatFailureException>(() => model.LoadAsync(Ct));

        Assert.Equal((2_550L, 0L), (during, _budget.GetUsage(Card).EstimatedBytes));
    }

    [Fact]
    public async Task Without_the_sizes_of_the_headers_what_the_runtime_reports_counts()
    {
        _backend.Memory = null;
        await using var model = await _backend.OpenAsync(OnGpu);

        Assert.Null(await model.CheckGpuMemoryAsync(Ct));
        await model.LoadAsync(Ct);

        Assert.Equal(2_500, _budget.GetUsage(Card).EstimatedBytes);
    }

    [Fact]
    public async Task A_model_on_the_processor_is_not_counted()
    {
        await using var model = await _backend.OpenAsync(OnGpu with { GpuLayers = 0 });

        Assert.Null(await model.CheckGpuMemoryAsync(Ct));
        await model.LoadAsync(Ct);

        Assert.Empty(_budget.GetUsage(Card).Models);
    }
}
