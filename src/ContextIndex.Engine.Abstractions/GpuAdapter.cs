// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine;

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

    /// <summary>The memory of the adapter in bytes: its own memory, or for llama.cpp all it can use; 0: not known.</summary>
    public long MemoryBytes { get; init; }
}
