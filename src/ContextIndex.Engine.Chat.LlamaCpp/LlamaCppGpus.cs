// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Globalization;
using System.Runtime.InteropServices;
using ContextIndex.Engine.Hardware;
using ContextIndex.Engine.Resources;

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
internal sealed record LlamaDevice(string Name, string Description, LlamaDeviceKind Kind, string? PciAddress, long MemoryBytes)
{
    /// <summary>What of it is free now; 0: not known.</summary>
    public long FreeMemoryBytes { get; init; }
}

/// <summary>The card <see cref="LlamaCppGpus.Choose(long, LlamaCppGpuGuard?, bool)"/> took.</summary>
/// <param name="Gpu">The graphics processor. Its <see cref="GpuAdapter.Id"/> is for <see cref="LlamaCppModelOptions.GpuId"/>.</param>
/// <param name="DeviceName">
/// The name of its device in llama.cpp (<c>Vulkan0</c>), for work the application runs itself. It stands for the current place: never store it.
/// </param>
/// <param name="FreeMemoryBytes">
/// What of its memory was free, as <see cref="GpuAdapter.FreeMemoryBytes"/>, already kept within what is free of the computer's own memory
/// when the card is integrated (<see cref="LlamaCppGpus.UsableFreeMemory"/>); null: not known.
/// </param>
public sealed record LlamaCppGpuChoice(GpuAdapter Gpu, string DeviceName, long? FreeMemoryBytes);

/// <summary>The graphics processors llama.cpp can use on this machine.</summary>
public static class LlamaCppGpus
{
    private const string PciDevices = "/sys/bus/pci/devices";

    private static bool OnAppleSilicon => OperatingSystem.IsMacOS() && RuntimeInformation.ProcessArchitecture == Architecture.Arm64;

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
        return [.. List(devices, FromSystem(devices), OnAppleSilicon).Select(gpu => gpu.Adapter)];
    }

    /// <summary>
    /// The devices llama.cpp can use: the processor and the graphics processors of <see cref="List(bool)"/>, each with the backend it is used
    /// with. It loads the native library as <see cref="List(bool)"/> does. For one list with the devices of other packages see
    /// <see cref="ComputePlacements.Merge"/>.
    /// </summary>
    /// <param name="configureNativeLibrary">As <see cref="LlamaCppModelOptions.ConfigureNativeLibrary"/>.</param>
    /// <exception cref="ChatFailureException"><see cref="EngineMessageCodes.ChatRuntimeMissing"/>.</exception>
    public static IReadOnlyList<ComputeDevice> ListComputeDevices(bool configureNativeLibrary = true)
    {
        LlamaNative.EnsureLoaded(gpu: true, configureNativeLibrary);
        var devices = LlamaNative.Devices();
        return ComputeDevices(devices, FromSystem(devices), OnAppleSilicon);
    }

    internal static IReadOnlyList<ComputeDevice> ComputeDevices(
        IReadOnlyList<LlamaDevice> devices, IReadOnlyList<GpuAdapter> system, bool appleSilicon = false) =>
        ComputePlacements.Merge(
            [.. List(devices, system, appleSilicon).Select(gpu => new ComputeDevice(gpu.Adapter, [Backend(devices[gpu.Index].Name)]))]);

    /// <summary>The name of a device is that of its backend and a number (<c>Vulkan0</c>, <c>CUDA1</c>, <c>MTL0</c>).</summary>
    private static string Backend(string deviceName)
    {
        var name = deviceName.TrimEnd('0', '1', '2', '3', '4', '5', '6', '7', '8', '9').ToLowerInvariant();
        return name == "mtl" ? ComputeBackends.Metal : name;
    }

    /// <summary>
    /// The graphics processors of this machine as the operating system knows them, discrete ones first. No native library is loaded, so it can be
    /// called before <see cref="LlamaCppNativeLibrary.UseFolders"/> and without any backend. A card has the same <see cref="GpuAdapter.Id"/> as in
    /// <see cref="List(bool)"/>, so a stored choice can be shown or carried over at once. Whether llama.cpp can use a card, only
    /// <see cref="List(bool)"/> says.
    /// </summary>
    /// <remarks>
    /// Windows: everything <see cref="List(bool)"/> knows. Linux: from <c>/sys/bus/pci</c>, without the name (it is the vendor and device
    /// number, for example <c>10de:2c59</c>) and the memory; <see cref="GpuAdapter.Kind"/> only where the numbers say it. macOS: always empty.
    /// </remarks>
    public static IReadOnlyList<GpuAdapter> ListInstalled() => [.. GpuChoice.BestFirst(
        (OperatingSystem.IsWindows() ? DxgiAdapters.List() : OperatingSystem.IsLinux() ? FromPciBus(PciDevices) : []).Select(gpu => gpu.Adapter))];

    /// <summary>
    /// The card for something that takes this much memory, for example a model the application runs itself: the first one that holds it, discrete
    /// ones first and integrated ones last, so that a discrete card is taken before an integrated one that reports more memory. What a card holds
    /// is <see cref="ChatMemoryRules.MemoryOf"/>: an integrated one has its own part and its part of the computer's memory together. Null: none
    /// holds it, or the backend of the application has no graphics processors.
    /// <para>
    /// It looks at all the memory of a card, not at what is free, so that every part of an application gets the same card, also while a model is
    /// loaded on it: compare <see cref="LlamaCppGpuChoice.FreeMemoryBytes"/> yourself. It loads the native library as <see cref="List(bool)"/>
    /// does.
    /// </para>
    /// </summary>
    /// <param name="estimatedBytes">What is needed on the card, more than 0, for example <c>ChatModelMemory.TotalBytes</c>.</param>
    /// <param name="guard">Cards it remembers as failed are passed over; null: none.</param>
    /// <param name="configureNativeLibrary">As <see cref="LlamaCppModelOptions.ConfigureNativeLibrary"/>.</param>
    /// <exception cref="ChatFailureException"><see cref="EngineMessageCodes.ChatRuntimeMissing"/>.</exception>
    public static LlamaCppGpuChoice? Choose(long estimatedBytes, LlamaCppGpuGuard? guard = null, bool configureNativeLibrary = true)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(estimatedBytes);
        LlamaNative.EnsureLoaded(gpu: true, configureNativeLibrary);
        var devices = LlamaNative.Devices();
        return Choose(estimatedBytes, devices, FromSystem(devices), OnAppleSilicon, guard);
    }

    internal static LlamaCppGpuChoice? Choose(
        long estimatedBytes, IReadOnlyList<LlamaDevice> devices, IReadOnlyList<GpuAdapter> system, bool appleSilicon = false,
        LlamaCppGpuGuard? guard = null)
    {
        var found = List(devices, system, appleSilicon);
        var taken = GpuChoice.BestFirst(found.Select(gpu => gpu.Adapter))
            .FirstOrDefault(gpu => ChatMemoryRules.MemoryOf(gpu) >= estimatedBytes && guard?.IsAborted(gpu.Id) != true);
        return taken is null ? null
            : new LlamaCppGpuChoice(
                taken, devices[found.First(gpu => gpu.Adapter.Id == taken.Id).Index].Name,
                taken.FreeMemoryBytes is { } free ? UsableFreeMemory(taken, free) : null);
    }

    /// <summary>
    /// What a graphics processor reports as free, kept within what is free of the computer's own memory now when the card is integrated: it has
    /// no memory of its own and a driver that reports its whole shared memory as free does not know what the rest of the computer is using.
    /// </summary>
    internal static long UsableFreeMemory(GpuAdapter gpu, long reported) =>
        gpu.Kind == GpuKind.Integrated && SystemMemory.FreeBytes() is { } systemFree ? Math.Min(reported, systemFree) : reported;

    /// <summary>
    /// The name llama.cpp and LLamaSharp give the device of a card now (<c>Vulkan0</c>), for work the application runs itself; null: the card is
    /// not there, or the backend cannot use it. It stands for the current place: never store it. It loads the native library as
    /// <see cref="List(bool)"/> does.
    /// </summary>
    /// <param name="gpuId">The <see cref="GpuAdapter.Id"/>.</param>
    /// <param name="configureNativeLibrary">As <see cref="LlamaCppModelOptions.ConfigureNativeLibrary"/>.</param>
    /// <exception cref="ChatFailureException"><see cref="EngineMessageCodes.ChatRuntimeMissing"/>.</exception>
    public static string? DeviceName(string gpuId, bool configureNativeLibrary = true)
    {
        ArgumentNullException.ThrowIfNull(gpuId);
        LlamaNative.EnsureLoaded(gpu: true, configureNativeLibrary);
        var devices = LlamaNative.Devices();
        return DeviceName(devices, FromSystem(devices), gpuId);
    }

    internal static string? DeviceName(IReadOnlyList<LlamaDevice> devices, IReadOnlyList<GpuAdapter> system, string id) =>
        List(devices, system).FirstOrDefault(gpu => gpu.Adapter.Id == id) is { } found ? devices[found.Index].Name : null;

    /// <param name="devices">All devices of llama.cpp.</param>
    /// <param name="system">The adapters the operating system knows; llama.cpp does not report the vendor and the model of a card.</param>
    /// <param name="appleSilicon">The devices are those of a computer with a chip of Apple. It changes the kind and the memory, never the id.</param>
    internal static IReadOnlyList<DetectedGpu> List(
        IReadOnlyList<LlamaDevice> devices, IReadOnlyList<GpuAdapter> system, bool appleSilicon = false)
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
            gpu.Index)).Select(gpu => gpu with { Adapter = WithMemory(gpu.Adapter, devices[gpu.Index], appleSilicon) }));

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
    private static GpuAdapter WithMemory(GpuAdapter adapter, LlamaDevice device, bool appleSilicon)
    {
        // Metal calls every device a GPU; those of Apple's own chips share the memory of the computer.
        var integrated = device.Kind == LlamaDeviceKind.IntegratedGpu || adapter.Kind == GpuKind.Integrated || appleSilicon;
        adapter = adapter with { FreeMemoryBytes = device.FreeMemoryBytes > 0 ? device.FreeMemoryBytes : null };
        return integrated
            ? adapter with { Kind = GpuKind.Integrated, SharedMemoryBytes = adapter.SharedMemoryBytes > 0 ? adapter.SharedMemoryBytes : device.MemoryBytes }
            : adapter with { Kind = GpuKind.Discrete, MemoryBytes = device.MemoryBytes };
    }

    private static IReadOnlyList<GpuAdapter> FromSystem(IReadOnlyList<LlamaDevice> devices) => OperatingSystem.IsWindows()
        ? [.. DxgiAdapters.List().Select(gpu => gpu.Adapter)]
        : [.. devices.Select(device => GpuIdentity.PciAddress(device.PciAddress)).OfType<string>()
            .Select(address => FromSysfs(PciDevices, address)).OfType<GpuAdapter>()];

    /// <summary>The display controllers (PCI class 03) below the folder, in the order of their addresses.</summary>
    internal static IReadOnlyList<DetectedGpu> FromPciBus(string devices)
    {
        try
        {
            return GpuIdentity.WithIds(Directory.EnumerateFileSystemEntries(devices)
                .Select(entry => GpuIdentity.PciAddress(Path.GetFileName(entry))).OfType<string>().Order(StringComparer.Ordinal)
                .Where(address => ReadNumber(Path.Combine(devices, address, "class")) >> 16 == 3)
                .Select(address => FromSysfs(devices, address)).OfType<GpuAdapter>()
                .Select((adapter, index) => new DetectedGpu(
                    adapter with { Name = string.Create(CultureInfo.InvariantCulture, $"{adapter.VendorId:x4}:{adapter.DeviceId:x4}") }, index)));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // A container without /sys, for example.
            return [];
        }
    }

    /// <summary>Linux describes every PCI device in a folder with its address as name. The address was checked by <see cref="GpuIdentity.PciAddress"/>.</summary>
    private static GpuAdapter? FromSysfs(string devices, string address)
    {
        var folder = Path.Combine(devices, address);
        return Read("vendor") is var vendor and not 0 && Read("device") is var device and not 0
            ? new GpuAdapter("", "")
            {
                VendorId = vendor, DeviceId = device, SubsystemId = (Read("subsystem_device") << 16) | Read("subsystem_vendor"), PciAddress = address,
                // NVIDIA makes no integrated ones with a PCI address; Intel's has this one on every computer. For others the numbers do not say it.
                Kind = vendor == 0x10DE ? GpuKind.Discrete : vendor == 0x8086 && address == "0000:00:02.0" ? GpuKind.Integrated : GpuKind.Unknown,
            }
            : null;

        uint Read(string file) => ReadNumber(Path.Combine(folder, file));
    }

    private static uint ReadNumber(string file)
    {
        try
        {
            var text = File.ReadAllText(file).AsSpan().Trim();
            return text.StartsWith("0x") && uint.TryParse(text[2..], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var value) ? value : 0;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }
}
