// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Embeddings;

/// <summary>
/// Decides which devices work on an index run and which one gets each batch. Without a scheduler there is no pool. An application can write its
/// own; the engine has <c>EmbeddingSchedulers.AllDevices</c>, <c>FastDevices</c> and <c>Only</c>.
/// <para>
/// A scheduler cannot damage an index: it only names devices, and the pool checks them. What it answers wrongly, and an exception, counts as
/// <see cref="EmbeddingRoute.Automatic"/> and is reported once per run (<see cref="Events.EmbeddingSchedulerIssue"/>). During a run its members
/// are called one after the other, never at the same time. The scheduler itself has no time limit: an application that runs foreign code in it adds
/// one. The pool's own batches do have one, independent of the scheduler (<c>ResourceLimits.MaxGpuTimePercent</c>, <c>MaxCpuTimePercent</c>).
/// </para>
/// </summary>
public interface IEmbeddingScheduler
{
    /// <summary>Called once before a run. Null, or a plan without a device: the run works without a pool, and so it does after an exception.</summary>
    ValueTask<EmbeddingPoolPlan?> PlanAsync(EmbeddingPoolRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    /// Chooses the device of the next batch, when at least one is free. Must return at once: the run waits for it. Default:
    /// <see cref="EmbeddingRoute.Automatic"/>.
    /// </summary>
    EmbeddingRoute Route(EmbeddingRouteRequest request) => EmbeddingRoute.Automatic;

    /// <summary>
    /// Chooses a running batch that a free device computes as well, at the end of a run with <see cref="EmbeddingPoolPlan.RepeatLastBatches"/>: when
    /// no passage waits any more, a device is free and a batch runs on one device only. It is asked again after every repeat, when a batch
    /// ends, and when the devices or the plan change. Must return at once. Default: <see cref="EmbeddingRepeat.Automatic"/>.
    /// </summary>
    EmbeddingRepeat Repeat(EmbeddingRepeatRequest request) => EmbeddingRepeat.Automatic;

    /// <summary>
    /// Called after every batch, for a scheduler that learns, also when the device failed. Not for an attempt that was cancelled. Must return at
    /// once. Default: does nothing.
    /// </summary>
    void Completed(EmbeddingBatchCompletion completion)
    {
    }
}

/// <summary>What a scheduler knows before a run.</summary>
/// <param name="ModelId">The embedding model.</param>
/// <param name="PendingPassages">The passages without a vector.</param>
/// <param name="Devices">The devices of the pool source, also those that cannot run the model (<see cref="EmbeddingPoolDevice.Problem"/>).</param>
public sealed record EmbeddingPoolRequest(string ModelId, long PendingPassages, IReadOnlyList<EmbeddingPoolDevice> Devices);

/// <summary>Where a batch goes.</summary>
public readonly record struct EmbeddingRoute
{
    private EmbeddingRoute(string? deviceId, bool isHold)
    {
        DeviceId = deviceId;
        IsHold = isHold;
    }

    /// <summary>The free device with the fewest running batches; among equal ones the first of the plan. It is also the default value.</summary>
    public static EmbeddingRoute Automatic => default;

    /// <summary>
    /// The batch, and all behind it, wait for a busy device. The scheduler is asked again when a batch ends or the devices change. After 2 seconds,
    /// or when no device is busy, <see cref="Automatic"/> applies.
    /// </summary>
    public static EmbeddingRoute Hold { get; } = new(null, isHold: true);

    /// <summary>The device the batch goes to; null for <see cref="Automatic"/> and <see cref="Hold"/>.</summary>
    public string? DeviceId { get; }

    /// <summary>The batch waits.</summary>
    public bool IsHold { get; }

    /// <summary>A free device of <see cref="EmbeddingRouteRequest.Devices"/>.</summary>
    public static EmbeddingRoute To(string deviceId)
    {
        ArgumentException.ThrowIfNullOrEmpty(deviceId);
        return new(deviceId, isHold: false);
    }
}

/// <summary>The next batch and the state of the devices.</summary>
/// <param name="Texts">
/// Texts of the batch. A device with smaller batches (<see cref="EmbeddingPoolPlan.MaxBatchTexts"/>) takes only a part; the rest is the next batch.
/// </param>
/// <param name="Characters">The length of these texts together.</param>
/// <param name="Devices">The devices that work now, in the order of the plan, also the busy ones.</param>
public sealed record EmbeddingRouteRequest(int Texts, long Characters, IReadOnlyList<EmbeddingExecutorLoad> Devices)
{
    /// <summary>Passages no device has started, this batch included; null while more passages may follow.</summary>
    public long? RemainingPassages { get; init; }

    /// <summary>Passages that were read already and wait behind this batch. The source can have more.</summary>
    public long QueuedPassages { get; init; }

    /// <summary>
    /// Passages without a result, this batch and the running ones included; null while more passages may follow. An application that knows how many
    /// there are in all counts for itself.
    /// </summary>
    public long? UnfinishedPassages { get; init; }

    /// <summary>How often this batch was held already.</summary>
    public int Holds { get; init; }
}

/// <summary>Whether a running batch is computed a second time.</summary>
public readonly record struct EmbeddingRepeat
{
    private EmbeddingRepeat(int? batch, string? deviceId, bool isNone, TimeSpan? askAgainAfter)
    {
        Batch = batch;
        DeviceId = deviceId;
        IsNone = isNone;
        AskAgainAfter = askAgainAfter;
    }

    /// <summary>
    /// The rule of the dispatcher: the fastest free device repeats the oldest batch of a slower one at once, and any other batch when it takes longer
    /// than the free device would need. It is also the default value.
    /// </summary>
    public static EmbeddingRepeat Automatic => default;

    /// <summary>No batch is repeated now.</summary>
    public static EmbeddingRepeat None { get; } = new(null, null, isNone: true, null);

    /// <summary>The index in <see cref="EmbeddingRepeatRequest.Batches"/>; null for the other answers.</summary>
    public int? Batch { get; }

    /// <summary>The device that computes the batch as well; null for the other answers.</summary>
    public string? DeviceId { get; }

    /// <summary>No batch is repeated now (<see cref="None"/> and <see cref="NotBefore"/>).</summary>
    public bool IsNone { get; }

    /// <summary>When the scheduler is asked again at the latest; null: only when something has changed.</summary>
    public TimeSpan? AskAgainAfter { get; }

    /// <summary>No batch is repeated now; the scheduler is asked again after this time, or earlier when something has changed.</summary>
    /// <param name="time">Above zero. Less than 10 milliseconds counts as 10 milliseconds, more than an hour as an hour.</param>
    public static EmbeddingRepeat NotBefore(TimeSpan time)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(time, TimeSpan.Zero);
        return new(null, null, isNone: true, time);
    }

    /// <summary>A free device computes the batch as well. The first result is kept and the other attempt is cancelled.</summary>
    /// <param name="batch">The index in <see cref="EmbeddingRepeatRequest.Batches"/>.</param>
    /// <param name="deviceId">
    /// A free device of <see cref="EmbeddingRepeatRequest.Devices"/>, not the one that has the batch, and one that takes batches of this size
    /// (<see cref="EmbeddingPoolPlan.MaxBatchTexts"/>).
    /// </param>
    public static EmbeddingRepeat On(int batch, string deviceId)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(batch);
        ArgumentException.ThrowIfNullOrEmpty(deviceId);
        return new(batch, deviceId, isNone: false, null);
    }
}

/// <summary>The end of a run: the batches that still run, and the state of the devices.</summary>
/// <param name="Batches">The batches that run on one device only, the oldest one first; at least one.</param>
/// <param name="Devices">The devices that work now, in the order of the plan, also the busy ones; at least one is free.</param>
public sealed record EmbeddingRepeatRequest(IReadOnlyList<EmbeddingRunningBatch> Batches, IReadOnlyList<EmbeddingExecutorLoad> Devices);

/// <summary>A batch that a device computes now.</summary>
/// <param name="DeviceId">The device. It can be one that the plan does not name any more.</param>
/// <param name="Texts">Its texts.</param>
/// <param name="Characters">The length of these texts together.</param>
/// <param name="Elapsed">How long the device has been working on it.</param>
public sealed record EmbeddingRunningBatch(string DeviceId, int Texts, long Characters, TimeSpan Elapsed);

/// <summary>What a device is doing.</summary>
/// <param name="DeviceId">The device.</param>
/// <param name="Kind">Its kind.</param>
/// <param name="Running">Batches it computes now.</param>
/// <param name="MaxConcurrentBatches">Batches it takes at the same time. It is free while <paramref name="Running"/> is smaller.</param>
public sealed record EmbeddingExecutorLoad(string DeviceId, EmbeddingDeviceKind Kind, int Running, int MaxConcurrentBatches)
{
    /// <summary>The speed of the device in this run; null: it has finished no batch yet.</summary>
    public double? PassagesPerSecond { get; init; }
}

/// <summary>A batch that ended.</summary>
/// <param name="DeviceId">The device that computed it.</param>
/// <param name="Texts">Its texts.</param>
/// <param name="Tokens">The tokens the model read; 0 after an error.</param>
/// <param name="Duration">The time from the start to the end of the call.</param>
/// <param name="Error">
/// Why the device failed, so that it left the pool and the texts go to another one; null when it did not. Single texts that failed are not an error
/// of the batch.
/// </param>
public sealed record EmbeddingBatchCompletion(string DeviceId, int Texts, long Tokens, TimeSpan Duration, EngineMessage? Error);
