// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Buffers.Binary;
using System.Data;
using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace ContextIndex.Engine.Store.Sqlite;

/// <summary>
/// The seal of an edition: the application id in the header of the SQLite file. It is readable without SQLite and whatever the
/// schema version is, so a sealed file is recognised before anything could write to it.
/// </summary>
internal static class EditionSeal
{
    /// <summary>"CIXE" in ASCII.</summary>
    public const int ApplicationId = 0x43495845;

    private const int HeaderLength = 100;
    private const int ApplicationIdOffset = 68;

    /// <summary>The busy timeout of the store's connections.</summary>
    internal static readonly TimeSpan LockWait = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan MaxPause = TimeSpan.FromMilliseconds(100);

    private static ReadOnlySpan<byte> Magic => "SQLite format 3\0"u8;

    public static bool IsSealed(ReadOnlySpan<byte> header) =>
        header.Length >= HeaderLength
        && header.StartsWith(Magic)
        && BinaryPrimitives.ReadInt32BigEndian(header[ApplicationIdOffset..]) == ApplicationId;

    /// <summary>
    /// Reads the seal. While another connection writes, the header may be locked for a moment; the read then waits as long as SQLite
    /// waits for a lock (<see cref="LockWait"/>).
    /// </summary>
    public static async ValueTask<bool> IsSealedAsync(string path, CancellationToken cancellationToken)
    {
        var waited = Stopwatch.StartNew();
        var pause = TimeSpan.FromMilliseconds(5);
        while (true)
        {
            try
            {
                await using var file = new FileStream(
                    path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 0, useAsync: true);
                var header = new byte[HeaderLength];
                var read = await file.ReadAtLeastAsync(header, HeaderLength, throwOnEndOfStream: false, cancellationToken);
                return IsSealed(header.AsSpan(0, read));
            }
            catch (IOException exception) when (IsLockedByOther(exception) && waited.Elapsed < LockWait)
            {
                await Task.Delay(pause, cancellationToken);
                pause = TimeSpan.FromTicks(Math.Min(pause.Ticks * 2, MaxPause.Ticks));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                throw SqliteFailures.AccessFailed(exception);
            }
        }
    }

    /// <summary>
    /// Another process holds a lock that excludes this read. On Linux and macOS .NET takes a shared <c>flock</c> on every file it opens and
    /// fails at once when the lock is not free (EWOULDBLOCK). On macOS, and on Linux on NFS, <c>flock</c> and the <c>fcntl</c> locks of
    /// SQLite are the same locks, so a writer of the file excludes the read for as long as it holds its exclusive lock.
    /// </summary>
    private static bool IsLockedByOther(IOException exception) => exception.GetType() == typeof(IOException) && exception.HResult switch
    {
        // ERROR_SHARING_VIOLATION, ERROR_LOCK_VIOLATION
        unchecked((int)0x80070020) or unchecked((int)0x80070021) => OperatingSystem.IsWindows(),
        11 => OperatingSystem.IsLinux(),
        35 => OperatingSystem.IsMacOS() || OperatingSystem.IsFreeBSD(),
        _ => false,
    };

    /// <summary>
    /// The connection string of a sealed file: opened as immutable, SQLite takes no locks and creates no side files, so the file may
    /// lie in a read-only folder.
    /// </summary>
    public static string ImmutableDataSource(string path)
    {
        var full = Path.GetFullPath(path);
        if (OperatingSystem.IsWindows())
        {
            full = full.Replace('\\', '/');
        }
        // An SQLite URI: only these characters have a meaning in its path.
        full = full.Replace("%", "%25", StringComparison.Ordinal)
            .Replace("?", "%3f", StringComparison.Ordinal)
            .Replace("#", "%23", StringComparison.Ordinal);
        return "file://" + (full.StartsWith('/') ? full : "/" + full) + "?immutable=1";
    }
}

/// <summary>
/// The bytes of a sealed edition that connections read through <c>sqlite3_deserialize</c>: a copy in memory (an edition from a stream), or
/// a mapping of one open file handle (a verified edition). Every connection reads the same bytes, so a connection costs no copy and no
/// second open by path. Whoever uses a connection keeps the image alive until the connection is closed (<see cref="GC.KeepAlive"/>).
/// </summary>
internal sealed class EditionImage
{
    // Exactly one of the two is set.
    private readonly byte[]? _buffer;
    private readonly FileStream? _file;
    private readonly MemoryMappedFile? _map;
    private readonly MemoryMappedViewAccessor? _view;
    private readonly long _length;

    // Of a mapping: its owners and open connections. The file is closed and the view unmapped when the last one is gone.
    private int _users = 1;

    private EditionImage(byte[] buffer, int length)
    {
        _buffer = buffer;
        _length = length;
    }

    private EditionImage(FileStream file, MemoryMappedFile map, MemoryMappedViewAccessor view, long length)
    {
        _file = file;
        _map = map;
        _view = view;
        _length = length;
    }

    /// <summary>
    /// Maps the open, not empty <paramref name="file"/> and takes it over: the last <see cref="Release"/> closes it. No path is opened
    /// again, so a file that is put at the same path later is never read.
    /// </summary>
    public static EditionImage Map(FileStream file)
    {
        var length = file.Length;
        var map = MemoryMappedFile.CreateFromFile(
            file, mapName: null, capacity: 0, MemoryMappedFileAccess.Read, HandleInheritability.None, leaveOpen: true);
        try
        {
            return new EditionImage(file, map, map.CreateViewAccessor(0, length, MemoryMappedFileAccess.Read), length);
        }
        catch
        {
            map.Dispose();
            throw;
        }
    }

    /// <summary>One more user of the image; <see cref="Release"/> ends it. A copy in memory needs none.</summary>
    public EditionImage Acquire()
    {
        if (_buffer is not null)
        {
            return this;
        }
        int users;
        do
        {
            users = Volatile.Read(ref _users);
            ObjectDisposedException.ThrowIf(users == 0, this);
        }
        while (Interlocked.CompareExchange(ref _users, users + 1, users) != users);
        return this;
    }

    public void Release()
    {
        if (_buffer is null && Interlocked.Decrement(ref _users) == 0)
        {
            _view!.Dispose();
            _map!.Dispose();
            _file!.Dispose();
        }
    }

    /// <summary>Reads the stream to its end. Fails with EditionTooLarge, or with StoreNotSealed when it is no sealed edition.</summary>
    public static async ValueTask<EditionImage> ReadAsync(Stream stream, int maxBytes, CancellationToken cancellationToken)
    {
        var expected = stream.CanSeek ? stream.Length - stream.Position : 1 << 20;
        if (stream.CanSeek && expected > maxBytes)
        {
            throw TooLarge(maxBytes);
        }
        // Pinned: SQLite keeps the address.
        var buffer = GC.AllocateUninitializedArray<byte>((int)Math.Clamp(expected, 1, maxBytes), pinned: true);
        var length = 0;
        var probe = new byte[1];
        while (true)
        {
            length += await stream.ReadAtLeastAsync(buffer.AsMemory(length), buffer.Length - length, throwOnEndOfStream: false, cancellationToken);
            if (length < buffer.Length || await stream.ReadAsync(probe, cancellationToken) == 0)
            {
                break;
            }
            if (length == maxBytes)
            {
                throw TooLarge(maxBytes);
            }
            var larger = GC.AllocateUninitializedArray<byte>((int)Math.Min(maxBytes, buffer.Length * 2L), pinned: true);
            buffer.AsSpan(0, length).CopyTo(larger);
            larger[length++] = probe[0];
            buffer = larger;
        }
        return EditionSeal.IsSealed(buffer.AsSpan(0, length))
            ? new EditionImage(buffer, length)
            : throw new StoreUnavailableException(new EngineMessage(EngineMessageCodes.StoreNotSealed));
    }

    /// <summary>Makes the open in-memory <paramref name="connection"/> read this image, until the connection is closed.</summary>
    public void Attach(SqliteConnection connection)
    {
        var address = _buffer is not null
            ? Marshal.UnsafeAddrOfPinnedArrayElement(_buffer, 0)
            : _view!.SafeMemoryMappedViewHandle.DangerousGetHandle() + (nint)_view.PointerOffset;
        if (_buffer is null)
        {
            Acquire();
            connection.StateChange += (_, change) =>
            {
                if (change.CurrentState == ConnectionState.Closed)
                {
                    Release();
                }
            };
        }
        var result = raw.sqlite3_deserialize(
            connection.Handle!, "main", address, _length, _length, raw.SQLITE_DESERIALIZE_READONLY);
        SqliteException.ThrowExceptionForRC(result, connection.Handle);
    }

    private static StoreUnavailableException TooLarge(int maxBytes) =>
        new(EngineMessage.Create(EngineMessageCodes.EditionTooLarge, ("MaxBytes", maxBytes)));
}
