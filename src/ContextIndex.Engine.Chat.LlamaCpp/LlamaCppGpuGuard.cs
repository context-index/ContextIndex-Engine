// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Security.Cryptography;
using System.Text;

namespace ContextIndex.Engine.Chat.LlamaCpp;

/// <summary>
/// Remembers graphics processors on which the start of a model did not end well, so that the next start does not try them again, also after a
/// restart of the application. Set it as <see cref="LlamaCppModelOptions.GpuGuard"/> and pass it to <see cref="LlamaCppGpus.Choose(long, LlamaCppGpuGuard?, bool)"/> and
/// <see cref="LlamaCppNativeLibrary.StartGpuBuild"/>; give all of them the same folder. A start is not over before the model has computed its
/// first token there.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>A start that did not end well: the driver lost the device or had not enough memory, or the process ended during it, for example because
/// the driver crashed. A process that ends between the load of a model and its first answer without disposing the model counts too.</item>
/// <item>Every start writes a file into the folder and holds it open, so that several processes can share a folder.</item>
/// <item>A file that cannot be written or read is passed over: the guard never fails a load.</item>
/// <item>It remembers until <see cref="Forget"/>, <see cref="ForgetAll"/> or a later start on the card that ends well.</item>
/// </list>
/// Thread-safe.
/// </remarks>
public sealed class LlamaCppGpuGuard
{
    private const string AbortedEnding = ".aborted";
    private const string StartEnding = ".start";

    // The first byte of the file of a start.
    private const byte Running = (byte)'r';
    private const byte Over = (byte)'o';

    private static readonly Lock Files = new();
    private readonly string _folder;

    /// <summary>A guard that keeps what it knows in a folder of the application, for example below its data folder. It is created when needed.</summary>
    /// <param name="folder">The full path.</param>
    /// <exception cref="ArgumentException">The path is empty or not a full path.</exception>
    public LlamaCppGpuGuard(string folder)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        if (!Path.IsPathFullyQualified(folder))
        {
            throw new ArgumentException("The guard needs a full path.", nameof(folder));
        }
        _folder = Path.GetFullPath(folder);
    }

    /// <summary>Whether a start on the graphics processor did not end well. A start that runs now, here or in another process, does not count.</summary>
    /// <param name="gpuId">The <see cref="GpuAdapter.Id"/>.</param>
    public bool IsAborted(string gpuId) => AbortCode(gpuId) is not null;

    /// <summary>
    /// When the start that did not end well was recorded, for display or diagnostics only: this changes nothing about how long the card stays
    /// passed over, which is <see cref="Forget"/>, <see cref="ForgetAll"/> or a later start on it that ends well, never a time by itself.
    /// </summary>
    /// <param name="gpuId">The <see cref="GpuAdapter.Id"/>.</param>
    /// <returns>Null: there is none.</returns>
    public DateTimeOffset? AbortedAt(string gpuId)
    {
        if (AbortCode(gpuId) is null)
        {
            return null;
        }
        lock (Files)
        {
            try
            {
                var file = Path.Combine(_folder, NameOf(gpuId) + AbortedEnding);
                return File.Exists(file) ? File.GetLastWriteTimeUtc(file) : null;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }
    }

    /// <summary>
    /// Marks the start of work on a graphics processor, for work the application runs itself, for example with
    /// <see cref="LlamaCppGpus.DeviceName(string, bool)"/>; <see cref="LlamaCppChatModel"/> does it for its own loads. Say how it ended with
    /// <see cref="LlamaCppGpuStart.Succeeded"/> or <see cref="LlamaCppGpuStart.Aborted"/>.
    /// </summary>
    /// <param name="gpuId">The <see cref="GpuAdapter.Id"/>.</param>
    public LlamaCppGpuStart Begin(string gpuId)
    {
        var name = NameOf(gpuId);
        try
        {
            Directory.CreateDirectory(_folder);
            var mark = Path.Combine(_folder, $"{name}.{Guid.NewGuid():N}{StartEnding}");
            var stream = new FileStream(mark, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
            stream.WriteByte(Running);
            // To the disk: a driver that fails can take the whole machine with it.
            stream.Flush(flushToDisk: true);
            return new LlamaCppGpuStart(this, name, mark, stream);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return new LlamaCppGpuStart(this, name, null, null);
        }
    }

    /// <summary>Forgets what is remembered about a graphics processor, so that the next start tries it again.</summary>
    /// <param name="gpuId">The <see cref="GpuAdapter.Id"/>.</param>
    public void Forget(string gpuId)
    {
        var name = NameOf(gpuId);
        lock (Files)
        {
            // The starts of processes that ended go too.
            _ = AbortCode(gpuId);
            Delete(Path.Combine(_folder, name + AbortedEnding));
        }
    }

    /// <summary>Forgets what is remembered about every graphics processor.</summary>
    public void ForgetAll()
    {
        lock (Files)
        {
            try
            {
                if (!Directory.Exists(_folder))
                {
                    return;
                }
                foreach (var mark in Directory.GetFiles(_folder, "*" + StartEnding))
                {
                    Collect(mark, Path.GetFileName(mark).Split('.')[0]);
                }
                foreach (var file in Directory.GetFiles(_folder, "*" + AbortedEnding))
                {
                    Delete(file);
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // What cannot be listed stays.
            }
        }
    }

    /// <summary>
    /// The error code of the start that did not end well; null: there is none. <see cref="EngineMessageCodes.ChatGpuProcessEnded"/> says the
    /// process ended during the start itself, distinct from <see cref="EngineMessageCodes.ChatModelLoadFailed"/>, which also covers a damaged
    /// or unreadable file: a support text can tell the two apart.
    /// </summary>
    /// <param name="gpuId">The <see cref="GpuAdapter.Id"/>.</param>
    public string? AbortCode(string gpuId)
    {
        var name = NameOf(gpuId);
        lock (Files)
        {
            try
            {
                if (!Directory.Exists(_folder))
                {
                    return null;
                }
                foreach (var mark in Directory.GetFiles(_folder, name + ".*" + StartEnding))
                {
                    Collect(mark, name);
                }
                var file = Path.Combine(_folder, name + AbortedEnding);
                return File.Exists(file) ? Known(File.ReadAllText(file)) : null;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }
    }

    internal void Record(string name, string errorCode)
    {
        lock (Files)
        {
            try
            {
                Directory.CreateDirectory(_folder);
                File.WriteAllText(Path.Combine(_folder, name + AbortedEnding), Known(errorCode));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // The guard never fails a load.
            }
        }
    }

    internal void Clear(string name)
    {
        lock (Files)
        {
            Delete(Path.Combine(_folder, name + AbortedEnding));
        }
    }

    internal static void Delete(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // It stays.
        }
    }

    internal static void End(FileStream stream)
    {
        try
        {
            using (stream)
            {
                stream.Position = 0;
                stream.WriteByte(Over);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // The file cannot be changed; it is deleted next.
        }
    }

    /// <summary>A start whose file nobody holds any more belongs to a process that ended: during the start, when it says that it runs.</summary>
    private void Collect(string mark, string name)
    {
        try
        {
            int state;
            using (var stream = new FileStream(mark, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                state = stream.ReadByte();
            }
            // Empty: it is being made right now.
            if (state < 0)
            {
                return;
            }
            if (state == Running)
            {
                Record(name, EngineMessageCodes.ChatGpuProcessEnded);
            }
            File.Delete(mark);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Someone holds it: that start runs now.
        }
    }

    /// <summary>Only these codes are stored and passed on, whatever a file says.</summary>
    private static string Known(string errorCode) => errorCode switch
    {
        EngineMessageCodes.ChatModelOutOfMemory => EngineMessageCodes.ChatModelOutOfMemory,
        EngineMessageCodes.ChatModelFailed => EngineMessageCodes.ChatModelFailed,
        EngineMessageCodes.ChatGpuProcessEnded => EngineMessageCodes.ChatGpuProcessEnded,
        _ => EngineMessageCodes.ChatModelLoadFailed,
    };

    /// <summary>The name of the files of a graphics processor. A hash: the id comes from outside and never becomes a part of a path.</summary>
    private static string NameOf(string gpuId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gpuId);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(gpuId)).AsSpan(0, 16));
    }
}

/// <summary>
/// One start on a graphics processor (<see cref="LlamaCppGpuGuard.Begin"/>). Disposing it without <see cref="Succeeded"/> or <see cref="Aborted"/>
/// says nothing about the card, for example after a cancellation or a file that is not there; the first of the three counts.
/// </summary>
public sealed class LlamaCppGpuStart : IDisposable
{
    private readonly LlamaCppGpuGuard _guard;
    private readonly string _name;
    private readonly string? _mark;
    private readonly FileStream? _stream;
    private int _ended;

    internal LlamaCppGpuStart(LlamaCppGpuGuard guard, string name, string? mark, FileStream? stream)
    {
        _guard = guard;
        _name = name;
        _mark = mark;
        _stream = stream;
    }

    /// <summary>The card computed: what was remembered about it is forgotten.</summary>
    public void Succeeded()
    {
        if (End())
        {
            _guard.Clear(_name);
        }
    }

    /// <summary>The card failed: it is not tried again.</summary>
    /// <param name="errorCode">
    /// <see cref="EngineMessageCodes.ChatModelOutOfMemory"/>, <see cref="EngineMessageCodes.ChatModelFailed"/> or
    /// <see cref="EngineMessageCodes.ChatModelLoadFailed"/>, which also stands for every other value.
    /// </param>
    public void Aborted(string errorCode = EngineMessageCodes.ChatModelLoadFailed)
    {
        ArgumentNullException.ThrowIfNull(errorCode);
        if (Volatile.Read(ref _ended) == 0)
        {
            // Before the start is over, so that a process that ends between the two still remembers it.
            _guard.Record(_name, errorCode);
            End();
        }
    }

    /// <inheritdoc/>
    public void Dispose() => End();

    private bool End()
    {
        if (Interlocked.Exchange(ref _ended, 1) != 0)
        {
            return false;
        }
        if (_stream is not null)
        {
            LlamaCppGpuGuard.End(_stream);
        }
        if (_mark is not null)
        {
            LlamaCppGpuGuard.Delete(_mark);
        }
        return true;
    }
}
