// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Security.Cryptography;

namespace ContextIndex.Engine;

/// <summary>How a file compares with what was recorded of it.</summary>
internal enum FileMatch
{
    Same,
    OtherSize,
    OtherContent,
}

/// <summary>
/// The use of one model in a models folder that several applications share; compiled into the packages that install and that load models.
/// <c>.locks/use/&lt;id&gt;.lock</c> is held shared while a model is read and exclusively while an installer renames its folder. The operating
/// system frees the lock of a process that dies, so there are no stale locks. On Windows the open files also keep every other program
/// from changing them.
/// </summary>
internal sealed class ModelFolderUse : IDisposable
{
    private const int BufferSize = 1024 * 1024;
    private static readonly TimeSpan Retry = TimeSpan.FromMilliseconds(50);

    private readonly List<FileStream> _open = [];

    private ModelFolderUse()
    {
    }

    public static string LocksOf(string root) => Path.Combine(root, ".locks", "use");

    /// <summary>
    /// Begins to use a model; waits while an installer renames its folder. Creates no folder: without the one of an installer, or where this
    /// process may not write, there is no lock, and only the open files protect the model.
    /// </summary>
    public static async ValueTask<ModelFolderUse> BeginAsync(string root, string id, CancellationToken cancellationToken)
    {
        var use = new ModelFolderUse();
        var locks = LocksOf(root);
        while (Directory.Exists(locks))
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                use._open.Add(new FileStream(Path.Combine(locks, id + ".lock"), FileMode.OpenOrCreate, FileAccess.Read, FileShare.Read, bufferSize: 0));
                break;
            }
            catch (IOException exception) when (IsLocked(exception))
            {
                await Task.Delay(Retry, cancellationToken);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                break;
            }
        }
        return use;
    }

    /// <summary>The model for an installer alone, or null while somebody uses it. The folder of the locks exists.</summary>
    public static IDisposable? TryBeginAlone(string root, string id) => TryLock(Path.Combine(LocksOf(root), id + ".lock"));

    /// <summary>Holds a lock file alone, or returns null when it is held. The file stays: deleting it would let two processes hold a lock of
    /// the same name on Linux and macOS.</summary>
    public static IDisposable? TryLock(string path)
    {
        try
        {
            return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, bufferSize: 0);
        }
        catch (IOException exception) when (IsLocked(exception))
        {
            return null;
        }
    }

    /// <summary>Opens a file, compares its size and checksum, and keeps it open. False when it is missing or another one.</summary>
    public async ValueTask<bool> AddAsync(string path, string sha256, long sizeBytes, CancellationToken cancellationToken)
    {
        FileStream file;
        try
        {
            file = Open(path);
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return false;
        }
        _open.Add(file);
        return await CompareAsync(file, sha256, sizeBytes, cancellationToken) == FileMatch.Same;
    }

    /// <summary>Compares the size of an open file and then, when it is right, its checksum.</summary>
    public static async ValueTask<FileMatch> CompareAsync(FileStream file, string sha256, long sizeBytes, CancellationToken cancellationToken) =>
        file.Length != sizeBytes ? FileMatch.OtherSize
        : string.Equals(await HashAsync(file, cancellationToken), sha256, StringComparison.OrdinalIgnoreCase) ? FileMatch.Same
        : FileMatch.OtherContent;

    /// <summary>Opens a file that was verified before, compares only its size, and keeps it open.</summary>
    public bool AddUnread(string path, long sizeBytes)
    {
        FileStream file;
        try
        {
            file = Open(path);
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return false;
        }
        _open.Add(file);
        return file.Length == sizeBytes;
    }

    /// <summary>Keeps a file open whose checksum is not known, if it can.</summary>
    public void TryAdd(string path)
    {
        try
        {
            _open.Add(Open(path));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Whoever loads the model finds out whether it needs this file.
        }
    }

    public void Dispose()
    {
        foreach (var file in _open)
        {
            file.Dispose();
        }
        _open.Clear();
    }

    // ERROR_SHARING_VIOLATION and ERROR_LOCK_VIOLATION; EAGAIN (Linux, macOS).
    public static bool IsLocked(IOException exception) => OperatingSystem.IsWindows()
        ? exception.HResult is unchecked((int)0x80070020) or unchecked((int)0x80070021)
        : exception.HResult is 11 or 35;

    // Readers are welcome; on Windows nobody can write, replace, delete or move the file while it is open.
    public static FileStream Open(string path) => new(path, new FileStreamOptions
    {
        Mode = FileMode.Open, Access = FileAccess.Read, Share = FileShare.Read, BufferSize = 0, Options = FileOptions.Asynchronous | FileOptions.SequentialScan,
    });

    private static async ValueTask<string> HashAsync(FileStream file, CancellationToken cancellationToken)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[BufferSize];
        int read;
        while ((read = await file.ReadAsync(buffer, cancellationToken)) > 0)
        {
            hash.AppendData(buffer, 0, read);
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }
}
