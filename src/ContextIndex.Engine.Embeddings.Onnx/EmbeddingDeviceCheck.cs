// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Embeddings.Onnx;

/// <summary>What <see cref="OnnxEmbeddingSession.CheckDevice"/> does with the texts.</summary>
public sealed record EmbeddingDeviceCheckOptions
{
    /// <summary>
    /// The most tokens of a text; longer ones are cut. It must be the limit the stored vectors were made with, otherwise the vectors of long texts
    /// differ on every device. Null, and any value above it: <see cref="OnnxEmbeddingModel.MaxInputTokens"/>.
    /// </summary>
    public int? MaxTokens { get; init; }

    /// <summary>
    /// The most padded tokens in one batch of the comparison alone against batched. Take the value the application works with. 1: no batches. Null:
    /// the default of <see cref="OnnxEmbeddingOptions.MaxBatchTokens"/> on a device that uses batches
    /// (<see cref="IExecutionProviderModule.UsesBatches"/>), and no batches on another one. With fixed shapes the batches are those of the shapes,
    /// whatever the value above 1 is.
    /// </summary>
    public int? MaxBatchTokens { get; init; }
}

/// <summary>The cosine similarity of several pairs of vectors, each pair of one text.</summary>
/// <param name="Min">The lowest one. It is what a limit belongs to: one text with a wrong vector hardly changes the mean.</param>
/// <param name="Mean">The mean.</param>
/// <param name="Texts">The texts that were compared, at least one.</param>
public sealed record EmbeddingCosines(double Min, double Mean, int Texts)
{
    /// <summary>Null when nothing was compared.</summary>
    internal static EmbeddingCosines? Of(IReadOnlyCollection<double> cosines) =>
        cosines.Count == 0 ? null : new EmbeddingCosines(cosines.Min(), cosines.Average(), cosines.Count);
}

/// <summary>
/// The software and the processor behind the vectors of a session, apart from the model and the device. The application stores it with the vectors of its
/// probe texts and checks the device again when it is no longer equal (<c>==</c>). It contains no name of the machine or the user.
/// </summary>
/// <remarks>
/// It does not say which computer it is: when the stored vectors can move to another one, the application records that itself.
/// </remarks>
/// <param name="RuntimeVersion">The version of the native ONNX Runtime.</param>
/// <param name="OperatingSystem">The operating system and its version.</param>
/// <param name="InstructionSet">
/// The instruction set of the processor that matters for inference, for example <c>avx2</c>: models with 8-bit weights can give other vectors with another one.
/// </param>
public sealed record EmbeddingProbeIdentity(string RuntimeVersion, string OperatingSystem, string InstructionSet)
{
    /// <summary>
    /// The version of the driver of the graphics adapter when the session was opened. Known for DirectML devices. Null for the processor and when it is
    /// not known, as for CUDA, WebGPU, other providers and devices of the application: then a new driver is not noticed, unless the application adds
    /// the version itself (<c>identity with { DriverVersion = … }</c>).
    /// </summary>
    public string? DriverVersion { get; init; }

    /// <summary>The version of <c>DirectML.dll</c> for a DirectML device; null for every other one, and when it is not known.</summary>
    public string? DirectMlVersion { get; init; }
}

/// <summary>
/// What <see cref="OnnxEmbeddingSession.CheckDevice"/> found. The engine only measures: whether the device is used, and from which limit on, is decided by
/// the application.
/// </summary>
/// <param name="DeviceId">The device.</param>
/// <param name="SpaceId">The <see cref="VectorSpace.Id"/> of the vectors.</param>
/// <param name="Identity">What the vectors were computed with (<see cref="OnnxEmbeddingSession.ProbeIdentity"/>).</param>
public sealed record EmbeddingDeviceCheck(string DeviceId, string SpaceId, EmbeddingProbeIdentity Identity)
{
    /// <summary>
    /// The vectors of the device, each text alone, against the stored ones. Every stored text counts: one without a usable vector on this device has the
    /// cosine 0. Null: there was no record to compare with.
    /// </summary>
    public EmbeddingCosines? Stored { get; init; }

    /// <summary>
    /// The vector of a text alone against the one the same text gets in a batch with others, on this device. Only texts that shared a batch count, so
    /// <see cref="EmbeddingCosines.Texts"/> can be lower than the number of texts. Null: no two texts shared a batch, which says nothing about
    /// batches.
    /// </summary>
    public EmbeddingCosines? Batched { get; init; }

    /// <summary>
    /// The texts with the vectors of this device, to be stored as the record for later checks. Null when a text has no usable vector: such a device is no
    /// reference.
    /// </summary>
    public EmbeddingProbeRecord? Current { get; init; }

    /// <summary>
    /// The comparison with the stored vectors for an <see cref="IDeviceVectorPolicy"/>, for example one of <see cref="DeviceVectorPolicies"/>, with the
    /// reference <see cref="DeviceVectorReference.Imported"/>. Null without <see cref="Stored"/>.
    /// </summary>
    public DeviceVectorComparison? ToComparison() =>
        Stored is null ? null : new DeviceVectorComparison(DeviceId, SpaceId, Stored.Min, DeviceVectorReference.Imported);
}

/// <summary>What only a device can say for an <see cref="EmbeddingProbeIdentity"/>; null: not known.</summary>
internal sealed record DeviceVersions(string? Driver, string? DirectMl);

/// <summary>A device that knows its versions.</summary>
internal interface IVersionedDevice
{
    /// <summary>The versions behind the session that was opened last; null when the device has none.</summary>
    DeviceVersions? Versions { get; }
}
