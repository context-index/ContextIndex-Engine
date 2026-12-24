// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Embeddings;

/// <summary>What happens with a device whose vectors were compared with those an index was built with.</summary>
public enum DeviceVectorDecision
{
    /// <summary>The device is not used.</summary>
    Refuse,

    /// <summary>The vectors fit: the device computes everything.</summary>
    Use,

    /// <summary>
    /// The device computes queries only. A call for passages fails with <see cref="EngineMessageCodes.EmbeddingDeviceMismatch"/>, so the
    /// index gets no vector of this device.
    /// </summary>
    QueriesOnly,

    /// <summary>The device computes everything, and its results have <see cref="EmbeddingResult.Deviates"/>.</summary>
    UseAndMark,
}

/// <summary>The vectors a device was compared with.</summary>
public enum DeviceVectorReference
{
    /// <summary>The stored vectors of an <see cref="IProbeVectorStore"/>.</summary>
    Stored,

    /// <summary>The vectors of a device that was lost while it worked, for the device that shall take over. Used when no vectors are stored.</summary>
    LostDevice,

    /// <summary>
    /// The vectors of texts of the application, from a check it had before it used the engine. Used until the engine has stored its own.
    /// </summary>
    Imported,
}

/// <summary>How well a device fits the vectors it was compared with.</summary>
/// <param name="DeviceId">The device.</param>
/// <param name="SpaceId">The <see cref="VectorSpace.Id"/> of the vectors.</param>
/// <param name="MinCosine">The smallest cosine similarity over the probe texts; 0 when the vectors cannot be compared.</param>
/// <param name="Reference">The vectors the device was compared with.</param>
public sealed record DeviceVectorComparison(string DeviceId, string SpaceId, double MinCosine, DeviceVectorReference Reference);

/// <summary>
/// Host port that decides about a device whose vectors were compared with those an index was built with. It is asked for every compared
/// device at every load of a model, also when the vectors are equal. An implementation can read a setting or decide per model;
/// <see cref="DeviceVectorPolicies"/> has the usual ones.
/// </summary>
public interface IDeviceVectorPolicy
{
    /// <summary>
    /// Decides about one device. A device with <see cref="DeviceVectorDecision.Use"/> always wins over one that deviates. An exception counts
    /// as <see cref="DeviceVectorDecision.Refuse"/>, except for the cancellation of <paramref name="cancellationToken"/>.
    /// </summary>
    ValueTask<DeviceVectorDecision> DecideAsync(DeviceVectorComparison comparison, CancellationToken cancellationToken = default);
}

/// <summary>
/// Policies with a limit: a device at or above it is used. The limit is a cosine similarity above 0 and at most 1. A similarity that is not
/// a number is below every limit.
/// </summary>
public static class DeviceVectorPolicies
{
    /// <summary>Refuses a device below 0.99.</summary>
    public static IDeviceVectorPolicy Default { get; } = RefuseBelow(0.99);

    /// <summary>A device below the limit is not used.</summary>
    public static IDeviceVectorPolicy RefuseBelow(double minCosine) => new Limit(minCosine, DeviceVectorDecision.Refuse);

    /// <summary>A device below the limit computes queries only.</summary>
    public static IDeviceVectorPolicy QueriesOnlyBelow(double minCosine) => new Limit(minCosine, DeviceVectorDecision.QueriesOnly);

    /// <summary>
    /// A device below the limit computes everything, and its results are marked. The engine does not store the mark: the application records
    /// which passages have <see cref="EmbeddingResult.Deviates"/>, to embed them again later.
    /// </summary>
    public static IDeviceVectorPolicy UseAndMarkBelow(double minCosine) => new Limit(minCosine, DeviceVectorDecision.UseAndMark);

    private sealed class Limit : IDeviceVectorPolicy
    {
        private readonly double _minCosine;
        private readonly DeviceVectorDecision _below;

        public Limit(double minCosine, DeviceVectorDecision below)
        {
            // Written so that a value that is not a number is refused too.
            if (!(minCosine > 0 && minCosine <= 1))
            {
                throw new ArgumentOutOfRangeException(nameof(minCosine), minCosine, "The limit must be above 0 and at most 1.");
            }
            _minCosine = minCosine;
            _below = below;
        }

        public ValueTask<DeviceVectorDecision> DecideAsync(DeviceVectorComparison comparison, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(comparison);
            return ValueTask.FromResult(comparison.MinCosine >= _minCosine ? DeviceVectorDecision.Use : _below);
        }
    }
}
