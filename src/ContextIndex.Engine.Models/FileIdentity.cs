// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Buffers.Binary;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace ContextIndex.Engine.Models;

/// <summary>
/// What the operating system says an open file is: its volume and file id (Windows) or device and inode (Linux, macOS), its size, its time
/// of writing and its change time. A program can set the time of writing to any value; the change time of Linux and macOS follows every
/// write, rename and change of the times and cannot be set, and NTFS updates its own on the same events.
/// </summary>
internal static class FileIdentity
{
    /// <summary>The identity as text, or null when this system or file system does not tell it.</summary>
    public static string? Of(SafeFileHandle file)
    {
        try
        {
            return OperatingSystem.IsWindows() ? Windows(file)
                : OperatingSystem.IsLinux() ? Linux(file)
                : OperatingSystem.IsMacOS() ? MacOS(file)
                : null;
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException)
        {
            return null;
        }
    }

    /// <summary>The identity of the file at a path; null when it cannot be opened.</summary>
    public static string? Of(string path)
    {
        try
        {
            using var file = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return Of(file);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// The NTFS update sequence number of the file (its USN journal entry), which advances on every write even when a program resets the
    /// file's times together with its content; null off Windows, or when the volume keeps no USN journal for it (FAT32, exFAT, a network
    /// share, or a file system without one), in which case <see cref="Of(SafeFileHandle)"/> decides alone, as before this check existed.
    /// </summary>
    public static long? Usn(SafeFileHandle file)
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }
        try
        {
            // USN_RECORD_V2: the Usn field (an 8-byte integer) starts at offset 24. The filesystem always returns the whole record,
            // including the file name at the end, so the buffer must have room for the longest one (260 UTF-16 characters).
            var record = new byte[1024];
            return DeviceIoControl(file, FsctlReadFileUsnData, 0, 0, record, record.Length, out _, 0) ? Long(record, 24) : null;
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException)
        {
            return null;
        }
    }

    private static string? Windows(SafeFileHandle file)
    {
        // FILE_BASIC_INFO: four times of 8 bytes and the attributes. FILE_ID_INFO: the volume and an id of 16 bytes.
        var basic = new byte[40];
        var id = new byte[24];
        if (!GetFileInformationByHandleEx(file, 0, basic, basic.Length) || !GetFileInformationByHandleEx(file, 18, id, id.Length))
        {
            return null;
        }
        return Text(Convert.ToHexString(id), RandomAccess.GetLength(file), Long(basic, 16), Long(basic, 24));
    }

    private static string? Linux(SafeFileHandle file)
    {
        // struct statx has the same layout on every architecture. AT_EMPTY_PATH, STATX_BASIC_STATS.
        var stat = new byte[256];
        if (statx(file, [0], 0x1000, 0x7ff, stat) != 0)
        {
            return null;
        }
        return Text(
            $"{BinaryPrimitives.ReadUInt32LittleEndian(stat.AsSpan(136))}.{BinaryPrimitives.ReadUInt32LittleEndian(stat.AsSpan(140))}.{Long(stat, 32)}",
            Long(stat, 40),
            $"{Long(stat, 112)}.{BinaryPrimitives.ReadUInt32LittleEndian(stat.AsSpan(120))}",
            $"{Long(stat, 96)}.{BinaryPrimitives.ReadUInt32LittleEndian(stat.AsSpan(104))}");
    }

    private static string? MacOS(SafeFileHandle file)
    {
        // struct stat with 64-bit inodes; x64 has it under a name of its own.
        var stat = new byte[144];
        var result = RuntimeInformation.ProcessArchitecture == Architecture.X64 ? FStatInode64(file, stat) : fstat(file, stat);
        return result != 0 ? null : Text(
            $"{BinaryPrimitives.ReadUInt32LittleEndian(stat)}.{Long(stat, 8)}",
            Long(stat, 96),
            $"{Long(stat, 48)}.{Long(stat, 56)}",
            $"{Long(stat, 64)}.{Long(stat, 72)}");
    }

    private static long Long(byte[] bytes, int at) => BinaryPrimitives.ReadInt64LittleEndian(bytes.AsSpan(at));

    private static string Text(string id, long size, object written, object changed) =>
        FormattableString.Invariant($"{id}|{size}|{written}|{changed}");

    // FSCTL_READ_FILE_USN_DATA: CTL_CODE(FILE_DEVICE_FILE_SYSTEM, 58, METHOD_NEITHER, FILE_ANY_ACCESS).
    private const uint FsctlReadFileUsnData = 0x900EB;

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int informationClass, [Out] byte[] information, int size);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool DeviceIoControl(
        SafeFileHandle device, uint controlCode, nint inBuffer, int inBufferSize, [Out] byte[] outBuffer, int outBufferSize,
        out int bytesReturned, nint overlapped);

    [DllImport("libc")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static extern int statx(SafeFileHandle directory, byte[] path, int flags, uint mask, [Out] byte[] result);

    [DllImport("libc")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static extern int fstat(SafeFileHandle file, [Out] byte[] result);

    [DllImport("libc", EntryPoint = "fstat$INODE64")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static extern int FStatInode64(SafeFileHandle file, [Out] byte[] result);
}
