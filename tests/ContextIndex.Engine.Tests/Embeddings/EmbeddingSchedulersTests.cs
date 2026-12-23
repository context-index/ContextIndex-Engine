// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Embeddings;

namespace ContextIndex.Engine.Tests.Embeddings;

/// <summary>The schedulers of the engine and the values of the contract.</summary>
public sealed class EmbeddingSchedulersTests
{
    private static readonly EmbeddingPoolRequest Request = new("model", 1_000,
    [
        new("cpu", new(EmbeddingDeviceKind.Cpu)),
        new("gpu", new(EmbeddingDeviceKind.Gpu)),
        new("npu", new(EmbeddingDeviceKind.Npu)) { Problem = new EngineMessage(EngineMessageCodes.EmbeddingDeviceUnavailable) },
    ]);

    private static async Task<string?> PlanAsync(IEmbeddingScheduler scheduler, EmbeddingPoolRequest request) =>
        await scheduler.PlanAsync(request, TestContext.Current.CancellationToken) is { } plan ? string.Join(", ", plan.Devices.Select(device => device.DeviceId)) : null;

    [Fact]
    public async Task All_devices_are_those_that_can_run_the_model()
    {
        Assert.Equal("cpu, gpu", await PlanAsync(EmbeddingSchedulers.AllDevices, Request));
        Assert.Null(await PlanAsync(EmbeddingSchedulers.AllDevices, Request with { Devices = [Request.Devices[2]] }));
        Assert.Null(await PlanAsync(EmbeddingSchedulers.AllDevices, Request with { Devices = [] }));
    }

    [Fact]
    public async Task A_selection_keeps_its_order_and_leaves_out_what_is_not_there()
    {
        Assert.Equal("gpu, cpu", await PlanAsync(EmbeddingSchedulers.Only("gpu", "npu", "other", "cpu", "gpu"), Request));
        Assert.Null(await PlanAsync(EmbeddingSchedulers.Only("npu", "GPU"), Request));
    }

    [Fact]
    public void A_selection_needs_ids()
    {
        Assert.Throws<ArgumentException>(() => EmbeddingSchedulers.Only());
        Assert.Throws<ArgumentException>(() => EmbeddingSchedulers.Only("gpu", ""));
        Assert.Throws<ArgumentNullException>(() => EmbeddingSchedulers.Only(null!));
    }

    [Fact]
    public async Task The_plan_of_the_engine_changes_nothing_else_and_leaves_the_route_open()
    {
        var scheduler = EmbeddingSchedulers.AllDevices;
        var plan = await scheduler.PlanAsync(Request, TestContext.Current.CancellationToken);
        Assert.NotNull(plan);
        Assert.Null(plan.BatchTexts);
        Assert.Empty(plan.MaxBatchTexts);
        Assert.False(plan.RepeatLastBatches);
        Assert.All(plan.Devices, device => Assert.Null(device.ParallelBatches));
        Assert.Equal(EmbeddingRoute.Automatic, scheduler.Route(new EmbeddingRouteRequest(1, 1, [])));
        scheduler.Completed(new EmbeddingBatchCompletion("gpu", 1, 1, TimeSpan.Zero, null));
    }

    [Fact]
    public void A_route_is_automatic_unless_it_says_something_else()
    {
        Assert.Equal(default, EmbeddingRoute.Automatic);
        Assert.False(EmbeddingRoute.Automatic.IsHold);
        Assert.Null(EmbeddingRoute.Automatic.DeviceId);
        Assert.True(EmbeddingRoute.Hold.IsHold);
        Assert.Null(EmbeddingRoute.Hold.DeviceId);
        Assert.Equal("gpu", EmbeddingRoute.To("gpu").DeviceId);
        Assert.False(EmbeddingRoute.To("gpu").IsHold);
        Assert.Throws<ArgumentException>(() => EmbeddingRoute.To(""));
    }
}
