// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Runtime.InteropServices;
using System.Text;

namespace ContextIndex.Engine.Hardware;

/// <summary>
/// The graphics adapters the Vulkan loader of the system can enumerate: that they are listed here is itself the proof that Vulkan can use
/// them, driver and all. No <c>VkDevice</c>, window or queue is created, only a throwaway <c>VkInstance</c> to ask for them. The functions of
/// core Vulkan 1.0 used here are always exported by the loader itself, never behind <c>vkGetInstanceProcAddr</c>.
/// </summary>
internal static unsafe class VulkanAdapters
{
    private const int StructureTypeInstanceCreateInfo = 1;
    private const int Success = 0;
    private const uint DeviceTypeIntegrated = 1;
    private const uint DeviceTypeDiscrete = 2;
    private const uint MemoryHeapDeviceLocalBit = 1;
    private const int PropertiesBufferBytes = 1024;
    private const int DeviceNameBytes = 256;
    private const int MemoryHeapCount = 16;

    private delegate int CreateInstance(InstanceCreateInfo* createInfo, IntPtr allocator, IntPtr* instance);
    private delegate void DestroyInstance(IntPtr instance, IntPtr allocator);
    private delegate int EnumeratePhysicalDevices(IntPtr instance, uint* count, IntPtr* devices);
    private delegate void GetPhysicalDeviceProperties(IntPtr device, byte* properties);
    private delegate void GetPhysicalDeviceMemoryProperties(IntPtr device, byte* memoryProperties);

    /// <summary>The adapters with their ids; empty when there is no usable Vulkan loader, or it has none.</summary>
    public static IReadOnlyList<DetectedGpu> List() => GpuIdentity.WithIds(Read());

    private static List<DetectedGpu> Read()
    {
        var gpus = new List<DetectedGpu>();
        if (!TryLoad(out var library))
        {
            return gpus;
        }
        try
        {
            var createInstance = Get<CreateInstance>(library, "vkCreateInstance");
            var destroyInstance = Get<DestroyInstance>(library, "vkDestroyInstance");
            var enumerate = Get<EnumeratePhysicalDevices>(library, "vkEnumeratePhysicalDevices");
            var getProperties = Get<GetPhysicalDeviceProperties>(library, "vkGetPhysicalDeviceProperties");
            var getMemory = Get<GetPhysicalDeviceMemoryProperties>(library, "vkGetPhysicalDeviceMemoryProperties");
            var createInfo = new InstanceCreateInfo { SType = StructureTypeInstanceCreateInfo };
            IntPtr instance;
            if (createInstance(&createInfo, IntPtr.Zero, &instance) != Success)
            {
                return gpus;
            }
            try
            {
                uint count = 0;
                if (enumerate(instance, &count, null) != Success || count == 0)
                {
                    return gpus;
                }
                var devices = new IntPtr[count];
                fixed (IntPtr* devicePointer = devices)
                {
                    if (enumerate(instance, &count, devicePointer) != Success)
                    {
                        return gpus;
                    }
                }
                for (var index = 0; index < count; index++)
                {
                    if (Describe(devices[index], getProperties, getMemory) is { } gpu)
                    {
                        gpus.Add(new DetectedGpu(gpu, index));
                    }
                }
            }
            finally
            {
                destroyInstance(instance, IntPtr.Zero);
            }
        }
        finally
        {
            NativeLibrary.Free(library);
        }
        return gpus;
    }

    private static bool TryLoad(out IntPtr library)
    {
        string[] names = OperatingSystem.IsWindows() ? ["vulkan-1.dll"] : ["libvulkan.so.1", "libvulkan.so"];
        foreach (var name in names)
        {
            if (NativeLibrary.TryLoad(name, out library))
            {
                return true;
            }
        }
        library = IntPtr.Zero;
        return false;
    }

    private static T Get<T>(IntPtr library, string name) where T : Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(library, name));

    private static GpuAdapter? Describe(IntPtr device, GetPhysicalDeviceProperties getProperties, GetPhysicalDeviceMemoryProperties getMemory)
    {
        var properties = stackalloc byte[PropertiesBufferBytes];
        getProperties(device, properties);
        var header = (PropertiesHeader*)properties;
        if (header->DeviceType != DeviceTypeIntegrated && header->DeviceType != DeviceTypeDiscrete)
        {
            // A software rasterizer or a virtual GPU of a hypervisor: not a card to run models on.
            return null;
        }
        var nameBytes = new ReadOnlySpan<byte>(header->DeviceName, DeviceNameBytes);
        var nameEnd = nameBytes.IndexOf((byte)0);
        var name = Encoding.UTF8.GetString(nameEnd < 0 ? nameBytes : nameBytes[..nameEnd]);
        var memory = MemoryOf(device, getMemory);
        return new GpuAdapter("", name)
        {
            VendorId = header->VendorId,
            DeviceId = header->DeviceId,
            Kind = header->DeviceType == DeviceTypeDiscrete ? GpuKind.Discrete : GpuKind.Integrated,
            MemoryBytes = header->DeviceType == DeviceTypeDiscrete ? memory : 0,
            SharedMemoryBytes = header->DeviceType == DeviceTypeIntegrated ? memory : 0,
        };
    }

    /// <summary>The memory of the heaps marked device-local: the adapter's own memory, not what it may borrow from the computer.</summary>
    private static long MemoryOf(IntPtr device, GetPhysicalDeviceMemoryProperties getMemory)
    {
        var buffer = stackalloc byte[sizeof(MemoryPropertiesHeader)];
        getMemory(device, buffer);
        var header = (MemoryPropertiesHeader*)buffer;
        var total = 0L;
        for (var heap = 0; heap < header->HeapCount && heap < MemoryHeapCount; heap++)
        {
            var size = *(ulong*)(header->Heaps + heap * 16);
            var flags = *(uint*)(header->Heaps + heap * 16 + 8);
            total += (flags & MemoryHeapDeviceLocalBit) != 0 ? (long)size : 0;
        }
        return total;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct InstanceCreateInfo
    {
        public int SType;
        public IntPtr PNext;
        public uint Flags;
        public IntPtr PApplicationInfo;
        public uint EnabledLayerCount;
        public IntPtr PpEnabledLayerNames;
        public uint EnabledExtensionCount;
        public IntPtr PpEnabledExtensionNames;
    }

    // The prefix of VkPhysicalDeviceProperties up to and including deviceName; the limits and sparseProperties after it are never read, but
    // the native call still needs a buffer at least as large as the real struct (PropertiesBufferBytes, well above it).
    [StructLayout(LayoutKind.Sequential)]
    private struct PropertiesHeader
    {
        public uint ApiVersion;
        public uint DriverVersion;
        public uint VendorId;
        public uint DeviceId;
        public uint DeviceType;
        public fixed byte DeviceName[DeviceNameBytes];
    }

    // The prefix of VkPhysicalDeviceMemoryProperties: the heap count and the heaps (size, flags), each padded to 16 bytes so the next heap's
    // size stays 8-byte aligned. The 32 memory types before it are never read, but must still be sized correctly to reach the heap count.
    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryPropertiesHeader
    {
        public uint TypeCount;
        public fixed byte TypesPadding[32 * 8];
        public uint HeapCount;
        public fixed byte Heaps[MemoryHeapCount * 16];
    }
}
