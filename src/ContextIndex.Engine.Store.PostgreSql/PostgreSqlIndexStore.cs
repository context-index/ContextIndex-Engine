// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Globalization;
using ContextIndex.Engine.Storage;
using Npgsql;

namespace ContextIndex.Engine.Store.PostgreSql;

/// <summary>
/// The index store in a schema of a PostgreSQL database, every feature <see cref="CapabilityLevel.Native"/>. The server ranks: keywords by
/// BM25 over its full-text index, vectors with the pgvector extension. Writes run one after the other, also across processes,
/// in transactions that raise the collection's generation counter. Old schemas are reset, never migrated.
/// Construction never touches the server; <see cref="IndexStoreBase.OpenAsync"/> opens or creates the schema.
/// </summary>
public sealed partial class PostgreSqlIndexStore : IndexStoreBase
{
    /// <summary>Version of the tables. An index with an older one is reset when it is opened.</summary>
    public const int SchemaVersion = 1;

    /// <summary>The schema a store uses when none is named.</summary>
    public const string DefaultSchema = "contextindex";

    private readonly NpgsqlDataSource _source;
    private readonly PostgreSqlSchema _t;
    private VectorExtension? _vector;
    private IReadOnlySet<string> _dictionaries = new HashSet<string>();

    /// <summary>
    /// Creates a store for one schema of the database. The schema belongs to this index alone; two indexes in one database use two.
    /// </summary>
    /// <param name="dataSource">
    /// The connections. The store never disposes it, and several stores can share it. A read snapshot holds one connection, and
    /// its reads use others, so the pool needs more than one.
    /// </param>
    /// <param name="schema">1 to 63 lower-case ASCII letters, digits and underscores; not starting with a digit or <c>pg_</c>.</param>
    public PostgreSqlIndexStore(NpgsqlDataSource dataSource, string schema = DefaultSchema)
    {
        ArgumentNullException.ThrowIfNull(dataSource);
        _t = new PostgreSqlSchema(schema);
        _source = dataSource;
        Schema = schema;
    }

    /// <summary>The schema of this index.</summary>
    public string Schema { get; }

    /// <summary>How long a write waits for another one before it fails with <see cref="EngineMessageCodes.StoreBusy"/>.</summary>
    public TimeSpan WriteLockTimeout
    {
        get;
        init => field = value >= TimeSpan.FromMilliseconds(1) && value.TotalMilliseconds <= int.MaxValue
            ? value
            : throw new ArgumentOutOfRangeException(nameof(value));
    } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Null (default): a vector search compares the query with every vector, and its results are exact. Otherwise
    /// <see cref="IndexStoreBase.MaintainVectorIndexAsync"/> builds an HNSW index for a model with more vectors than this, and searches
    /// use it: much faster on large indexes, but they can miss near hits. Needs pgvector 0.8 and at most 2,000 dimensions; without
    /// them the search stays exact.
    /// </summary>
    public int? ApproximateVectorSearchThreshold
    {
        get;
        init => field = value is null or >= 0 ? value : throw new ArgumentOutOfRangeException(nameof(value));
    }

    /// <inheritdoc/>
    public override StoreCapabilities Capabilities => StoreCapabilities.AllNative;

    /// <summary>For tests: runs after an open found an old or missing schema and before it takes the write lock for the reset.</summary>
    internal Func<Task>? BeforeSchemaReset { get; init; }

    // ---------------------------------------------------------------- lifecycle

    /// <inheritdoc/>
    protected override async ValueTask<StoreInfo> OpenCoreAsync(
        StoreOpenMode mode, StoreUpgradePolicy policy, CancellationToken cancellationToken)
    {
        if (_held is not null)
        {
            return await OpenSnapshotReaderAsync(cancellationToken);
        }
        await using var connection = await _source.OpenConnectionAsync(cancellationToken);
        var version = await _t.ReadVersionAsync(connection, cancellationToken);
        string? previousInstanceId = null;
        if (version is null or < SchemaVersion)
        {
            if (policy == StoreUpgradePolicy.NoUpgrades)
            {
                throw new StoreUnavailableException(new EngineMessage(
                    version is null ? EngineMessageCodes.StoreSchemaMissing : EngineMessageCodes.StoreSchemaOutdated));
            }
            if (await connection.ScalarAsync<string>("SHOW server_encoding", [], cancellationToken) != "UTF8")
            {
                throw PostgreSqlFailures.Unusable("the database encoding is not UTF8");
            }
            if (BeforeSchemaReset is not null)
            {
                await BeforeSchemaReset();
            }
            // Another store may have reset the schema since the read above: the version found under the write lock decides.
            await using var write = await BeginWriteAsync(cancellationToken);
            (version, previousInstanceId) = await _t.ResetIfOlderAsync(write.Connection, cancellationToken);
            if (version is null or < SchemaVersion)
            {
                await _t.WritePropertyAsync(write.Connection, PostgreSqlSchema.InstanceProperty, NewInstanceId(), cancellationToken);
            }
            await write.CommitAsync(cancellationToken);
        }
        if (version > SchemaVersion)
        {
            throw new StoreUnavailableException(new EngineMessage(EngineMessageCodes.StoreSchemaNewer));
        }
        _vector = await VectorExtension.FindAsync(connection, cancellationToken) ?? throw VectorExtension.Missing(null);
        _dictionaries = await TextLanguage.ReadDictionariesAsync(connection, cancellationToken);
        return new StoreInfo(await ReadFingerprintAsync(connection, cancellationToken), SchemaVersion, WasReset: version < SchemaVersion)
        {
            InstanceId = await _t.ReadPropertyAsync(connection, PostgreSqlSchema.InstanceProperty, cancellationToken),
            PreviousInstanceId = previousInstanceId,
        };
    }

    /// <summary>Native: the id in <c>store_props</c>, written when the schema is created.</summary>
    protected override async ValueTask<string> RenewInstanceIdCoreAsync(CancellationToken cancellationToken)
    {
        var id = NewInstanceId();
        await WritePropertyAsync(PostgreSqlSchema.InstanceProperty, id, cancellationToken);
        return id;
    }

    /// <inheritdoc/>
    protected override Exception? TranslateFailure(Exception exception) => PostgreSqlFailures.Translate(exception);

    /// <inheritdoc/>
    protected override async ValueTask<string?> GetFormatFingerprintCoreAsync(CancellationToken cancellationToken)
    {
        await using var read = await OpenReadAsync(cancellationToken);
        return await ReadFingerprintAsync(read.Connection, cancellationToken);
    }

    /// <inheritdoc/>
    protected override ValueTask SetFormatFingerprintCoreAsync(string fingerprint, CancellationToken cancellationToken) =>
        WritePropertyAsync(PostgreSqlSchema.FormatProperty, Sql.Encode(fingerprint), cancellationToken);

    /// <summary>Ends the open read snapshots. The data source stays open: it belongs to the host.</summary>
    protected override async ValueTask DisposeCoreAsync()
    {
        foreach (var reader in _snapshotReaders.Keys)
        {
            await reader.DisposeAsync();
        }
        if (_held is not null)
        {
            await _held.DisposeAsync();
        }
    }

    // ---------------------------------------------------------------- meta

    /// <inheritdoc/>
    protected override async ValueTask<string?> GetMetaCoreAsync(string key, CancellationToken cancellationToken)
    {
        await using var read = await OpenReadAsync(cancellationToken);
        var value = await read.Connection.ScalarAsync<string>(
            $"SELECT value FROM {_t.Meta} WHERE key = $1", [Sql.Encode(key)], cancellationToken);
        return value is null ? null : Sql.Decode(value);
    }

    /// <inheritdoc/>
    protected override async ValueTask SetMetaCoreAsync(string key, string? value, CancellationToken cancellationToken)
    {
        await using var write = await BeginWriteAsync(cancellationToken);
        if (value is null)
        {
            await write.Connection.ExecuteAsync($"DELETE FROM {_t.Meta} WHERE key = $1", [Sql.Encode(key)], cancellationToken);
        }
        else
        {
            await write.Connection.ExecuteAsync(
                $"INSERT INTO {_t.Meta}(key, value) VALUES ($1, $2) ON CONFLICT (key) DO UPDATE SET value = excluded.value",
                [Sql.Encode(key), Sql.Encode(value)], cancellationToken);
        }
        await write.CommitAsync(cancellationToken);
    }

    // ---------------------------------------------------------------- helpers

    private async Task<string?> ReadFingerprintAsync(NpgsqlConnection connection, CancellationToken cancellationToken) =>
        await _t.ReadPropertyAsync(connection, PostgreSqlSchema.FormatProperty, cancellationToken) is { } value ? Sql.Decode(value) : null;

    private async ValueTask WritePropertyAsync(string name, string value, CancellationToken cancellationToken)
    {
        await using var write = await BeginWriteAsync(cancellationToken);
        await _t.WritePropertyAsync(write.Connection, name, value, cancellationToken);
        await write.CommitAsync(cancellationToken);
    }

    /// <summary>The connection of one read: a pooled one, or one with a transaction in the state of the read snapshot.</summary>
    private async ValueTask<ReadLease> OpenReadAsync(CancellationToken cancellationToken)
    {
        if (_held is null)
        {
            return new ReadLease(await _source.OpenConnectionAsync(cancellationToken), null, null);
        }
        var (connection, transaction) = await _held.AcquireAsync(cancellationToken);
        return new ReadLease(connection, transaction, _held);
    }

    /// <summary>Opens a write transaction that holds the write lock of this index (one writer at a time in all processes).</summary>
    private async ValueTask<WriteTransaction> BeginWriteAsync(CancellationToken cancellationToken)
    {
        if (_held is not null)
        {
            throw new StoreReadOnlyException();
        }
        var connection = await _source.OpenConnectionAsync(cancellationToken);
        try
        {
            var transaction = await connection.BeginTransactionAsync(cancellationToken);
            await connection.ExecuteAsync(
                "SELECT set_config('lock_timeout', $1, true)",
                [((int)WriteLockTimeout.TotalMilliseconds).ToString(CultureInfo.InvariantCulture)], cancellationToken);
            await connection.ExecuteAsync("SELECT pg_advisory_xact_lock($1)", [_t.WriteLock], cancellationToken);
            return new WriteTransaction(connection, transaction);
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }

    private Task BumpGenerationAsync(NpgsqlConnection connection, string collectionId, CancellationToken cancellationToken) =>
        connection.ExecuteAsync(
            $"INSERT INTO {_t.Generations} AS g (collection_id, generation) VALUES ($1, 1) " +
            "ON CONFLICT (collection_id) DO UPDATE SET generation = g.generation + 1",
            [collectionId], cancellationToken);

    private readonly struct ReadLease(NpgsqlConnection connection, NpgsqlTransaction? transaction, HeldSnapshot? held) : IAsyncDisposable
    {
        public NpgsqlConnection Connection => connection;

        public async ValueTask DisposeAsync()
        {
            try
            {
                if (transaction is not null)
                {
                    await transaction.DisposeAsync();
                }
            }
            finally
            {
                await connection.DisposeAsync();
                held?.Release();
            }
        }
    }

    /// <summary>A transaction that is rolled back unless it was committed.</summary>
    private sealed class WriteTransaction(NpgsqlConnection connection, NpgsqlTransaction transaction) : IAsyncDisposable
    {
        public NpgsqlConnection Connection => connection;

        public Task CommitAsync(CancellationToken cancellationToken) => transaction.CommitAsync(cancellationToken);

        public async ValueTask DisposeAsync()
        {
            try
            {
                await transaction.DisposeAsync();
            }
            finally
            {
                await connection.DisposeAsync();
            }
        }
    }
}
