// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Embeddings;

/// <summary>The schedulers of the engine. Neither is a default: without a scheduler an index run uses no device pool.</summary>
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
