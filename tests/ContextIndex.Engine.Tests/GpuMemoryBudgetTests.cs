// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Events;
using ContextIndex.Engine.Resources;

namespace ContextIndex.Engine.Tests;

public sealed class GpuMemoryBudgetTests
{
    private static readonly GpuAdapter Card = new("gpu-card", "Card") { Kind = GpuKind.Discrete, MemoryBytes = 1_000, SharedMemoryBytes = 9_000 };
    private static readonly GpuAdapter Inside = new("gpu-inside", "Inside") { Kind = GpuKind.Integrated, MemoryBytes = 100, SharedMemoryBytes = 4_000 };

    private readonly GpuMemoryBudget _budget = new();

    [Fact]
    public void Two_models_fit_and_a_third_one_does_not()
    {
        _budget.SetMaxBytes(Card.Id, 800);
        using var first = _budget.Reserve(Card, ModelKind.Chat, "a", 300);
        using var second = _budget.Reserve(Card, ModelKind.Embedding, "b", 400);

        var fits = _budget.Check(Card, 100);
        Assert.Equal((100L, 700L, 800L, true), (fits.RequiredBytes, fits.UsedBytes, fits.BudgetBytes, fits.Fits));
        Assert.False(_budget.Check(Card, 101).Fits);
        var usage = _budget.GetUsage(Card);
        Assert.Equal((800L, 700L, 100L), (usage.BudgetBytes, usage.EstimatedBytes, usage.AvailableBytes));
        Assert.Equal(["a", "b"], usage.Models.Select(model => model.Model));
        // Another GPU has its own.
        Assert.Equal(0, _budget.GetUsage(Inside).EstimatedBytes);
    }

    [Fact]
    public void A_disposed_reservation_gives_its_memory_back_once()
    {
        var first = _budget.Reserve(Card, ModelKind.Chat, "a", 300);
        using var second = _budget.Reserve(Card, ModelKind.Chat, "a", 300);

        first.Dispose();
        first.Dispose();

        Assert.Equal(300, _budget.GetUsage(Card).EstimatedBytes);
    }

    [Fact]
    public void A_percentage_counts_of_the_memory_the_GPU_uses_and_the_smaller_limit_counts()
    {
        _budget.SetMaxPercent(Card.Id, 50);
        _budget.SetMaxPercent(Inside.Id, 50);
        Assert.Equal(500, _budget.GetUsage(Card).BudgetBytes);
        Assert.Equal(2_000, _budget.GetUsage(Inside).BudgetBytes);

        _budget.SetMaxBytes(Card.Id, 200);
        Assert.Equal(200, _budget.GetUsage(Card).BudgetBytes);
        _budget.SetMaxBytes(Card.Id, 900);
        Assert.Equal(500, _budget.GetUsage(Card).BudgetBytes);

        _budget.SetMaxPercent(Card.Id, null);
        _budget.SetMaxBytes(Card.Id, null);
        Assert.Null(_budget.GetUsage(Card).BudgetBytes);
        Assert.True(_budget.Check(Card, long.MaxValue).Fits);
    }

    [Fact]
    public void A_percentage_of_an_unknown_memory_cannot_be_said_unless_the_bytes_already_refuse()
    {
        var unknown = new GpuAdapter("gpu-unknown", "Unknown");
        _budget.SetMaxPercent(unknown.Id, 50);

        Assert.Null(_budget.Check(unknown, 1).Fits);
        Assert.Null(_budget.GetUsage(unknown).AvailableBytes);
        _budget.SetMaxBytes(unknown.Id, 10);
        Assert.Null(_budget.Check(unknown, 1).Fits);
        Assert.False(_budget.Check(unknown, 11).Fits);
        _budget.SetMaxPercent(unknown.Id, 0);
        Assert.False(_budget.Check(unknown, 1).Fits);
    }

    [Fact]
    public void Wrong_values_are_refused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => _budget.SetMaxBytes(Card.Id, -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => _budget.SetMaxPercent(Card.Id, 101));
        Assert.Throws<ArgumentException>(() => _budget.SetMaxBytes(" ", 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => _budget.Check(Card, -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => _budget.Reserve(Card, ModelKind.Chat, "a", -1));
    }
}
