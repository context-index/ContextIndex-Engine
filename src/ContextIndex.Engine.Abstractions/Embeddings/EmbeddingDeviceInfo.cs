// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Embeddings;

/// <summary>What kind of hardware computes vectors. Later versions can add kinds.</summary>
public enum EmbeddingDeviceKind
{
    /// <summary>Not said. The id <c>cpu</c> then stands for the processor, and every other device counts as a GPU.</summary>
    Unknown,

    /// <summary>The processor.</summary>
    Cpu,

    /// <summary>A graphics processor, integrated or on a card.</summary>
    Gpu,

    /// <summary>A processor for neural networks.</summary>
    Npu,

    /// <summary>A device of another computer.</summary>
    Remote,
}

/// <summary>What is known about a device that computes vectors.</summary>
/// <param name="Kind">The kind of the device.</param>
public sealed record EmbeddingDeviceInfo(EmbeddingDeviceKind Kind)
{
    /// <summary>A name to show to people. It can change with the driver, so it is never compared or stored as a choice. Null: not known.</summary>
    public string? Name { get; init; }

    /// <summary>The PCI vendor id, for example 0x10DE; null: not known.</summary>
    public int? VendorId { get; init; }

    /// <summary>
    /// The GPU by its <see cref="GpuAdapter.Id"/>, so that <see cref="Resources.ResourceLimits.GpuLimits"/> and
    /// <see cref="Resources.ResourceLimits.GpuId"/> find it. Null: no GPU, or not known.
    /// </summary>
    public string? GpuId { get; init; }

    /// <summary>The device computes in the memory of the computer, as an integrated GPU or an NPU does. False: it has its own, or it is not known.</summary>
    public bool SharesSystemMemory { get; init; }

    /// <summary>The memory of the device in bytes; null: not known.</summary>
    public long? MemoryBytes { get; init; }
}
