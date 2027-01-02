// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using Dapper;
using Microsoft.Data.Sqlite;

namespace ContextIndex.Engine.Store.Sqlite;

/// <summary>A database file with tables that do not belong to the index: the run journal and the conversations. The tables are created on first use.</summary>
internal sealed class SqliteSideFile
{
    private readonly string _connectionString;
    private readonly string _createTables;
    private readonly Func<SqliteConnection, CancellationToken, Task>? _migrate;
    private readonly SemaphoreSlim _createGate = new(1, 1);
    private volatile bool _created;

    /// <param name="databasePath">Path of the database file.</param>
    /// <param name="createTables">Run once per process, on first use, before <paramref name="migrate"/>.</param>
    /// <param name="migrate">
    /// Run once per process, right after <paramref name="createTables"/>; adds a column an older version of the file does not yet have. Null: none
    /// is needed.
    /// </param>
    public SqliteSideFile(string databasePath, string createTables, Func<SqliteConnection, CancellationToken, Task>? migrate = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(databasePath);
        DatabasePath = databasePath;
        _createTables = createTables;
        _migrate = migrate;
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath, Pooling = true, DefaultTimeout = (int)EditionSeal.LockWait.TotalSeconds,
        }.ToString();
    }

    public string DatabasePath { get; }

    /// <summary>Runs an operation on an open connection; an SQLite error gets a code of the engine.</summary>
    public async ValueTask<T> RunAsync<T>(Func<SqliteConnection, Task<T>> operation, CancellationToken cancellationToken)
    {
        try
        {
            await using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync(cancellationToken);
            if (!_created)
            {
                await CreateAsync(connection, cancellationToken);
            }
            return await operation(connection);
        }
        catch (SqliteException exception)
        {
            throw SqliteFailures.Translate(exception)!;
        }
    }

    /// <summary>Closes the pooled connections, so that the file can be moved or deleted.</summary>
    public void Release()
    {
        using var connection = new SqliteConnection(_connectionString);
        SqliteConnection.ClearPool(connection);
    }

    private async Task CreateAsync(SqliteConnection connection, CancellationToken cancellationToken)
    {
        await _createGate.WaitAsync(cancellationToken);
        try
        {
            if (!_created)
            {
                await connection.ExecuteAsync(new CommandDefinition(
                    "PRAGMA journal_mode = WAL; " + _createTables, cancellationToken: cancellationToken));
                if (_migrate is not null)
                {
                    await _migrate(connection, cancellationToken);
                }
                _created = true;
            }
        }
        finally
        {
            _createGate.Release();
        }
    }
}
