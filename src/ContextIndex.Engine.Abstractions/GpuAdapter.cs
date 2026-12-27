// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine;

/// <summary>Whether a graphics adapter has memory of its own.</summary>
public enum GpuKind
{
    /// <summary>Not known.</summary>
    Unknown,

    /// <summary>A card or chip with fast memory of its own.</summary>
    Discrete,

    /// <summary>A part of the processor. It computes in the memory of the computer, also where a part of that is set aside for it.</summary>
    Integrated,
}

/// <summary>A graphics adapter (GPU) of this machine, as a package that computes on it lists it.</summary>
/// <param name="Id">
/// <c>gpu-</c> and 20 hexadecimal digits, to be stored in settings. It stays the same after a restart, a driver update and a change of the
/// order of the adapters. It is a hash of the vendor, the model, the board and the PCI address; without a PCI address, identical cards are
/// numbered in the order of the system. A card in another slot has another id.
/// </param>
/// <param name="Name">The name the driver gives it. It can change with the driver.</param>
public sealed record GpuAdapter(string Id, string Name)
{
    /// <summary>The PCI vendor id, for example 0x10DE; 0: not known.</summary>
    public uint VendorId { get; init; }

    /// <summary>The PCI device id, which stands for the model; 0: not known.</summary>
    public uint DeviceId { get; init; }

    /// <summary>The PCI subsystem id, which stands for the board: the subsystem in the upper, its vendor in the lower 16 bits; 0: not known.</summary>
    public uint SubsystemId { get; init; }

    /// <summary>The PCI address as <c>domain:bus:device.function</c>, for example <c>0000:01:00.0</c>; null: not known.</summary>
    public string? PciAddress { get; init; }

    /// <summary>The version of the driver; null: not known.</summary>
    public string? DriverVersion { get; init; }

    /// <summary>Discrete or integrated, as the runtime or the operating system says.</summary>
    public GpuKind Kind { get; init; }

    /// <summary>
    /// The memory of the adapter in bytes; 0: not known. For an integrated GPU this is only the part of the computer's memory that is set aside
    /// for it, never all it can use: see <see cref="SharedMemoryBytes"/>.
    /// </summary>
    public long MemoryBytes { get; init; }

    /// <summary>
    /// The memory of the computer the adapter may use besides its own, in bytes; 0: not known. For an integrated GPU this is most of what it
    /// can use. Windows reports the most it would give, not what is free.
    /// </summary>
    public long SharedMemoryBytes { get; init; }

    /// <summary>
    /// The memory of the adapter that was free when it was listed, in bytes, as the runtime that listed it says; null: not known, for example
    /// without a native library (<c>LlamaCppGpus.ListInstalled</c>). llama.cpp lists it. Other programs change it at any time, so read a new
    /// list for a new number. A driver that cannot tell it reports all the memory. It takes part in the equality of the record.
    /// </summary>
    public long? FreeMemoryBytes { get; init; }

    /// <summary>
    /// The LUID of the adapter in Windows, with the high part in the upper 32 bits; null: not known, or another system. With it the same card
    /// is found in the list of another Windows API or of another runtime in the same process. Windows assigns it anew at every start, so it is
    /// never stored: that is what <see cref="Id"/> is for.
    /// </summary>
    public long? AdapterLuid { get; init; }
}
