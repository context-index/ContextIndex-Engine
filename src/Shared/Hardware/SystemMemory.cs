// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace ContextIndex.Engine.Hardware;

/// <summary>
/// The memory of the computer that is free right now. An integrated graphics processor has no memory of its own: it shares this, so a card
/// that reports much free memory of its own can still starve the computer if its estimate is not kept within what is free here too.
/// </summary>
internal static partial class SystemMemory
{
    /// <summary>For tests, instead of asking the operating system; null, the default: ask it. Backed by an <see cref="AsyncLocal{T}"/>, not a
    /// plain field, so that a test that sets this is never seen by another test's call chain running at the same time (xUnit runs test
    /// classes in parallel by default): each async call chain gets its own copy, and a child chain's change never reaches its parent or a
    /// sibling.</summary>
    private static readonly AsyncLocal<long?> OverrideValue = new();

    internal static long? Override { private get => OverrideValue.Value; set => OverrideValue.Value = value; }

    /// <summary>What is free of the memory of the computer now, in bytes; null: not known, or another operating system.</summary>
    public static long? FreeBytes() => Override ??
        (OperatingSystem.IsWindows() ? FreeOnWindows() : OperatingSystem.IsLinux() ? FreeOnLinux() : OperatingSystem.IsMacOS() ? FreeOnMac() : null);

    [SupportedOSPlatform("windows")]
    private static long? FreeOnWindows()
    {
        var status = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        return GlobalMemoryStatusEx(ref status) ? (long)status.AvailPhys : null;
    }

    /// <summary><c>MemAvailable</c>, the kernel's own estimate of what a new process could use without swapping: more than the memory that is
    /// simply unused, because it also counts what is cached and can be freed at once. Linux has reported it since 3.14 (2014).</summary>
    private static long? FreeOnLinux()
    {
        try
        {
            foreach (var line in File.ReadLines("/proc/meminfo"))
            {
                if (!line.StartsWith("MemAvailable:", StringComparison.Ordinal))
                {
                    continue;
                }
                var rest = line.AsSpan("MemAvailable:".Length..).Trim();
                var end = rest.IndexOf(' ');
                if ((end < 0 ? rest : rest[..end]) is var number && long.TryParse(number, out var kib))
                {
                    return kib * 1024;
                }
                return null;
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Not known.
        }
        return null;
    }

    [SupportedOSPlatform("macos")]
    private static unsafe long? FreeOnMac()
    {
        var info = default(VmStatistics64);
        var count = (uint)(sizeof(VmStatistics64) / sizeof(uint));
        if (host_statistics64(mach_host_self(), HostVmInfo64, (IntPtr)(&info), ref count) != 0)
        {
            return null;
        }
        var pageSize = sysconf(ScPageSize);
        return pageSize > 0 ? (long)info.FreeCount * pageSize : null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhys;
        public ulong AvailPhys;
        public ulong TotalPageFile;
        public ulong AvailPageFile;
        public ulong TotalVirtual;
        public ulong AvailVirtual;
        public ulong AvailExtendedVirtual;
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);

    // mach/vm_statistics.h: the layout every macOS version keeps, so that host_statistics64 can be asked for exactly this many integers.
    [StructLayout(LayoutKind.Sequential)]
    private struct VmStatistics64
    {
        public uint FreeCount;
        public uint ActiveCount;
        public uint InactiveCount;
        public uint WireCount;
        public ulong ZeroFillCount;
        public ulong Reactivations;
        public ulong Pageins;
        public ulong Pageouts;
        public ulong Faults;
        public ulong CowFaults;
        public ulong Lookups;
        public ulong Hits;
        public ulong Purges;
        public uint PurgeableCount;
        public uint SpeculativeCount;
        public ulong Decompressions;
        public ulong Compressions;
        public ulong Swapins;
        public ulong Swapouts;
        public uint CompressorPageCount;
        public uint ThrottledCount;
        public uint ExternalPageCount;
        public uint InternalPageCount;
        public ulong TotalUncompressedPagesInCompressor;
    }

    // HOST_VM_INFO64 of mach/host_info.h; _SC_PAGESIZE of unistd.h. Both are fixed numbers of the system's own headers, not of one release.
    private const int HostVmInfo64 = 4;
    private const int ScPageSize = 29;

    [LibraryImport("libSystem.dylib")]
    private static partial IntPtr mach_host_self();

    [LibraryImport("libSystem.dylib")]
    private static partial int host_statistics64(IntPtr host, int flavor, IntPtr info, ref uint count);

    [LibraryImport("libSystem.dylib")]
    private static partial nint sysconf(int name);
}
