// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Buffers.Binary;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace ContextIndex.Engine.Models;

/// <summary>
/// The change journal of NTFS. Every change of a file writes a record into it, and the file keeps the number (USN) of its last one, which a
/// program cannot set as it can the times of the file. It is read through the file itself, which needs no administrator, unlike the journal.
/// </summary>
internal static class ChangeJournal
{
    private const uint GenericRead = 0x80000000;
    private const uint ShareAll = 7;
    private const uint ReadFileUsnData = 0x000900EB; // FSCTL_READ_FILE_USN_DATA

    /// <summary>
    /// The number of the last change of an open file. Null when nothing can be said: another system or file system, no journal, or no change
    /// since there is one.
    /// </summary>
    public static long? UsnOf(SafeFileHandle file)
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }
        try
        {
            // The installer opens files for asynchronous reading, and a control code on such a handle would need an OVERLAPPED of its own.
            using var own = ReOpenFile(file, GenericRead, ShareAll, 0);
            var fileSystem = new char[64];
            if (own.IsInvalid || !GetVolumeInformationByHandleW(own, null, 0, 0, 0, 0, fileSystem, fileSystem.Length)
                || !fileSystem.AsSpan().StartsWith("NTFS\0"))
            {
                return null;
            }
            // READ_FILE_USN_DATA: the lowest and the highest version of the record. A record holds a file name of at most 255 characters.
            byte[] versions = [2, 0, 3, 0];
            var record = new byte[1024];
            return DeviceIoControl(own, ReadFileUsnData, versions, versions.Length, record, record.Length, out var length, 0)
                ? UsnIn(record.AsSpan(0, length)) : null;
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException)
        {
            return null;
        }
    }

    /// <summary>The number in a USN_RECORD_V2 or USN_RECORD_V3; null when it is 0 (the file has no record) or the record is another one.</summary>
    internal static long? UsnIn(ReadOnlySpan<byte> record)
    {
        if (record.Length < 8)
        {
            return null;
        }
        // The length of the record (4 bytes), its version (2 and 2), and the ids of the file and of its folder: 8 bytes each, or 16.
        var at = BinaryPrimitives.ReadUInt16LittleEndian(record[4..]) switch { 2 => 24, 3 => 40, _ => int.MaxValue };
        return at <= record.Length - sizeof(long) && BinaryPrimitives.ReadInt64LittleEndian(record[at..]) is > 0 and var usn ? usn : null;
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern SafeFileHandle ReOpenFile(SafeFileHandle file, uint access, uint share, uint flags);

    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool GetVolumeInformationByHandleW(
        SafeFileHandle file, char[]? name, int nameSize, nint serialNumber, nint maximumComponentLength, nint flags, [Out] char[] fileSystem, int fileSystemSize);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool DeviceIoControl(
        SafeFileHandle file, uint code, byte[] input, int inputSize, [Out] byte[] output, int outputSize, out int returned, nint overlapped);
}
