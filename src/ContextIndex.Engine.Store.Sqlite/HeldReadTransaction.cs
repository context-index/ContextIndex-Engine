// Copyright (c) 2026 Husam Ebish. All rights reserved. Licence terms to be added before the repository becomes public.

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
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly TimeProvider _time;
    private readonly TimeSpan _idleTimeout;
    private readonly ITimer _idleTimer;
    private long _lastUsed;
    private volatile bool _closed;

    private HeldReadTransaction(SqliteConnection connection, SqliteReadSnapshotOptions options)
    {
        _connection = connection;
        _time = options.TimeProvider;
        _idleTimeout = options.IdleTimeout;
        _lastUsed = _time.GetTimestamp();
        _idleTimer = _time.CreateTimer(_ => CloseIfIdle(), null, _idleTimeout, Timeout.InfiniteTimeSpan);
    }

    public bool IsClosed => _closed;

    /// <summary>Called once when the transaction has ended.</summary>
    public Action? Closed { get; set; }

    /// <summary>Starts the transaction. SQLite pins the state at the first read, not at BEGIN: the caller reads at once.</summary>
    public static async ValueTask<HeldReadTransaction> BeginAsync(
        string databasePath, SqliteReadSnapshotOptions options, CancellationToken cancellationToken)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false,
            DefaultTimeout = 30,
        }.ToString());
        try
        {
            await connection.OpenAsync(cancellationToken);
            await using var command = connection.CreateCommand();
            // SQL instead of BeginTransaction(): the store's commands then need no transaction object.
            command.CommandText = "BEGIN DEFERRED;";
            await command.ExecuteNonQueryAsync(cancellationToken);
            return new HeldReadTransaction(connection, options);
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
        Closed?.Invoke();
    }
}
