// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace ContextIndex.Engine.Hardware;

/// <summary>
/// Says for an adapter of Windows whether it is integrated. DXGI does not know it, and the size of its own memory does not tell: a computer can
/// set aside many gigabytes for an integrated one. DXCore is part of Windows 10 2004 and later; before, the kind is not known.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed unsafe partial class DxCoreAdapters : IDisposable
{
    // Places in the tables of functions of IUnknown, IDXCoreAdapterFactory and IDXCoreAdapter.
    private const int Release = 2;
    private const int GetAdapterByLuid = 4;
    private const int IsPropertySupported = 5;
    private const int GetProperty = 6;

    private const uint IsIntegrated = 12;

    private static readonly Guid Factory = new("78ee5945-c36e-4b13-a669-005dd11c0f06");
    private static readonly Guid Adapter = new("f0db4c7f-fe5a-42a2-bd62-f2a6cf6fc83e");

    private readonly IntPtr _factory;

    public DxCoreAdapters()
    {
        try
        {
            if (DXCoreCreateAdapterFactory(in Factory, out var factory) >= 0)
            {
                _factory = factory;
            }
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException)
        {
            // An older version of Windows.
        }
    }

    public GpuKind KindOf(long luid)
    {
        if (_factory == IntPtr.Zero)
        {
            return GpuKind.Unknown;
        }
        var iid = Adapter;
        IntPtr adapter;
        if (((delegate* unmanaged[Stdcall]<IntPtr, long*, Guid*, IntPtr*, int>)Function(_factory, GetAdapterByLuid))(_factory, &luid, &iid, &adapter) < 0)
        {
            return GpuKind.Unknown;
        }
        try
        {
            byte integrated = 0;
            return ((delegate* unmanaged[Stdcall]<IntPtr, uint, byte>)Function(adapter, IsPropertySupported))(adapter, IsIntegrated) == 0
                || ((delegate* unmanaged[Stdcall]<IntPtr, uint, nuint, void*, int>)Function(adapter, GetProperty))(
                    adapter, IsIntegrated, sizeof(byte), &integrated) < 0
                    ? GpuKind.Unknown
                    : integrated != 0 ? GpuKind.Integrated : GpuKind.Discrete;
        }
        finally
        {
            Free(adapter);
        }
    }

    public void Dispose()
    {
        if (_factory != IntPtr.Zero)
        {
            Free(_factory);
        }
    }

    private static IntPtr Function(IntPtr instance, int place) => (*(IntPtr**)instance)[place];

    private static void Free(IntPtr instance) => _ = ((delegate* unmanaged[Stdcall]<IntPtr, uint>)Function(instance, Release))(instance);

    [LibraryImport("dxcore.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int DXCoreCreateAdapterFactory(in Guid iid, out IntPtr factory);
}
