// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Globalization;
using System.Runtime.InteropServices;
using ContextIndex.Engine.Hardware;

namespace ContextIndex.Engine.Chat.LlamaCpp;

/// <summary>The kind of a device, with the numbers of llama.cpp.</summary>
internal enum LlamaDeviceKind
{
    Processor,
    Gpu,
    IntegratedGpu,
    Accelerator,
    Meta,
}

/// <summary>A device of llama.cpp. The name (<c>Vulkan0</c>) contains its current place.</summary>
internal sealed record LlamaDevice(string Name, string Description, LlamaDeviceKind Kind, string? PciAddress, long MemoryBytes);

/// <summary>The graphics processors llama.cpp can use on this machine.</summary>
public static class LlamaCppGpus
{
    /// <summary>
    /// The graphics processors of the native backend the application ships, for <see cref="LlamaCppModelOptions.GpuId"/>. Empty: the backend
    /// has none. It loads the native library, with graphics processors, when this process did not load it before; that can take a second.
    /// </summary>
    /// <param name="configureNativeLibrary">As <see cref="LlamaCppModelOptions.ConfigureNativeLibrary"/>.</param>
    /// <exception cref="ChatFailureException"><see cref="EngineMessageCodes.ChatRuntimeMissing"/>.</exception>
    public static IReadOnlyList<GpuAdapter> List(bool configureNativeLibrary = true)
    {
        LlamaNative.EnsureLoaded(gpu: true, configureNativeLibrary);
        var devices = LlamaNative.Devices();
        return [.. List(devices, FromSystem(devices)).Select(gpu => gpu.Adapter)];
    }

    /// <summary>The name of the device with the id for LLamaSharp, or null when it is not there.</summary>
    internal static string? DeviceName(string id)
    {
        var devices = LlamaNative.Devices();
        return DeviceName(devices, FromSystem(devices), id);
    }

    internal static string? DeviceName(IReadOnlyList<LlamaDevice> devices, IReadOnlyList<GpuAdapter> system, string id) =>
        List(devices, system).FirstOrDefault(gpu => gpu.Adapter.Id == id) is { } found ? devices[found.Index].Name : null;

    /// <param name="devices">All devices of llama.cpp.</param>
    /// <param name="system">The adapters the operating system knows; llama.cpp does not report the vendor and the model of a card.</param>
    internal static IReadOnlyList<DetectedGpu> List(IReadOnlyList<LlamaDevice> devices, IReadOnlyList<GpuAdapter> system)
    {
        var addresses = new HashSet<string>(StringComparer.Ordinal);
        var found = new List<(LlamaDevice Device, string? Address, int Index)>();
        for (var index = 0; index < devices.Count; index++)
        {
            var address = GpuIdentity.PciAddress(devices[index].PciAddress);
            // Two backends can offer the same card; llama.cpp takes the first one too.
            if (devices[index].Kind is LlamaDeviceKind.Gpu or LlamaDeviceKind.IntegratedGpu && (address is null || addresses.Add(address)))
            {
                found.Add((devices[index], address, index));
            }
        }
        return GpuIdentity.WithIds(found.Select(gpu => new DetectedGpu(
            (Known(gpu.Device, gpu.Address) ?? new GpuAdapter("", "") { PciAddress = gpu.Address }) with
            {
                Name = gpu.Device.Description,
            },
            gpu.Index)).Select(gpu => gpu with { Adapter = WithMemory(gpu.Adapter, devices[gpu.Index]) }));

        // Not every Vulkan driver reports the address. The name, which both lists have from the driver, then has to be clear.
        GpuAdapter? Known(LlamaDevice device, string? address)
        {
            if (address is not null)
            {
                return system.FirstOrDefault(adapter => adapter.PciAddress == address);
            }
            var named = system.Where(adapter => adapter.Name == device.Description && !addresses.Contains(adapter.PciAddress ?? "")).Take(2).ToList();
            return named.Count == 1 && found.Count(other => other.Address is null && other.Device.Description == device.Description) == 1 ? named[0] : null;
        }
    }

    /// <summary>
    /// llama.cpp reports everything a device can use. For an integrated GPU that is most of the memory of the computer, so it is no memory of
    /// its own.
    /// </summary>
    private static GpuAdapter WithMemory(GpuAdapter adapter, LlamaDevice device)
    {
        // Metal calls every device a GPU; those of Apple's own chips share the memory of the computer.
        var integrated = device.Kind == LlamaDeviceKind.IntegratedGpu || adapter.Kind == GpuKind.Integrated
            || (OperatingSystem.IsMacOS() && RuntimeInformation.ProcessArchitecture == Architecture.Arm64);
        return integrated
            ? adapter with { Kind = GpuKind.Integrated, SharedMemoryBytes = adapter.SharedMemoryBytes > 0 ? adapter.SharedMemoryBytes : device.MemoryBytes }
            : adapter with { Kind = GpuKind.Discrete, MemoryBytes = device.MemoryBytes };
    }

    private static IReadOnlyList<GpuAdapter> FromSystem(IReadOnlyList<LlamaDevice> devices) => OperatingSystem.IsWindows()
        ? [.. DxgiAdapters.List().Select(gpu => gpu.Adapter)]
        : [.. devices.Select(device => GpuIdentity.PciAddress(device.PciAddress)).OfType<string>().Select(FromSysfs).OfType<GpuAdapter>()];

    /// <summary>Linux describes every PCI device in a folder with its address as name. The address was checked by <see cref="GpuIdentity.PciAddress"/>.</summary>
    private static GpuAdapter? FromSysfs(string address)
    {
        var folder = "/sys/bus/pci/devices/" + address + "/";
        return Read("vendor") is var vendor and not 0 && Read("device") is var device and not 0
            ? new GpuAdapter("", "")
            {
                VendorId = vendor, DeviceId = device, SubsystemId = (Read("subsystem_device") << 16) | Read("subsystem_vendor"), PciAddress = address,
            }
            : null;

        uint Read(string file)
        {
            try
            {
                var text = File.ReadAllText(folder + file).AsSpan().Trim();
                return text.StartsWith("0x") && uint.TryParse(text[2..], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var value) ? value : 0;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return 0;
            }
        }
    }
}
