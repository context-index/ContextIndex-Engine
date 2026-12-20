// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Runs;
using Npgsql;

namespace ContextIndex.Engine.Store.PostgreSql;

/// <summary>
/// One index run per store and collection across all processes that use the same database: an advisory lock of PostgreSQL. A lease
/// holds one connection with an open transaction that reads nothing. The server frees it when the process ends or the connection
/// is lost, so a crashed process never blocks the next one. A run that loses its connection is not stopped; its writes stay safe,
/// because every write of <see cref="PostgreSqlIndexStore"/> is a transaction of its own.
/// </summary>
public sealed class PostgreSqlWriteLease : IWriteLease
{
    private readonly NpgsqlDataSource _source;

    /// <summary>Creates the lease.</summary>
    /// <param name="dataSource">
    /// The connections to the database that all processes share. The lease never disposes it. Every held lease occupies one connection.
    /// </param>
    public PostgreSqlWriteLease(NpgsqlDataSource dataSource)
    {
        ArgumentNullException.ThrowIfNull(dataSource);
        _source = dataSource;
    }

    /// <inheritdoc/>
    public ValueTask<WriteLeaseResult> TryAcquireAsync(
        string storeId, string collectionId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(storeId);
        ArgumentNullException.ThrowIfNull(collectionId);
        return PostgreSqlFailures.GuardAsync(async () =>
        {
            var connection = await _source.OpenConnectionAsync(cancellationToken);
            try
            {
                // The lock belongs to the transaction, so it also works behind a pooler that shares connections between transactions.
                var transaction = await connection.BeginTransactionAsync(cancellationToken);
                await connection.ExecuteAsync("SET LOCAL idle_in_transaction_session_timeout = 0", [], cancellationToken);
                if (await connection.ScalarAsync<bool>(
                    "SELECT pg_try_advisory_xact_lock($1)", [Sql.LockKey("contextindex.engine.lease", storeId, collectionId)], cancellationToken))
                {
                    return WriteLeaseResult.Acquired(new Lease(connection, transaction));
                }
            }
            catch
            {
                await connection.DisposeAsync();
                throw;
            }
            await connection.DisposeAsync();
            return WriteLeaseResult.Busy();
        });
    }

    /// <summary>The end of the transaction frees the lock.</summary>
    private sealed class Lease(NpgsqlConnection connection, NpgsqlTransaction transaction) : IAsyncDisposable
    {
        private int _released;

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
            {
                try
                {
                    await transaction.DisposeAsync();
                }
                catch (Exception exception) when (PostgreSqlFailures.IsConnectionGone(exception))
                {
                    // The server freed the lock when it lost the connection.
                }
                await connection.DisposeAsync();
            }
        }
    }
}
