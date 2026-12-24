// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Storage;
using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace ContextIndex.Engine.Store.Sqlite;

/// <summary>
/// One SQLite read transaction on its own connection (WAL: it pins one state of the file, writers continue). Uses are serialised,
/// because a connection is not thread-safe. It closes itself after the idle timeout. The connection is not pooled, so closing it
/// always ends the transaction.
/// </summary>
internal sealed class HeldReadTransaction : IAsyncDisposable
{
    private readonly SqliteConnection _connection;
    private readonly EditionImage? _image;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly TimeProvider _time;
    private readonly TimeSpan _idleTimeout;
    private readonly ITimer _idleTimer;
    private long _lastUsed;
    private volatile bool _closed;

    private HeldReadTransaction(SqliteConnection connection, EditionImage? image, SqliteReadSnapshotOptions options)
    {
        _connection = connection;
        _image = image;
        _time = options.TimeProvider;
        _idleTimeout = options.IdleTimeout;
        _lastUsed = _time.GetTimestamp();
        _idleTimer = _time.CreateTimer(_ => CloseIfIdle(), null, _idleTimeout, Timeout.InfiniteTimeSpan);
    }

    public bool IsClosed => _closed;

    /// <summary>Called once when the transaction has ended.</summary>
    public Action? Closed { get; set; }

    /// <summary>Starts the transaction. SQLite pins the state at the first read, not at BEGIN: the caller reads at once.</summary>
    /// <param name="storeConnectionString">The connection string of the store.</param>
    /// <param name="image">The edition the store reads from memory, or null.</param>
    /// <param name="settings">Statements that every connection of the store runs first.</param>
    /// <param name="options">Idle time and clock.</param>
    /// <param name="cancellationToken">Cancels the open.</param>
    public static async ValueTask<HeldReadTransaction> BeginAsync(
        string storeConnectionString, EditionImage? image, string settings, SqliteReadSnapshotOptions options, CancellationToken cancellationToken)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder(storeConnectionString)
        {
            Mode = image is null ? SqliteOpenMode.ReadOnly : SqliteOpenMode.Memory,
            Pooling = false,
        }.ToString());
        try
        {
            await connection.OpenAsync(cancellationToken);
            image?.Attach(connection);
            await using var command = connection.CreateCommand();
            // SQL instead of BeginTransaction(): the store's commands then need no transaction object.
            command.CommandText = settings + "BEGIN DEFERRED;";
            await command.ExecuteNonQueryAsync(cancellationToken);
            return new HeldReadTransaction(connection, image, options);
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }

    /// <summary>Waits for the connection; every successful call is followed by one <see cref="Release"/>.</summary>
    public async ValueTask<SqliteConnection> AcquireAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        // SQLite ends a transaction by itself after some errors (for example an I/O error). Reading on would silently show newer data.
        if (!_closed && raw.sqlite3_get_autocommit(_connection.Handle!) != 0)
        {
            Close();
        }
        if (_closed)
        {
            _gate.Release();
            throw new StoreUnavailableException(new EngineMessage(EngineMessageCodes.ReadSnapshotExpired));
        }
        _idleTimer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        return _connection;
    }

    public void Release()
    {
        _lastUsed = _time.GetTimestamp();
        _idleTimer.Change(_idleTimeout, Timeout.InfiniteTimeSpan);
        _gate.Release();
    }

    /// <summary>Ends the transaction after a running read has finished.</summary>
    public async ValueTask DisposeAsync()
    {
        await _gate.WaitAsync();
        try
        {
            Close();
        }
        finally
        {
            _gate.Release();
        }
    }

    private void CloseIfIdle()
    {
        if (!_gate.Wait(0))
        {
            return; // In use: Release starts the timer again.
        }
        try
        {
            if (_closed)
            {
                return;
            }
            var remaining = _idleTimeout - _time.GetElapsedTime(_lastUsed);
            if (remaining <= TimeSpan.Zero)
            {
                Close();
            }
            else
            {
                // The timer fired early, or a read finished between the timer and the gate.
                _idleTimer.Change(remaining + TimeSpan.FromMilliseconds(1), Timeout.InfiniteTimeSpan);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Caller holds the gate.</summary>
    private void Close()
    {
        if (_closed)
        {
            return;
        }
        _closed = true;
        _idleTimer.Dispose();
        _connection.Dispose();
        GC.KeepAlive(_image);
        Closed?.Invoke();
    }
}
