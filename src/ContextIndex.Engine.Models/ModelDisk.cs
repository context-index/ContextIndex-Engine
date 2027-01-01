// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using Microsoft.Win32.SafeHandles;

namespace ContextIndex.Engine.Models;

/// <summary>The file operations of the installer that tests replace (full disk, a process that dies between two steps).</summary>
internal class ModelDisk
{
    public static FileStreamOptions Reading { get; } = new()
    {
        Mode = FileMode.Open,
        Access = FileAccess.Read,
        Share = FileShare.Read | FileShare.Delete,
        BufferSize = 0,
        Options = FileOptions.Asynchronous | FileOptions.SequentialScan,
    };

    /// <summary>The free bytes of the volume of a folder; null when unknown (then a full disk shows when writing).</summary>
    public virtual long? GetFreeBytes(string folder)
    {
        try
        {
            return new DriveInfo(OperatingSystem.IsWindows() ? Path.GetPathRoot(folder)! : folder).AvailableFreeSpace;
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>The number of the last change of an open file in the change journal of NTFS; null when there is none.</summary>
    public virtual long? GetUsn(SafeFileHandle file) => ChangeJournal.UsnOf(file);

    /// <summary>Opens a file for writing at its end.</summary>
    public virtual Stream Append(string path) =>
        new FileStream(path, new FileStreamOptions
        {
            Mode = FileMode.Append, Access = FileAccess.Write, Share = FileShare.None, BufferSize = 0, Options = FileOptions.Asynchronous,
        });

    /// <summary>Renames a folder. A folder just written can be held for a moment, for example by a virus scanner.</summary>
    public virtual async ValueTask MoveFolderAsync(string from, string to)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                Directory.Move(from, to);
                return;
            }
            catch (Exception exception) when (attempt < 5 && exception is IOException or UnauthorizedAccessException && Directory.Exists(from) && !Path.Exists(to))
            {
                await Task.Delay(100 * attempt);
            }
        }
    }

    /// <summary>
    /// Deletes a folder if it can; what stays is removed at the next start. As in <see cref="MoveFolderAsync"/>, a file just written can be
    /// held for a moment.
    /// </summary>
    public static async ValueTask TryDeleteFolderAsync(string path)
    {
        for (var attempt = 1; Directory.Exists(path); attempt++)
        {
            try
            {
                Directory.Delete(path, recursive: true);
                return;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                if (attempt == 4)
                {
                    return;
                }
                await Task.Delay(50 * attempt);
            }
        }
    }

    // ERROR_HANDLE_DISK_FULL and ERROR_DISK_FULL; ENOSPC and EDQUOT (Linux, macOS).
    public static bool IsDiskFull(IOException exception) => OperatingSystem.IsWindows()
        ? exception.HResult is unchecked((int)0x80070027) or unchecked((int)0x80070070)
        : exception.HResult is 28 or 122 or 69;

    /// <summary>All files below a folder. A link counts as a file: it is not followed.</summary>
    public static IEnumerable<OtherFile> ListFiles(DirectoryInfo folder, string prefix = "") =>
        folder.EnumerateFileSystemInfos("*", new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = false }).SelectMany(entry =>
            entry is DirectoryInfo { LinkTarget: null } inner ? ListFiles(inner, prefix + inner.Name + "/")
            : [new OtherFile(prefix + entry.Name, (entry as FileInfo)?.Length ?? 0, entry.LastWriteTimeUtc)]);
}

/// <summary>A file as it was when it was listed.</summary>
internal sealed record OtherFile(string Path, long SizeBytes, DateTime Written);
