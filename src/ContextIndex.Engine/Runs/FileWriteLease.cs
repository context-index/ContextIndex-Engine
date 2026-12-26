// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Collections.Concurrent;
using ContextIndex.Engine.Storage;
using Microsoft.Win32.SafeHandles;

namespace ContextIndex.Engine.Runs;

/// <summary>
/// One index run per store and collection across all processes that use the same folder: a file that the holder keeps open and locked. The
/// operating system frees the lock when the process ends, also when it crashes or is killed, so a dead process never blocks the next one.
/// <list type="bullet">
/// <item>Only the lock counts, not the file. The files are empty, stay in the folder, and mean nothing while nobody holds them. Do not
/// delete them while a process may use the folder: on Linux and macOS two processes could then hold the same lease.</item>
/// <item>The folder is made when it is missing. Every process needs the right to write in it. Take a local folder of your own, for example
/// one next to the index; not one for temporary files, which other programs clean up.</item>
/// <item>A held lease is freed by disposing it or by the end of the process, never by the garbage collector.</item>
/// </list>
/// </summary>
public sealed class FileWriteLease : IWriteLease
{
    private static readonly TimeSpan Retry = TimeSpan.FromMilliseconds(100);

    /// <summary>The held locks. Without this reference the finalizer of a handle would free a lease that its holder keeps to the end.</summary>
    private static readonly ConcurrentDictionary<SafeFileHandle, byte> Held = new();

    private readonly string _directory;
    private readonly Func<string, SafeFileHandle> _open;

    /// <summary>Creates the lease; touches no file.</summary>
    /// <param name="directory">The folder of the lock files, the same one in every process.</param>
    /// <exception cref="ArgumentException">The path is empty or invalid.</exception>
    public FileWriteLease(string directory)
        : this(directory, OpenAlone)
    {
    }

    /// <summary>For tests: <paramref name="open"/> opens a lock file and fails when somebody else has it open.</summary>
    internal FileWriteLease(string directory, Func<string, SafeFileHandle> open)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        _directory = Path.GetFullPath(directory);
        _open = open;
    }

    /// <summary>
    /// The name of the lock file of a store and a collection (their ids, in this order), for a host whose processes must exclude each other
    /// with a name they agree on, for example an older version of the host that locks a file of its own. Every process must give the same name
    /// for the same lock; processes with different names do not exclude each other. One name for everything makes one lock for the folder.
    /// The name has 1 to 100 of the characters A-Z, a-z, 0-9, <c>.</c>, <c>_</c> and <c>-</c>, begins with a letter or digit and does not end
    /// with a dot. Null, the default: a hash of both ids.
    /// </summary>
    public Func<string, string, string>? FileName { get; init; }

    /// <summary>The clock of <see cref="AcquireAsync"/>.</summary>
    public TimeProvider TimeProvider { get; init; } = TimeProvider.System;

    /// <inheritdoc/>
    /// <remarks>
    /// Both ids can be any text; they do not appear in the folder. <see cref="WriteLeaseResult.Holder"/> is null: the operating system does not
    /// say who holds a lock.
    /// </remarks>
    /// <exception cref="StoreFailureException">
    /// <see cref="EngineMessageCodes.WriteLeaseUnavailable"/>: the folder cannot be written, or its file system does not lock files.
    /// </exception>
    public ValueTask<WriteLeaseResult> TryAcquireAsync(
        string storeId, string collectionId, CancellationToken cancellationToken = default)
    {
        var path = PathOf(storeId, collectionId);
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(TryAcquire(path));
    }

    /// <summary>
    /// Takes the lease and waits for another holder, at most <paramref name="timeout"/>. The answer is then still
    /// <see cref="WriteLeaseResult.Busy"/>. Several waiting callers get the lease in no particular order.
    /// </summary>
    /// <param name="storeId">As for <see cref="TryAcquireAsync"/>.</param>
    /// <param name="collectionId">As for <see cref="TryAcquireAsync"/>.</param>
    /// <param name="timeout">Zero: one attempt. <see cref="Timeout.InfiniteTimeSpan"/>: until the lease is free.</param>
    /// <param name="cancellationToken">Ends the wait with <see cref="OperationCanceledException"/>.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="timeout"/> is negative and not infinite.</exception>
    /// <exception cref="StoreFailureException">As for <see cref="TryAcquireAsync"/>.</exception>
    public async ValueTask<WriteLeaseResult> AcquireAsync(
        string storeId, string collectionId, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        var path = PathOf(storeId, collectionId);
        if (timeout != Timeout.InfiniteTimeSpan)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(timeout, TimeSpan.Zero);
        }
        var started = TimeProvider.GetTimestamp();
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // Read before the attempt, so that the last attempt is made at the end of the time and not before it.
            var left = timeout == Timeout.InfiniteTimeSpan ? Retry : timeout - TimeProvider.GetElapsedTime(started);
            var result = TryAcquire(path);
            if (result.Lease is not null || left <= TimeSpan.Zero)
            {
                return result;
            }
            await Task.Delay(left < Retry ? left : Retry, TimeProvider, cancellationToken);
        }
    }

    /// <summary>The ids never become part of a path (a name of the host is checked). The length keeps ("a", "bc") and ("ab", "c") apart.</summary>
    private string PathOf(string storeId, string collectionId)
    {
        ArgumentNullException.ThrowIfNull(storeId);
        ArgumentNullException.ThrowIfNull(collectionId);
        return Path.Combine(
            _directory, FileName is { } name ? Checked(name(storeId, collectionId)) : ContentHash.Compute($"{storeId.Length}:{storeId}{collectionId}") + ".lease");
    }

    /// <summary>A name of the host that cannot leave the folder, written again from the allowed characters.</summary>
    private static string Checked(string? name)
    {
        if (name is not { Length: >= 1 and <= 100 } || !char.IsAsciiLetterOrDigit(name[0]) || name[^1] == '.'
            || !name.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-'))
        {
            throw new ArgumentException("The name of a lock file is not allowed (FileWriteLease.FileName).");
        }
        return new string(name.ToCharArray());
    }

    private WriteLeaseResult TryAcquire(string path)
    {
        SafeFileHandle? handle = null;
        try
        {
            Directory.CreateDirectory(_directory);
            handle = TryOpen(path);
            if (handle is null)
            {
                return WriteLeaseResult.Busy();
            }
            // .NET ignores it when a file system has no locks, and locks can be turned off. A second handle shows whether the first one locks.
            using var second = TryOpen(path);
            if (second is null)
            {
                Held.TryAdd(handle, 0);
                return WriteLeaseResult.Acquired(new Lease(handle));
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            handle?.Dispose();
            throw new StoreFailureException(new EngineMessage(EngineMessageCodes.WriteLeaseUnavailable), exception);
        }
        handle.Dispose();
        throw new StoreFailureException(new EngineMessage(EngineMessageCodes.WriteLeaseUnavailable));
    }

    /// <summary>Null: somebody has the file open.</summary>
    private SafeFileHandle? TryOpen(string path)
    {
        try
        {
            return _open(path);
        }
        catch (IOException exception) when (IsLocked(exception))
        {
            return null;
        }
    }

    /// <summary>Not inherited by child processes, so a program the holder starts does not keep the lease.</summary>
    private static SafeFileHandle OpenAlone(string path) =>
        File.OpenHandle(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);

    // ERROR_SHARING_VIOLATION and ERROR_LOCK_VIOLATION; EWOULDBLOCK of flock.
    private static bool IsLocked(IOException exception) => exception.HResult switch
    {
        unchecked((int)0x80070020) or unchecked((int)0x80070021) => OperatingSystem.IsWindows(),
        11 => OperatingSystem.IsLinux(),
        35 => OperatingSystem.IsMacOS() || OperatingSystem.IsFreeBSD(),
        _ => false,
    };

    private sealed class Lease(SafeFileHandle handle) : IAsyncDisposable
    {
        public ValueTask DisposeAsync()
        {
            if (Held.TryRemove(handle, out _))
            {
                handle.Dispose();
            }
            return ValueTask.CompletedTask;
        }
    }
}
