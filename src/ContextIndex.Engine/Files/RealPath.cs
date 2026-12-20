// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace ContextIndex.Engine.Files;

/// <summary>What a file system entry with a reparse point (Windows) or a symbolic link is.</summary>
internal enum LinkKind
{
    None,
    Symbolic,
    Junction,

    /// <summary>A file or folder of a cloud drive: not a link.</summary>
    Cloud,

    /// <summary>A reparse point of another kind; never entered or read.</summary>
    Other,
}

/// <summary>
/// The real location of files and folders, with every link resolved, as the operating system reports it. Comparing it after opening a file
/// shows whether the opened file is the one that was meant, even when a link was put in its way in between.
/// </summary>
internal static class RealPath
{
    private const FileAttributes RecallOnOpen = (FileAttributes)0x00040000;
    private const FileAttributes RecallOnDataAccess = (FileAttributes)0x00400000;

    private static StringComparison Comparison =>
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    /// <summary>The real path of an existing file or folder, or null. Does not read (or download) its content.</summary>
    public static string? Of(string path)
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                using var handle = Windows.Open(path, followLinks: true);
                return handle.IsInvalid ? null : Windows.FinalPath(handle);
            }
            return OperatingSystem.IsMacOS() ? Mac.FinalPath(path) : Resolve(path);
        }
        catch (Exception ex) when (IsPathFailure(ex))
        {
            return null;
        }
    }

    /// <summary>The real path of an open file, or null where the system cannot tell.</summary>
    public static string? Of(SafeFileHandle handle)
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                return Windows.FinalPath(handle);
            }
            if (OperatingSystem.IsMacOS())
            {
                return Mac.FinalPath(handle);
            }
            return OperatingSystem.IsLinux()
                ? new FileInfo("/proc/self/fd/" + handle.DangerousGetHandle().ToInt64().ToString(CultureInfo.InvariantCulture)).LinkTarget
                : null;
        }
        catch (Exception ex) when (IsPathFailure(ex))
        {
            return null;
        }
    }

    /// <summary>Compares two real paths the way the file systems of this platform usually compare names.</summary>
    public static bool AreSame(string first, string second) => string.Equals(Comparable(first), Comparable(second), Comparison);

    public static bool IsSameOrInside(string path, string folder)
    {
        path = Comparable(path);
        folder = Comparable(folder);
        return string.Equals(path, folder, Comparison)
            || path.StartsWith(Path.EndsInDirectorySeparator(folder) ? folder : folder + Path.DirectorySeparatorChar, Comparison);
    }

    /// <summary>The kind of an entry with <see cref="FileAttributes.ReparsePoint"/>.</summary>
    public static LinkKind KindOf(string path, FileAttributes attributes)
    {
        if (!attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            return LinkKind.None;
        }
        return OperatingSystem.IsWindows() ? KindOfTag(Windows.ReparseTag(path)) : LinkKind.Symbolic;
    }

    public static LinkKind KindOfTag(uint? tag) => tag switch
    {
        0xA000000C => LinkKind.Symbolic,
        0xA0000003 => LinkKind.Junction,
        // IO_REPARSE_TAG_CLOUD and IO_REPARSE_TAG_CLOUD_1 to _F.
        { } value when (value & 0xFFFF0FFF) == 0x9000001A => LinkKind.Cloud,
        _ => LinkKind.Other,
    };

    /// <summary>True when the content of the file is not on the disk (files on demand, offline files).</summary>
    public static bool IsPlaceholder(FileAttributes attributes) =>
        (attributes & (RecallOnOpen | RecallOnDataAccess | FileAttributes.Offline)) != 0;

    public static bool IsPathFailure(Exception exception) =>
        exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException;

    private static string Comparable(string path)
    {
        path = Path.TrimEndingDirectorySeparator(path);
        // macOS reports names in either Unicode form.
        return OperatingSystem.IsMacOS() ? path.Normalize(NormalizationForm.FormC) : path;
    }

    /// <summary>Resolves the links of a path one by one (Linux and other Unix systems).</summary>
    private static string? Resolve(string path)
    {
        var current = Path.GetFullPath(path);
        for (var links = 0; links <= 40; links++)
        {
            var parts = current.Split('/', StringSplitOptions.RemoveEmptyEntries);
            var built = "/";
            var changed = false;
            for (var i = 0; i < parts.Length && !changed; i++)
            {
                built = Path.Combine(built, parts[i]);
                if (new FileInfo(built).LinkTarget is { } target)
                {
                    current = Path.GetFullPath(
                        Path.Combine([Path.GetDirectoryName(built) ?? "/", target, .. parts[(i + 1)..]]));
                    changed = true;
                }
            }
            if (!changed)
            {
                return File.Exists(current) || Directory.Exists(current) ? current : null;
            }
        }
        return null;
    }

    [SupportedOSPlatform("windows")]
    private static class Windows
    {
        private const uint ReadAttributes = 0x80;
        private const uint ShareAll = 0x7;
        private const uint OpenExisting = 3;
        private const uint BackupSemantics = 0x02000000;
        private const uint OpenReparsePoint = 0x00200000;
        private const int FileAttributeTagInfo = 9;

        private const int MaxShortPath = 248;

        public static SafeFileHandle Open(string path, bool followLinks) => CreateFile(
            Extended(path), ReadAttributes, ShareAll, 0, OpenExisting, followLinks ? BackupSemantics : BackupSemantics | OpenReparsePoint, 0);

        /// <summary>Windows accepts long paths only with the prefix <c>\\?\</c>.</summary>
        private static string Extended(string path)
        {
            if (path.Length < MaxShortPath || path.StartsWith(@"\\?\", StringComparison.Ordinal))
            {
                return path;
            }
            path = Path.GetFullPath(path);
            return path.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + path[2..] : @"\\?\" + path;
        }

        public static uint? ReparseTag(string path)
        {
            using var handle = Open(path, followLinks: false);
            return !handle.IsInvalid && GetFileInformationByHandleEx(handle, FileAttributeTagInfo, out var info, Marshal.SizeOf<AttributeTag>())
                ? info.Tag
                : null;
        }

        public static string? FinalPath(SafeFileHandle handle)
        {
            var buffer = new char[1024];
            var length = GetFinalPathNameByHandle(handle, buffer, buffer.Length, 0);
            if (length > buffer.Length)
            {
                buffer = new char[length];
                length = GetFinalPathNameByHandle(handle, buffer, buffer.Length, 0);
            }
            if (length <= 0 || length > buffer.Length)
            {
                return null;
            }
            var path = new string(buffer, 0, length);
            if (path.StartsWith(@"\\?\UNC\", StringComparison.Ordinal))
            {
                return @"\\" + path[8..];
            }
            return path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path[4..] : path;
        }

        [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern SafeFileHandle CreateFile(
            string name, uint access, uint share, nint security, uint creation, uint flags, nint template);

        [DllImport("kernel32.dll", EntryPoint = "GetFinalPathNameByHandleW", CharSet = CharSet.Unicode, SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern int GetFinalPathNameByHandle(SafeFileHandle file, [Out] char[] path, int length, uint flags);

        [DllImport("kernel32.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int infoClass, out AttributeTag info, int size);

        [StructLayout(LayoutKind.Sequential)]
        private struct AttributeTag
        {
            public uint Attributes;
            public uint Tag;
        }
    }

    /// <summary><c>fcntl(fd, F_GETPATH, buffer)</c>: the path an open descriptor refers to.</summary>
    [SupportedOSPlatform("macos")]
    private static class Mac
    {
        private const string LibSystem = "/usr/lib/libSystem.dylib";
        private const int GetPath = 50;
        private const int MaxPathLength = 1024;
        private const int ReadOnlyCloseOnExec = 0x01000000;

        public static string? FinalPath(string path)
        {
            var descriptor = open(path, ReadOnlyCloseOnExec);
            if (descriptor < 0)
            {
                return null;
            }
            using var handle = new SafeFileHandle(descriptor, ownsHandle: true);
            return FinalPath(handle);
        }

        public static string? FinalPath(SafeFileHandle handle)
        {
            var buffer = new byte[MaxPathLength];
            // fcntl is variadic. On Apple arm64 variadic arguments are passed on the stack, so the argument registers x2 to x7 are filled
            // with unused values first.
            var result = RuntimeInformation.ProcessArchitecture == Architecture.Arm64
                ? fcntl_arm64(handle, GetPath, 0, 0, 0, 0, 0, 0, buffer)
                : fcntl(handle, GetPath, buffer);
            var length = Array.IndexOf(buffer, (byte)0);
            return result == -1 || length <= 0 ? null : Encoding.UTF8.GetString(buffer, 0, length);
        }

        [DllImport(LibSystem, SetLastError = true)]
        private static extern int open([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags);

        [DllImport(LibSystem, SetLastError = true)]
        private static extern int fcntl(SafeFileHandle descriptor, int command, [Out] byte[] buffer);

        [DllImport(LibSystem, EntryPoint = "fcntl", SetLastError = true)]
        private static extern int fcntl_arm64(
            SafeFileHandle descriptor, int command, nint x2, nint x3, nint x4, nint x5, nint x6, nint x7, [Out] byte[] buffer);
    }
}
