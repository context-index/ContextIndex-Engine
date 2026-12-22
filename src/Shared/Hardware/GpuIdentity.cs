// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace ContextIndex.Engine.Hardware;

/// <summary>An adapter and its place in the list it was read from. The place is only valid now; it is never stored.</summary>
internal sealed record DetectedGpu(GpuAdapter Adapter, int Index);

/// <summary>
/// Makes the ids of <see cref="GpuAdapter"/>. This file is compiled into every package that lists adapters, so that they agree on the id of a
/// card. Applications store the ids: what goes into the hash must never change.
/// </summary>
internal static class GpuIdentity
{
    /// <summary>
    /// The adapters with their ids. Adapters that are the same in everything the hash contains are numbered in their order: identical cards
    /// without a PCI address, or parts of one card.
    /// </summary>
    public static IReadOnlyList<DetectedGpu> WithIds(IEnumerable<DetectedGpu> gpus)
    {
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        var result = new List<DetectedGpu>();
        foreach (var gpu in gpus)
        {
            var adapter = gpu.Adapter;
            var key = string.Create(CultureInfo.InvariantCulture,
                $"ContextIndex.Engine.Gpu.v1|{adapter.VendorId:x4}|{adapter.DeviceId:x4}|{adapter.SubsystemId:x8}|{PciAddress(adapter.PciAddress)}");
            if (adapter is { VendorId: 0, DeviceId: 0, PciAddress: null })
            {
                key += "|" + adapter.Name;
            }
            var number = seen[key] = seen.GetValueOrDefault(key) + 1;
            var hash = SHA256.HashData(Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $"{key}|{number}")));
            result.Add(gpu with { Adapter = adapter with { Id = "gpu-" + Convert.ToHexStringLower(hash.AsSpan(0, 10)) } });
        }
        return result;
    }

    /// <summary>
    /// The address in one form (<c>0000:01:00.0</c>), or null when it is none. Address 0 is the bridge of the processor, never a graphics
    /// adapter; drivers of virtual adapters report it, or only ones, when there is no address.
    /// </summary>
    public static string? PciAddress(string? reported)
    {
        var parts = reported?.Split(':', '.');
        if (parts is not { Length: 4 } || !Read(parts[0], 0xFFFF, out var domain) || !Read(parts[1], 0xFF, out var bus)
            || !Read(parts[2], 0x1F, out var device) || !Read(parts[3], 7, out var function) || (domain | bus | device | function) == 0)
        {
            return null;
        }
        return string.Create(CultureInfo.InvariantCulture, $"{domain:x4}:{bus:x2}:{device:x2}.{function:x}");

        static bool Read(string text, uint largest, out uint value) =>
            uint.TryParse(text, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out value) && value <= largest;
    }
}
