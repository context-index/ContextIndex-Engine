// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace ContextIndex.Engine.Files;

/// <summary>
/// Opens files that somebody else put into a folder. On Linux and macOS a folder can also hold named pipes, sockets and devices, or links to
/// them. Opening a named pipe waits for its writer, and a device may never end, so only regular files are opened.
/// </summary>
internal static class RegularFile
{
    // EINTR and ENXIO (a socket, or a device without hardware), the same numbers on Linux and macOS.
    private const int Interrupted = 4;
    private const int NoSuchDevice = 6;

    /// <summary>
    /// Opens a regular file for reading, following links. Null when it is something else or, on Linux and macOS, cannot be opened; then
    /// <paramref name="reason"/> says why. On Windows it fails like <see cref="File.OpenHandle"/>.
    /// </summary>
    public static SafeFileHandle? Open(string path, out IOException? reason)
    {
        reason = null;
        if (OperatingSystem.IsWindows())
        {
            return File.OpenHandle(
                path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, FileOptions.Asynchronous | FileOptions.SequentialScan);
        }
        var handle = OpenAny(path, out var error);
        if (handle?.Type == FileHandleType.RegularFile)
        {
            return handle;
        }
        handle?.Dispose();
        reason = new IOException(handle is null ? Marshal.GetPInvokeErrorMessage(error) : "Not a regular file.");
        return null;
    }

    /// <summary>
    /// False for a named pipe, a socket or a device. They report the length 0, so a file with a length is not opened here. An empty file
    /// that cannot be opened counts as a regular one: reading it reports the reason.
    /// </summary>
    public static bool IsRegular(FileInfo file)
    {
        if (OperatingSystem.IsWindows() || file.Length > 0)
        {
            return true;
        }
        using var handle = OpenAny(file.FullName, out var error);
        return handle is null ? error != NoSuchDevice : handle.Type == FileHandleType.RegularFile;
    }

    private static SafeFileHandle? OpenAny(string path, out int error)
    {
        // O_RDONLY, O_NONBLOCK and O_CLOEXEC. Not blocking changes nothing for a regular file.
        var flags = OperatingSystem.IsMacOS() ? 0x4 | 0x01000000 : 0x800 | 0x80000;
        int descriptor;
        do
        {
            descriptor = open(path, flags);
            error = descriptor < 0 ? Marshal.GetLastPInvokeError() : 0;
        }
        while (error == Interrupted);
        return descriptor < 0 ? null : new SafeFileHandle(descriptor, ownsHandle: true);
    }

    [DllImport("libc", SetLastError = true)]
    private static extern int open([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags);
}
