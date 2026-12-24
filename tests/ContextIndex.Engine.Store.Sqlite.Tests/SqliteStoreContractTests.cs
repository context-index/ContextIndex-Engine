// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Storage;
using ContextIndex.Engine.Testing;
using Microsoft.Data.Sqlite;

namespace ContextIndex.Engine.Store.Sqlite.Tests;

/// <summary>Creates <see cref="SqliteIndexStore"/>s in a temporary folder; the same storage name is the same file.</summary>
public sealed class SqliteStoreFactory : IStoreFactory
{
    public SqliteStoreFactory()
    {
        Directory = Path.Combine(Path.GetTempPath(), "contextindex-engine-tests", Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(Directory);
    }

    public string Directory { get; }

    public string PathOf(string storage) => Path.Combine(Directory, storage + ".db");

    public IndexStoreBase Create(string storage) => new SqliteIndexStore(PathOf(storage));

    /// <summary>
    /// Turns a file into one of an older version that the engine cannot convert, so that it has to reset it: a column that the conversion
    /// copies has another name.
    /// </summary>
    public static string MakeUnconvertible { get; } =
        $"PRAGMA user_version = {SqliteIndexStore.SchemaVersion - 1}; ALTER TABLE graph_edges RENAME COLUMN kind TO unknown;";

    public async ValueTask<bool> MarkSchemaOutdatedAsync(string storage, CancellationToken cancellationToken)
    {
        await using var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder { DataSource = PathOf(storage), Pooling = false }.ToString());
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = MakeUnconvertible;
        await command.ExecuteNonQueryAsync(cancellationToken);
        return true;
    }

    public ValueTask DisposeAsync()
    {
        if (!RequiresNativeAttribute.MissingHere("SQLite"))
        {
            SqliteConnection.ClearAllPools();
        }
        try
        {
            System.IO.Directory.Delete(Directory, recursive: true);
        }
        catch (IOException)
        {
            // A file still held by a pooled connection on Windows: the temp folder is cleaned up later.
        }
        return ValueTask.CompletedTask;
    }
}

[RequiresNative("SQLite")]
public sealed class SqliteStoreRequiredContractTests : RequiredStoreContractTests<SqliteStoreFactory>;

[RequiresNative("SQLite")]
[Collection(nameof(MemoryMeasurement))]
public sealed class SqliteStoreOptionalContractTests : OptionalStoreContractTests<SqliteStoreFactory>;

/// <summary>Creates <see cref="CallCountingIndexStore"/> decorators over SQLite stores (decorators keep the contract).</summary>
public sealed class DecoratedSqliteStoreFactory : IStoreFactory
{
    private readonly SqliteStoreFactory _inner = new();

    public IndexStoreBase Create(string storage) => new CallCountingIndexStore(_inner.Create(storage));

    public ValueTask<bool> MarkSchemaOutdatedAsync(string storage, CancellationToken cancellationToken) =>
        _inner.MarkSchemaOutdatedAsync(storage, cancellationToken);

    public ValueTask DisposeAsync() => _inner.DisposeAsync();
}

[RequiresNative("SQLite")]
public sealed class DecoratedSqliteStoreRequiredContractTests : RequiredStoreContractTests<DecoratedSqliteStoreFactory>;

[RequiresNative("SQLite")]
[Collection(nameof(MemoryMeasurement))]
public sealed class DecoratedSqliteStoreOptionalContractTests : OptionalStoreContractTests<DecoratedSqliteStoreFactory>;
