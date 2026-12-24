// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace ContextIndex.Engine.Hardware;

/// <summary>
/// The graphics adapters of Windows in the order of DXGI, which is the order DirectML counts devices in. No Direct3D device is created.
/// </summary>
internal static unsafe partial class DxgiAdapters
{
    // Places in the tables of functions of IUnknown, IDXGIAdapter, IDXGIAdapter1 and IDXGIFactory1.
    private const int Release = 2;
    private const int CheckInterfaceSupport = 9;
    private const int GetDesc1 = 10;
    private const int EnumAdapters1 = 12;

    private const uint SoftwareAdapter = 2;
    private const int AdapterAddress = 6;

    private static readonly Guid Factory1 = new("770aae78-f26f-4dba-a829-253c83d1b387");
    private static readonly Guid Device = new("54ec77fa-1377-44e6-8c32-88fd5f44c84c");

    /// <summary>The adapters with their ids, without software adapters, but with their places in the whole list. Empty when there is no DXGI.</summary>
    public static IReadOnlyList<DetectedGpu> List() => OperatingSystem.IsWindows() ? GpuIdentity.WithIds(Read()) : [];

    [SupportedOSPlatform("windows")]
    private static List<DetectedGpu> Read()
    {
        var gpus = new List<DetectedGpu>();
        using var kinds = new DxCoreAdapters();
        try
        {
            if (CreateDXGIFactory1(in Factory1, out var factory) < 0)
            {
                return gpus;
            }
            try
            {
                var next = (delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)Function(factory, EnumAdapters1);
                IntPtr adapter;
                for (var index = 0; next(factory, (uint)index, &adapter) >= 0; index++)
                {
                    try
                    {
                        if (Describe(adapter) is { } gpu)
                        {
                            gpus.Add(new DetectedGpu(gpu with { Kind = kinds.KindOf(gpu.AdapterLuid ?? 0) }, index));
                        }
                    }
                    finally
                    {
                        Free(adapter);
                    }
                }
            }
            finally
            {
                Free(factory);
            }
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException)
        {
            // An edition of Windows without graphics.
        }
        return gpus;
    }

    [SupportedOSPlatform("windows")]
    private static GpuAdapter? Describe(IntPtr adapter)
    {
        Description description;
        if (((delegate* unmanaged[Stdcall]<IntPtr, Description*, int>)Function(adapter, GetDesc1))(adapter, &description) < 0
            || (description.Flags & SoftwareAdapter) != 0)
        {
            return null;
        }
        var name = new ReadOnlySpan<char>(description.Name, 128);
        var end = name.IndexOf('\0');
        var iid = Device;
        long driver;
        var hasDriver = ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, long*, int>)Function(adapter, CheckInterfaceSupport))(adapter, &iid, &driver) >= 0;
        return new GpuAdapter("", (end < 0 ? name : name[..end]).Trim().ToString())
        {
            VendorId = description.VendorId,
            DeviceId = description.DeviceId,
            SubsystemId = description.SubsystemId,
            PciAddress = PciAddress(description.LuidLow, description.LuidHigh),
            DriverVersion = hasDriver
                ? string.Create(CultureInfo.InvariantCulture, $"{(ushort)(driver >> 48)}.{(ushort)(driver >> 32)}.{(ushort)(driver >> 16)}.{(ushort)driver}")
                : null,
            MemoryBytes = (long)description.DedicatedVideoMemory,
            SharedMemoryBytes = (long)description.SharedSystemMemory,
            AdapterLuid = ((long)description.LuidHigh << 32) | description.LuidLow,
        };
    }

    /// <summary>DXGI does not know the address; the graphics kernel does. The LUID leads to it. It changes with every restart and is no part of an id.</summary>
    [SupportedOSPlatform("windows")]
    private static string? PciAddress(uint luidLow, int luidHigh)
    {
        var open = new OpenAdapter { LuidLow = luidLow, LuidHigh = luidHigh };
        if (D3DKMTOpenAdapterFromLuid(ref open) != 0)
        {
            return null;
        }
        try
        {
            var address = stackalloc uint[3];
            var query = new QueryAdapter { Adapter = open.Adapter, Type = AdapterAddress, Data = (IntPtr)address, Size = 3 * sizeof(uint) };
            return D3DKMTQueryAdapterInfo(ref query) != 0
                ? null
                : GpuIdentity.PciAddress(string.Create(CultureInfo.InvariantCulture, $"0:{address[0]:x}:{address[1]:x}.{address[2]:x}"));
        }
        finally
        {
            _ = D3DKMTCloseAdapter(ref open.Adapter);
        }
    }

    private static IntPtr Function(IntPtr instance, int place) => (*(IntPtr**)instance)[place];

    private static void Free(IntPtr instance) => _ = ((delegate* unmanaged[Stdcall]<IntPtr, uint>)Function(instance, Release))(instance);

    [LibraryImport("dxgi.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int CreateDXGIFactory1(in Guid iid, out IntPtr factory);

    [LibraryImport("gdi32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int D3DKMTOpenAdapterFromLuid(ref OpenAdapter open);

    [LibraryImport("gdi32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int D3DKMTQueryAdapterInfo(ref QueryAdapter query);

    [LibraryImport("gdi32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int D3DKMTCloseAdapter(ref uint adapter);

    /// <summary>DXGI_ADAPTER_DESC1.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct Description
    {
        public fixed char Name[128];
        public uint VendorId;
        public uint DeviceId;
        public uint SubsystemId;
        public uint Revision;
        public nuint DedicatedVideoMemory;
        public nuint DedicatedSystemMemory;
        public nuint SharedSystemMemory;
        public uint LuidLow;
        public int LuidHigh;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct OpenAdapter
    {
        public uint LuidLow;
        public int LuidHigh;
        public uint Adapter;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct QueryAdapter
    {
        public uint Adapter;
        public int Type;
        public IntPtr Data;
        public uint Size;
    }
}
