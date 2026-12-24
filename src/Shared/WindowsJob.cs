// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace ContextIndex.Engine;

/// <summary>
/// A job object for one helper process, compiled into the packages that start one: Windows shows no error window when it crashes and ends it,
/// and what it has started, together with the app. With a limit, Windows also refuses it more memory and lets it start no other process.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class WindowsJob : IDisposable
{
    private const int ExtendedLimitInformation = 9;
    private const uint ActiveProcess = 0x8;
    private const uint ProcessMemory = 0x100;
    private const uint DieOnUnhandledException = 0x400;
    private const uint KillOnClose = 0x2000;

    private readonly SafeFileHandle _handle;

    private WindowsJob(SafeFileHandle handle) => _handle = handle;

    /// <summary>Null when Windows refuses it; the other limits still hold.</summary>
    /// <param name="maxMemoryBytes">The memory of the process, which may then start no other one; null: neither limit.</param>
    public static WindowsJob? TryCreate(long? maxMemoryBytes)
    {
        var handle = CreateJobObjectW(0, 0);
        var limits = new ExtendedLimits
        {
            LimitFlags = DieOnUnhandledException | KillOnClose | (maxMemoryBytes is null ? 0 : ActiveProcess | ProcessMemory),
            ActiveProcessLimit = maxMemoryBytes is null ? 0 : 1u,
            ProcessMemoryLimit = (nuint)(maxMemoryBytes ?? 0),
        };
        if (!handle.IsInvalid && SetInformationJobObject(handle, ExtendedLimitInformation, in limits, Marshal.SizeOf<ExtendedLimits>()))
        {
            return new WindowsJob(handle);
        }
        handle.Dispose();
        return null;
    }

    /// <summary>The helper gets its work only after this call, so nothing of the work runs outside the job.</summary>
    public void Add(Process process) => AssignProcessToJobObject(_handle, process.SafeHandle);

    public void Dispose() => _handle.Dispose();

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern SafeFileHandle CreateJobObjectW(nint attributes, nint name);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetInformationJobObject(SafeFileHandle job, int informationClass, in ExtendedLimits information, int length);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AssignProcessToJobObject(SafeFileHandle job, SafeProcessHandle process);

    /// <summary>JOBOBJECT_EXTENDED_LIMIT_INFORMATION.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct ExtendedLimits
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public nuint MinimumWorkingSetSize;
        public nuint MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public nuint Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
        public nuint ProcessMemoryLimit;
        public nuint JobMemoryLimit;
        public nuint PeakProcessMemoryUsed;
        public nuint PeakJobMemoryUsed;
    }
}
