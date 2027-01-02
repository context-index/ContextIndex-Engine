// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Embeddings;

/// <summary>One measured call that embedded passages.</summary>
/// <param name="ModelId">The model.</param>
/// <param name="DeviceId">The device or devices that computed it.</param>
/// <param name="Threads">Inferences that could run at the same time.</param>
/// <param name="Chunks">Passages embedded.</param>
/// <param name="Tokens">Tokens read.</param>
/// <param name="Duration">Wall time of the call.</param>
public sealed record SpeedSample(string ModelId, string DeviceId, int Threads, int Chunks, long Tokens, TimeSpan Duration);

/// <summary>The measured speed of one model on one device with one thread count. Recent samples count more.</summary>
/// <param name="ModelId">The embedding model.</param>
/// <param name="DeviceId">The device or devices that computed.</param>
/// <param name="Threads">Inferences that ran at the same time.</param>
public sealed record SpeedMeasurement(string ModelId, string DeviceId, int Threads)
{
    /// <summary>Passages of the samples, weighted.</summary>
    public double Chunks { get; init; }

    /// <summary>Tokens of the samples, weighted.</summary>
    public double Tokens { get; init; }

    /// <summary>Wall time of the samples in seconds, weighted.</summary>
    public double Seconds { get; init; }

    /// <summary>When the last sample was recorded.</summary>
    public DateTimeOffset UpdatedAt { get; init; }

    /// <summary>Passages per second; 0 without a measured time.</summary>
    public double ChunksPerSecond => Seconds > 0 ? Chunks / Seconds : 0;
}

/// <summary>Host port that keeps measured embedding speeds, for example to estimate how long an index run takes.</summary>
public interface ISpeedSampleStore
{
    /// <summary>Adds a sample.</summary>
    ValueTask RecordAsync(SpeedSample sample, CancellationToken cancellationToken = default);

    /// <summary>The speeds measured so far.</summary>
    ValueTask<IReadOnlyList<SpeedMeasurement>> ReadAsync(CancellationToken cancellationToken = default);
}

/// <summary>What became of a device when a model was loaded, or afterwards (<see cref="Lost"/>).</summary>
public enum EmbeddingDeviceState
{
    /// <summary>The device computes vectors.</summary>
    Active,

    /// <summary>The device or its native library is not available, or it cannot run the model.</summary>
    Failed,

    /// <summary>
    /// The vectors of the device differ from those of the first active device or from the stored probe vectors
    /// (<see cref="IProbeVectorStore"/>), so it is not used. A device that differs from the stored ones and is used all the same
    /// (<see cref="IDeviceVectorPolicy"/>) is <see cref="Active"/>.
    /// </summary>
    Inconsistent,

    /// <summary>
    /// The device worked after the load and then stopped, for example because its driver was reset or the card was removed: a text and then a
    /// short test text failed on it. Another device takes over only when the host has asked the provider for it.
    /// </summary>
    Lost,
}

/// <summary>A device that was tried when a model was loaded.</summary>
/// <param name="DeviceId">The device that was tried.</param>
/// <param name="State">What came of it.</param>
public sealed record EmbeddingDeviceStatus(string DeviceId, EmbeddingDeviceState State)
{
    /// <summary>
    /// The type of the error for <see cref="EmbeddingDeviceState.Failed"/>, or <see cref="EngineMessageCodes.EmbeddingDeviceMismatch"/> for
    /// a device that does not fit the stored probe vectors, or <see cref="EngineMessageCodes.GpuAdapterMissing"/> for a graphics adapter that is
    /// not present, or <see cref="EngineMessageCodes.EmbeddingDeviceLost"/> for <see cref="EmbeddingDeviceState.Lost"/>. Never a message: it could
    /// contain a path.
    /// </summary>
    public string? Error { get; init; }

    /// <summary>
    /// The message of the failure with a local path, a UNC share, a host name and an id removed, for more to go on than <see cref="Error"/>
    /// alone; null when there is nothing safe left after removing them, when the device did not itself fail (for example, another device left
    /// out together with the one that did, without having failed on its own), or in a profile from before this member existed. Never a path,
    /// a share, a host name or an id: those are always removed, not reported as found.
    /// </summary>
    public string? SanitizedMessage { get; init; }

    /// <summary>The smallest cosine similarity with the first active device over the test texts; null for that device itself.</summary>
    public double? MinCosine { get; init; }

    /// <summary>
    /// The smallest cosine similarity with the stored probe vectors (<see cref="IProbeVectorStore"/>) or, without them, with imported ones of
    /// the application or those of the lost device it replaces, 0 when they cannot be compared; null when there was nothing to compare with. <see cref="Reference"/> says which.
    /// </summary>
    public double? StoredCosine { get; init; }

    /// <summary>The vectors of <see cref="StoredCosine"/>; null when there was nothing to compare with, and in profiles of older versions.</summary>
    public DeviceVectorReference? Reference { get; init; }

    /// <summary>What the <see cref="IDeviceVectorPolicy"/> decided about the device; null when there was nothing to compare with.</summary>
    public DeviceVectorDecision? Decision { get; init; }

    /// <summary>The device computes the same vector for a text alone and in a batch. Otherwise it gets one text at a time.</summary>
    public bool BatchIndependent { get; init; } = true;
}

/// <summary>
/// Keeps the vectors of a few fixed texts (probes) for every vector space. A provider compares a device with them when it loads the model,
/// so that a device which computes other vectors than the index has is noticed.
/// </summary>
public interface IProbeVectorStore
{
    /// <summary>
    /// The stored vectors, or null when there are none. One that is all zero stands for a text the tokenizer of the model cannot encode.
    /// </summary>
    /// <param name="key">The vector space and the version of the probe texts.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    ValueTask<IReadOnlyList<ReadOnlyMemory<float>>?> ReadAsync(string key, CancellationToken cancellationToken = default);

    /// <summary>Stores the vectors of a key.</summary>
    ValueTask SaveAsync(string key, IReadOnlyList<ReadOnlyMemory<float>> vectors, CancellationToken cancellationToken = default);
}

/// <summary>What was found when a model was loaded on this machine. It contains no machine or user name.</summary>
/// <param name="ModelId">The embedding model that was loaded.</param>
public sealed record HardwareProfile(string ModelId)
{
    /// <summary>The processor architecture, for example <c>X64</c>.</summary>
    public string Architecture { get; init; } = "";

    /// <summary>The instruction set that matters for inference, for example <c>avx2</c>.</summary>
    public string InstructionSet { get; init; } = "";

    /// <summary>Logical processors.</summary>
    public int LogicalProcessors { get; init; }

    /// <summary>The operating system and its version.</summary>
    public string OperatingSystem { get; init; } = "";

    /// <summary>The version of the inference runtime.</summary>
    public string RuntimeVersion { get; init; } = "";

    /// <summary>The devices that were tried, in order.</summary>
    public IReadOnlyList<EmbeddingDeviceStatus> Devices { get; init; } = [];

    /// <summary>
    /// The test texts for devices that the tokenizer of the model cannot encode; 0 for almost every model. The devices were checked with the others.
    /// </summary>
    public int SkippedProbeTexts { get; init; }

    /// <summary>When the model was loaded.</summary>
    public DateTimeOffset MeasuredAt { get; init; }
}

/// <summary>Host port that keeps the last <see cref="HardwareProfile"/> of every model, for example to show it in settings.</summary>
public interface IHardwareProfileStore
{
    /// <summary>Replaces the profile of the model.</summary>
    ValueTask SaveAsync(HardwareProfile profile, CancellationToken cancellationToken = default);

    /// <summary>The stored profiles.</summary>
    ValueTask<IReadOnlyList<HardwareProfile>> ReadAsync(CancellationToken cancellationToken = default);
}
