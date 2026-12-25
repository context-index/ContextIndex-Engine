// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Globalization;
using ContextIndex.Engine.Runs;
using ContextIndex.Engine.Searching;
using ContextIndex.Engine.Storage;
using ContextIndex.Engine.Testing;
using Npgsql;

namespace ContextIndex.Engine.Store.PostgreSql.Tests;

/// <summary>Creates stores in the test database; the same storage name is the same schema, dropped at the end.</summary>
public sealed class PostgreSqlStoreFactory : IStoreFactory
{
    private readonly string _prefix = "t" + Guid.NewGuid().ToString("N")[..16] + "_";
    private readonly HashSet<string> _schemas = new(StringComparer.Ordinal);

    /// <summary>The schema of a storage name.</summary>
    public string SchemaOf(string storage)
    {
        var schema = _prefix + storage.Replace('-', '_').ToLowerInvariant();
        lock (_schemas)
        {
            _schemas.Add(schema);
        }
        return schema;
    }

    public IndexStoreBase Create(string storage) => new PostgreSqlIndexStore(PostgreSqlTestServer.DataSource, SchemaOf(storage));

    public async ValueTask<bool> MarkSchemaOutdatedAsync(string storage, CancellationToken cancellationToken)
    {
        await SetSchemaVersionAsync(storage, PostgreSqlIndexStore.SchemaVersion - 1, cancellationToken);
        return true;
    }

    public Task SetSchemaVersionAsync(string storage, int version, CancellationToken cancellationToken) => ExecuteAsync(
        $"UPDATE {SchemaOf(storage)}.store_props SET value = '{version.ToString(CultureInfo.InvariantCulture)}' WHERE name = 'schema_version'",
        cancellationToken);

    public static async Task ExecuteAsync(string sql, CancellationToken cancellationToken)
    {
        await using var command = PostgreSqlTestServer.DataSource.CreateCommand(sql);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public static async Task<T?> ScalarAsync<T>(string sql, CancellationToken cancellationToken)
    {
        await using var command = PostgreSqlTestServer.DataSource.CreateCommand(sql);
        return await command.ExecuteScalarAsync(cancellationToken) is T value ? value : default;
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var schema in _schemas)
        {
            try
            {
                await ExecuteAsync($"SET client_min_messages = warning; DROP SCHEMA IF EXISTS {schema} CASCADE", CancellationToken.None);
            }
            catch (Exception exception) when (exception is NpgsqlException || exception.GetType().Name == "SkipException")
            {
                // The whole database is dropped at the end of the run; without a server there is nothing to drop.
            }
        }
    }
}

public sealed class PostgreSqlStoreRequiredContractTests : RequiredStoreContractTests<PostgreSqlStoreFactory>;

/// <summary>The tests that measure the memory of the process run alone.</summary>
[CollectionDefinition(nameof(MemoryMeasurement), DisableParallelization = true)]
public sealed class MemoryMeasurement;

[Collection(nameof(MemoryMeasurement))]
public sealed class PostgreSqlStoreOptionalContractTests : OptionalStoreContractTests<PostgreSqlStoreFactory>;

/// <summary>Creates <see cref="CallCountingIndexStore"/> decorators over PostgreSQL stores (decorators keep the contract).</summary>
public sealed class DecoratedPostgreSqlStoreFactory : IStoreFactory
{
    private readonly PostgreSqlStoreFactory _inner = new();

    public IndexStoreBase Create(string storage) => new CallCountingIndexStore(_inner.Create(storage));

    public ValueTask<bool> MarkSchemaOutdatedAsync(string storage, CancellationToken cancellationToken) =>
        _inner.MarkSchemaOutdatedAsync(storage, cancellationToken);

    public ValueTask DisposeAsync() => _inner.DisposeAsync();
}

public sealed class DecoratedPostgreSqlStoreRequiredContractTests : RequiredStoreContractTests<DecoratedPostgreSqlStoreFactory>;

[Collection(nameof(MemoryMeasurement))]
public sealed class DecoratedPostgreSqlStoreOptionalContractTests : OptionalStoreContractTests<DecoratedPostgreSqlStoreFactory>;

/// <summary>Hybrid search with the store's full-text and vector search.</summary>
public sealed class PostgreSqlHybridSearchTests : HybridSearchTests<PostgreSqlStoreFactory>;

/// <summary>The facade over PostgreSQL schemas.</summary>
public sealed class PostgreSqlIndexEngineTests : IndexEngineTests<PostgreSqlStoreFactory>;

/// <summary>The event sink receives no content over PostgreSQL schemas.</summary>
public sealed class PostgreSqlEventContentTests : EventContentTests<PostgreSqlStoreFactory>;

/// <summary>Index runs over PostgreSQL schemas.</summary>
public sealed class PostgreSqlIndexPipelineTests : IndexPipelineTests<PostgreSqlStoreFactory>;

/// <summary>Paged sources over PostgreSQL schemas.</summary>
public sealed class PostgreSqlPagedSourceTests : PagedSourceTests<PostgreSqlStoreFactory>;

/// <summary>Builder, rebuild and swap over PostgreSQL schemas.</summary>
public sealed class PostgreSqlRebuildTests : RebuildTests<PostgreSqlStoreFactory>;

public sealed class PostgreSqlStoreSetTests : StoreSetTests<PostgreSqlStoreFactory>
{
    protected override bool RanksVectorsInMemory => false;
}

public sealed class PostgreSqlRankingQualityTests : RankingQualityTests<PostgreSqlStoreFactory>;

/// <summary>Creates journals in the test database; the same storage name is the same schema.</summary>
public sealed class PostgreSqlRunJournalFactory : IRunJournalFactory
{
    private readonly PostgreSqlStoreFactory _schemas = new();

    public IRunJournal Create(string storage) => new PostgreSqlRunJournal(PostgreSqlTestServer.DataSource, _schemas.SchemaOf(storage));

    public ValueTask DisposeAsync() => _schemas.DisposeAsync();
}

public sealed class PostgreSqlRunJournalContractTests : RunJournalContractTests<PostgreSqlRunJournalFactory>;
