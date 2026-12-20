// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Data;
using System.Text.RegularExpressions;
using Npgsql;

namespace ContextIndex.Engine.Store.PostgreSql;

/// <summary>
/// One state of the database, held by an open REPEATABLE READ transaction that exported its snapshot. Every read runs in a transaction
/// of its own that imports it, so reads run side by side and a cancelled one does not harm the others. It closes itself after
/// the idle timeout.
/// </summary>
internal sealed partial class HeldSnapshot : IAsyncDisposable
{
    private readonly Lock _gate = new();
    private readonly NpgsqlDataSource _source;
    private readonly NpgsqlConnection _connection;
    private readonly NpgsqlTransaction _transaction;
    private readonly string _import;
    private readonly TimeProvider _time;
    private readonly TimeSpan _idleTimeout;
    private readonly ITimer _idleTimer;
    private long _lastUsed;
    private int _reads;
    private bool _closed;

    private HeldSnapshot(
        NpgsqlDataSource source, NpgsqlConnection connection, NpgsqlTransaction transaction, string id, PostgreSqlReadSnapshotOptions options)
    {
        _source = source;
        _connection = connection;
        _transaction = transaction;
        _import = $"SET TRANSACTION READ ONLY; SET TRANSACTION SNAPSHOT '{id}'";
        _time = options.TimeProvider;
        _idleTimeout = options.IdleTimeout;
        _lastUsed = _time.GetTimestamp();
        _idleTimer = _time.CreateTimer(_ => CloseIfIdle(), null, _idleTimeout, Timeout.InfiniteTimeSpan);
    }

    public bool IsClosed
    {
        get
        {
            lock (_gate)
            {
                return _closed;
            }
        }
    }

    /// <summary>Called once when the transaction has ended.</summary>
    public Action? Closed { get; set; }

    public static async ValueTask<HeldSnapshot> BeginAsync(
        NpgsqlDataSource source, PostgreSqlReadSnapshotOptions options, CancellationToken cancellationToken)
    {
        var connection = await source.OpenConnectionAsync(cancellationToken);
        try
        {
            var transaction = await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, cancellationToken);
            await connection.ExecuteAsync("SET TRANSACTION READ ONLY", [], cancellationToken);
            var id = await connection.ScalarAsync<string>("SELECT pg_export_snapshot()", [], cancellationToken);
            var match = SnapshotId().Match(id ?? string.Empty);
            return match.Success
                ? new HeldSnapshot(source, connection, transaction, match.Value, options)
                : throw PostgreSqlFailures.Unusable("unexpected snapshot id");
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }

    /// <summary>Opens a connection with a transaction in the held state; every successful call is followed by one <see cref="Release"/>.</summary>
    public async ValueTask<(NpgsqlConnection Connection, NpgsqlTransaction Transaction)> AcquireAsync(CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (_closed)
            {
                throw Expired();
            }
            _reads++;
        }
        NpgsqlConnection? connection = null;
        try
        {
            connection = await _source.OpenConnectionAsync(cancellationToken);
            var transaction = await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, cancellationToken);
            await connection.ExecuteAsync(_import, [], cancellationToken);
            return (connection, transaction);
        }
        catch (Exception exception)
        {
            if (connection is not null)
            {
                await connection.DisposeAsync();
            }
            Release();
            // The server no longer knows the snapshot: it ended the holding transaction (restart, its own idle limit).
            if (exception is PostgresException
                {
                    SqlState: PostgresErrorCodes.InvalidParameterValue or PostgresErrorCodes.UndefinedObject
                        or PostgresErrorCodes.ObjectNotInPrerequisiteState,
                })
            {
                await DisposeAsync();
                throw Expired();
            }
            throw;
        }
    }

    public void Release()
    {
        lock (_gate)
        {
            _reads--;
            _lastUsed = _time.GetTimestamp();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (!MarkClosed(onlyIfIdle: false))
        {
            return;
        }
        try
        {
            await _transaction.DisposeAsync();
        }
        catch (Exception exception) when (IsConnectionGone(exception))
        {
            // The transaction ended with its connection.
        }
        await _connection.DisposeAsync();
    }

    private static StoreUnavailableException Expired() => new(new EngineMessage(EngineMessageCodes.ReadSnapshotExpired));

    private static bool IsConnectionGone(Exception exception) => exception is NpgsqlException or InvalidOperationException;

    private void CloseIfIdle()
    {
        if (!MarkClosed(onlyIfIdle: true))
        {
            return;
        }
        try
        {
            _transaction.Dispose();
        }
        catch (Exception exception) when (IsConnectionGone(exception))
        {
            // The transaction ended with its connection.
        }
        _connection.Dispose();
    }

    /// <summary>True for the one caller that has to end the transaction.</summary>
    private bool MarkClosed(bool onlyIfIdle)
    {
        lock (_gate)
        {
            if (_closed)
            {
                return false;
            }
            if (onlyIfIdle)
            {
                // A running read, or one that ended after the timer was set: look again later.
                var remaining = _reads > 0 ? _idleTimeout : _idleTimeout - _time.GetElapsedTime(_lastUsed);
                if (remaining > TimeSpan.Zero)
                {
                    _idleTimer.Change(remaining + TimeSpan.FromMilliseconds(1), Timeout.InfiniteTimeSpan);
                    return false;
                }
            }
            _closed = true;
        }
        _idleTimer.Dispose();
        Closed?.Invoke();
        return true;
    }

    [GeneratedRegex(@"\A[0-9A-Fa-f-]{1,64}\z", RegexOptions.CultureInvariant)]
    private static partial Regex SnapshotId();
}
