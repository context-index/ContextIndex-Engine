// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Embeddings;

/// <summary>The schedulers of the engine. None is a default: without a scheduler an index run uses no device pool.</summary>
public static class EmbeddingSchedulers
{
    /// <summary>Every device that can run the model works, and a free one takes the next batch.</summary>
    public static IEmbeddingScheduler AllDevices { get; } = new FreeDeviceScheduler(null);

    /// <summary>
    /// The same with the given devices only; where two are equally suitable, the first one gets the batch. A device that is missing or cannot
    /// run the model is left out. When none is left, there is no plan, and the run works without a pool.
    /// </summary>
    /// <param name="deviceIds">At least one id.</param>
    public static IEmbeddingScheduler Only(params string[] deviceIds)
    {
        ArgumentNullException.ThrowIfNull(deviceIds);
        if (deviceIds.Length == 0 || deviceIds.Any(string.IsNullOrEmpty))
        {
            throw new ArgumentException("At least one device id is needed, and none may be empty.", nameof(deviceIds));
        }
        return new FreeDeviceScheduler([.. deviceIds.Distinct(StringComparer.Ordinal)]);
    }

    /// <summary>
    /// The devices that make a run faster: one that is much slower than the fastest device is left out, and at the end of a run a batch waits for a
    /// faster device that finishes the rest earlier. For a computer with one fast GPU, where <see cref="AllDevices"/> slows the run down.
    /// <list type="bullet">
    /// <item><b>Before a run</b> the stored speeds decide (<see cref="EmbeddingPoolDevice.PassagesPerSecond"/>). A device that is left out is not opened,
    /// so it needs no memory. One that was never measured takes part. A run that will take 10 minutes or more tries all of them.</item>
    /// <item><b>During a run</b> the latest batches of each device decide, at least 3 after the first one, with the rule against noise of
    /// <see cref="EmbeddingCalibrator"/>. The first batches have at most 32 texts. A device that is left out gets a batch now and then, at most 5 % of
    /// the time, and works again when it has become fast enough, or when the faster device is lost.</item>
    /// <item><b>The last batches</b> are repeated by a faster device (<see cref="EmbeddingPoolPlan.RepeatLastBatches"/>).</item>
    /// </list>
    /// <para>
    /// It compares speeds. That two devices of similar speed slow each other down, because they share memory or power, it does not see. Give the
    /// object itself to the engine or the dispatcher: a scheduler of your own that only passes calls on to it gets its plan, but not what it does during a
    /// run. Several runs may use one object at the same time.
    /// </para>
    /// </summary>
    /// <param name="minShare">
    /// The speed a device needs, as a part of the speed of the fastest one: above 0 and below 1. Default: 0.3, so a device that is more than about
    /// three times slower is left out.
    /// </param>
    public static IEmbeddingScheduler FastDevices(double minShare = 0.3)
    {
        if (!(minShare is > 0 and < 1))
        {
            throw new ArgumentOutOfRangeException(nameof(minShare), minShare, "The share is above 0 and below 1.");
        }
        return new FastDeviceScheduler(minShare);
    }

    private sealed class FreeDeviceScheduler(string[]? deviceIds) : IEmbeddingScheduler
    {
        public ValueTask<EmbeddingPoolPlan?> PlanAsync(EmbeddingPoolRequest request, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(request);
            var usable = request.Devices.Where(device => device.Problem is null).Select(device => device.DeviceId).ToList();
            var chosen = deviceIds is null ? usable : [.. deviceIds.Where(usable.Contains)];
            return ValueTask.FromResult(chosen.Count == 0 ? null : new EmbeddingPoolPlan([.. chosen.Select(id => new EmbeddingPoolDeviceUse(id))]));
        }
    }
}
