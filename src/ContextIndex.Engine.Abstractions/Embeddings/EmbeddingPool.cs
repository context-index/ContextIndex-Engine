// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Collections.ObjectModel;

namespace ContextIndex.Engine.Embeddings;

/// <summary>
/// One device that has the model in memory and computes the vectors of passages. An <see cref="IEmbeddingPool"/> opens and closes it.
/// </summary>
public interface IEmbeddingExecutor
{
    /// <summary>The id of the device, chosen by the application. It is unique in its pool and never changes.</summary>
    string DeviceId { get; }

    /// <summary>What is known about the device.</summary>
    EmbeddingDeviceInfo Info { get; }

    /// <summary>
    /// How many calls the device takes at the same time; 0: it takes no work now. The value may change;
    /// <see cref="IEmbeddingPool.WaitForChangeAsync"/> reports that. It must return at once.
    /// </summary>
    int MaxConcurrentBatches { get; }

    /// <summary>
    /// Embeds passages; the results have the order of <paramref name="texts"/>. It is called from several threads, at most
    /// <see cref="MaxConcurrentBatches"/> times at once.
    /// <para>
    /// A text that fails gets an <see cref="EmbeddingResult.Error"/> and is not tried again. When the device itself cannot go on, the call
    /// throws an <see cref="EmbeddingException"/>, with <see cref="EngineMessageCodes.EmbeddingDeviceLost"/> for a device that stopped
    /// working: the texts then go to another device. The executor finds out which of the two it is, for example with a short text that is
    /// known to work. After a cancelled token it returns as soon as it can.
    /// </para>
    /// </summary>
    ValueTask<IReadOnlyList<EmbeddingResult>> EmbedPassagesAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken = default);
}

/// <summary>
/// The devices that work on one index run, each with the whole model. The pool opens and checks them, applies the limits of the resource budget
/// that forbid a kind of device, and closes them when it is disposed. Dispose it after the run, not during one.
/// </summary>
public interface IEmbeddingPool : IAsyncDisposable
{
    /// <summary>
    /// The devices that work now. It must return at once and may be read from any thread. While none of the devices that were asked for can work for
    /// now, for example because a limit forbids them, the pool may have another one that stands in for them.
    /// </summary>
    IReadOnlyList<IEmbeddingExecutor> Executors { get; }

    /// <summary>All devices that were tried, with what came of them.</summary>
    IReadOnlyList<EmbeddingDeviceStatus> Devices { get; }

    /// <summary>
    /// Waits until <see cref="Executors"/>, or the <see cref="IEmbeddingExecutor.MaxConcurrentBatches"/> of one of them, has changed since the
    /// last call returned (the first call: since the pool was opened). A change between two calls is not lost: the next one returns at once.
    /// One caller waits at a time.
    /// </summary>
    /// <returns>
    /// False when no further device will join: a run without a working device then ends instead of waiting. A device that is closed only because
    /// a limit forbids it can still join; a lost one cannot.
    /// </returns>
    ValueTask<bool> WaitForChangeAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Opens the devices of an embedding model as a pool. A provider that can do this implements it beside <see cref="IEmbeddingProvider"/>.
/// </summary>
public interface IEmbeddingPoolSource
{
    /// <summary>The devices a pool could have, also those that cannot run the model (<see cref="EmbeddingPoolDevice.Problem"/>). Opens none.</summary>
    ValueTask<IReadOnlyList<EmbeddingPoolDevice>> ListPoolDevicesAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Opens the devices. Returns when the first one works; the others join later (<see cref="IEmbeddingPool.WaitForChangeAsync"/>). A device that
    /// fails, or whose vectors do not fit those of the others or of the index, is left out and listed in <see cref="IEmbeddingPool.Devices"/>.
    /// Throws <see cref="EmbeddingException"/> when none works.
    /// </summary>
    ValueTask<IEmbeddingPool> OpenPoolAsync(IReadOnlyList<EmbeddingPoolDeviceUse> devices, CancellationToken cancellationToken = default);
}

/// <summary>A device that a pool could have.</summary>
/// <param name="DeviceId">The id of the device.</param>
/// <param name="Info">What is known about it.</param>
public sealed record EmbeddingPoolDevice(string DeviceId, EmbeddingDeviceInfo Info)
{
    /// <summary>Why the model cannot run there; null: it can, as far as is known.</summary>
    public EngineMessage? Problem { get; init; }

    /// <summary>The measured speed with this model; null: never measured.</summary>
    public double? PassagesPerSecond { get; init; }
}

/// <summary>A device that takes part in a pool.</summary>
/// <param name="DeviceId">The id of the device.</param>
public sealed record EmbeddingPoolDeviceUse(string DeviceId)
{
    /// <summary>Batches at the same time on this device; null: the tuning of the device, or else the options of the provider.</summary>
    public int? ParallelBatches { get; init; }
}

/// <summary>What a scheduler decides before a run.</summary>
/// <param name="Devices">
/// The devices that work, at least one. Where two of them are equally suitable for a batch, the first one gets it. A device of the pool that is
/// not listed gets work only while none of the listed ones is in the pool, or when all of them have failed: it stands in for them.
/// </param>
public sealed record EmbeddingPoolPlan(IReadOnlyList<EmbeddingPoolDeviceUse> Devices)
{
    /// <summary>Texts per batch, from 1 to 1,000; a value outside counts as the nearest one. Null: chosen by the dispatcher, or in an index run
    /// of the engine by <see cref="IEmbeddingProvider.PreferredBatchSize"/>.</summary>
    public int? BatchTexts { get; init; }

    /// <summary>Smaller batches for single devices, by <see cref="EmbeddingPoolDeviceUse.DeviceId"/>, for example for a slow one. At least 1.</summary>
    public IReadOnlyDictionary<string, int> MaxBatchTexts { get; init; } = ReadOnlyDictionary<string, int>.Empty;

    /// <summary>
    /// When nothing waits any more, a free device also computes a batch that a slower one is still working on. The first result is kept and the
    /// other attempt is cancelled. It shortens the end of a run and costs double work there. <see cref="IEmbeddingScheduler.Repeat"/> can choose the
    /// batch. Default: false.
    /// </summary>
    public bool RepeatLastBatches { get; init; }
}
