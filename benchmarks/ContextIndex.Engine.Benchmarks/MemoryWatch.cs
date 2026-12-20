// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace ContextIndex.Engine.Benchmarks;

/// <summary>
/// The largest memory while something runs: the peak working set of this process (the system counts it, so nothing is missed) and, on
/// Windows, the largest peak of a child process (the PDF analyzer reads files in helper processes). Looking for children costs processor
/// time, so it is done only where there are any, four times a second; what a helper uses in its last quarter of a second can be missing.
/// </summary>
internal sealed class MemoryWatch : IDisposable
{
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _sampling;
    private long _children;

    public MemoryWatch(bool withChildren = false)
    {
        StartBytes = Environment.WorkingSet;
        _sampling = withChildren && OperatingSystem.IsWindows() ? Task.Run(SampleAsync) : Task.CompletedTask;
    }

    /// <summary>The working set before the measured work.</summary>
    public long StartBytes { get; }

    public long PeakChildrenBytes => Interlocked.Read(ref _children);

    /// <summary>Since the process started: every measurement runs in a process of its own.</summary>
    public static long PeakBytes
    {
        get
        {
            using var process = Process.GetCurrentProcess();
            return process.PeakWorkingSet64;
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        _sampling.Wait();
        _stop.Dispose();
    }

    private async Task SampleAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            foreach (var id in Children())
            {
                var child = OpenProcess(0x1000, false, id); // PROCESS_QUERY_LIMITED_INFORMATION
                if (child == 0)
                {
                    continue; // it ended meanwhile
                }
                var counters = new MemoryCounters { Size = (uint)Marshal.SizeOf<MemoryCounters>() };
                if (K32GetProcessMemoryInfo(child, ref counters, counters.Size))
                {
                    Interlocked.Exchange(ref _children, Math.Max(Interlocked.Read(ref _children), (long)counters.PeakWorkingSet));
                }
                CloseHandle(child);
            }
            await Task.Delay(250, CancellationToken.None);
        }
    }

    private static List<uint> Children()
    {
        var ids = new List<uint>();
        var snapshot = CreateToolhelp32Snapshot(2, 0);
        if (snapshot == -1)
        {
            return ids;
        }
        try
        {
            var entry = new ProcessEntry { Size = (uint)Marshal.SizeOf<ProcessEntry>() };
            for (var found = Process32FirstW(snapshot, ref entry); found; found = Process32NextW(snapshot, ref entry))
            {
                if (entry.ParentId == Environment.ProcessId)
                {
                    ids.Add(entry.Id);
                }
            }
        }
        finally
        {
            CloseHandle(snapshot);
        }
        return ids;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry
    {
        public uint Size, Usage, Id;
        public nint HeapId;
        public uint ModuleId, Threads, ParentId;
        public int BasePriority;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string Name;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryCounters
    {
        public uint Size, PageFaults;
        public nuint PeakWorkingSet, WorkingSet, PeakPagedPool, PagedPool, PeakNonPagedPool, NonPagedPool, PageFile, PeakPageFile;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool K32GetProcessMemoryInfo(nint process, ref MemoryCounters counters, uint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint CreateToolhelp32Snapshot(uint flags, uint processId);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32FirstW(nint snapshot, ref ProcessEntry entry);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32NextW(nint snapshot, ref ProcessEntry entry);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(nint handle);
}
