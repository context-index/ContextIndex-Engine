// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using ContextIndex.Engine.Storage;
using ContextIndex.Engine.Vectors;
using Dapper;
using Microsoft.Data.Sqlite;

namespace ContextIndex.Engine.Store.Sqlite;

/// <summary>
/// The reference index store: one SQLite file, every member of <see cref="IndexStoreBase"/> implemented and every
/// feature <see cref="CapabilityLevel.Native"/>. Keys are stored as TEXT with the BINARY collation (ordinal, never normalised).
/// Writes run in IMMEDIATE transactions that also raise the collection's generation counter. A file of an older version or layout is
/// converted in place when it is opened with <see cref="StoreUpgradePolicy.AllowUpgrades"/> (<see cref="StoreInfo.UpgradedFromSchemaVersion"/>).
/// Construction never touches the file; <see cref="IndexStoreBase.OpenAsync"/> opens or creates it.
/// </summary>
public sealed partial class SqliteIndexStore : IndexStoreBase
{
    /// <summary>
    /// Schema version in <c>PRAGMA user_version</c>. Older files are converted in place; a change of the version comes with such a
    /// conversion. Version 2: chunk ids are AUTOINCREMENT (never reused, which the incremental vector refresh relies on). Files created after
    /// 0.1.0-preview.6 keep vectors and keyword index more compactly under the same version, and older files are converted to that layout.
    /// </summary>
    public const int SchemaVersion = 2;

    private const string FormatFingerprintProperty = "format_fingerprint";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.General);

    /// <summary>
    /// One gate per open file, so concurrent opens of the same file serialize their version check and shrink recovery. Keyed on the
    /// resolved path (case-insensitively on Windows and macOS, as <see cref="ContextIndex.Engine.Files.RealPath"/> compares there too), not
    /// the raw one a caller passed: two opens of the same file under different spellings (relative vs absolute, "." segments, letter case)
    /// must still share the one gate, or each gets a semaphore of its own and races exactly as before R11e.
    /// </summary>
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> UpgradeGates = new(
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

    private static SemaphoreSlim UpgradeGate(string path) =>
        // Empty: an edition read from a stream, which has no file to resolve; every such store already shared the one gate before this.
        UpgradeGates.GetOrAdd(path.Length == 0 ? path : Path.GetFullPath(path), static _ => new SemaphoreSlim(1, 1));

    private readonly string _path;
    private readonly ConcurrentDictionary<(string Collection, string Model), InMemoryVectorIndex> _vectorIndexes = new();
    private string _connectionString = string.Empty;

    /// <summary>Creates a store for a database file. The file is opened or created by <see cref="IndexStoreBase.OpenAsync"/>.</summary>
    public SqliteIndexStore(string databasePath)
    {
        ArgumentException.ThrowIfNullOrEmpty(databasePath);
        _path = databasePath;
    }

    /// <summary>The file; empty when the store reads an edition from a stream.</summary>
    public string DatabasePath => _path;

    /// <summary>Options of the in-memory vector indexes behind native vector search (re-ranking, idle time).</summary>
    public InMemoryVectorIndexOptions VectorIndexOptions { get; init; } = InMemoryVectorIndexOptions.Default;

    /// <summary>
    /// Releases the memory of the in-memory vector indexes for <paramref name="reason"/> (idle or memory pressure);
    /// the next vector search loads again. Returns the number of indexes that unloaded.
    /// </summary>
    public int TrimVectorIndexes(VectorIndexTrimReason reason) => _vectorIndexes.Values.Count(index => index.Trim(reason));

    /// <inheritdoc/>
    public override StoreCapabilities Capabilities => StoreCapabilities.AllNative;

    /// <summary>For tests: runs after an open found an old or missing schema and before it takes the write lock to update it.</summary>
    internal Func<Task>? BeforeSchemaReset { get; init; }

    /// <summary>For tests: runs when an open has converted an older file and not yet committed it.</summary>
    internal Func<Task>? BeforeUpgradeCommit { get; init; }

    /// <summary>For tests: runs after a shrink (conversion or schema upgrade) is committed and before the recovery <c>VACUUM</c> that follows it.</summary>
    internal Func<Task>? BeforeShrinkVacuum { get; init; }

    // ---------------------------------------------------------------- lifecycle

    /// <inheritdoc/>
    protected override async ValueTask<StoreInfo> OpenCoreAsync(
        StoreOpenMode mode, StoreUpgradePolicy policy, CancellationToken cancellationToken)
    {
        if (_held is not null)
        {
            return await OpenSnapshotReaderAsync(cancellationToken);
        }
        _mayUpgrade = policy == StoreUpgradePolicy.AllowUpgrades;
        var exists = _openEdition is not null || _verified || File.Exists(_path);
        if (!exists && (mode == StoreOpenMode.ReadOnly || policy == StoreUpgradePolicy.NoUpgrades))
        {
            throw new StoreUnavailableException(new EngineMessage(EngineMessageCodes.StoreSchemaMissing));
        }
        _sealed = _openEdition is not null || _verified || (exists && await EditionSeal.IsSealedAsync(_path, cancellationToken));
        if (AfterSealCheck is not null)
        {
            await AfterSealCheck();
        }
        _connectionString = _sealed ? await OpenEditionAsync(mode == StoreOpenMode.ReadOnly, cancellationToken) : new SqliteConnectionStringBuilder
        {
            DataSource = _path,
            Mode = mode == StoreOpenMode.ReadOnly
                ? SqliteOpenMode.ReadOnly
                : exists ? SqliteOpenMode.ReadWrite : SqliteOpenMode.ReadWriteCreate,
            Pooling = true,
            DefaultTimeout = (int)EditionSeal.LockWait.TotalSeconds,
        }.ToString();

        await using var connection = await OpenConnectionAsync(cancellationToken);
        // The seal was read from the path, and SQLite opened the path again: the seal of what is open now decides, before anything is written.
        if (_image is null && await connection.ExecuteScalarAsync<long>("PRAGMA application_id;") == EditionSeal.ApplicationId != _sealed)
        {
            throw new StoreUnavailableException(new EngineMessage(
                _sealed ? EngineMessageCodes.StoreNotSealed : EngineMessageCodes.StoreSealed));
        }
        var version = await connection.ExecuteScalarAsync<long>("PRAGMA user_version;");
        string? previousInstanceId = null;
        int? upgradedFrom = null;
        var wasReset = false;
        if (version < SchemaVersion)
        {
            if (policy == StoreUpgradePolicy.NoUpgrades)
            {
                throw new StoreUnavailableException(new EngineMessage(
                    version == 0 ? EngineMessageCodes.StoreSchemaMissing : EngineMessageCodes.StoreSchemaOutdated));
            }
            // Outside the gate below: a host may use this to open another store of the same file while this one is still working
            // out whether to reset it (SqliteIndexStoreTests: stores racing to reset a file together wait for each other here).
            if (BeforeSchemaReset is not null)
            {
                await BeforeSchemaReset();
            }
        }
        // Serializes, per file and within this process, the version update through the shrink recovery below. Without it, a store
        // that only recovers another store's just-committed, not-yet-vacuumed shrink marker (R11e) can see that marker before the
        // genuine upgrader clears it and wrongly also report UpgradedFromSchemaVersion for the same event, on top of the genuine
        // upgrader's own, correct report. BeforeSchemaReset above stays outside it, or a store it opens on the same file would
        // deadlock waiting for this very gate.
        // ponytail: in-process only; concurrent opens from separate processes can still race on the marker the same way.
        var upgradeGate = UpgradeGate(_path);
        await upgradeGate.WaitAsync(cancellationToken);
        try
        {
            if (version < SchemaVersion)
            {
                // Another store may have updated the file since the read above: the version found under the write lock decides.
                var update = await SqliteSchema.UpdateIfOlderAsync(
                    connection, BeforeReset is null ? null : found => OfferOldContentAsync(found, cancellationToken), BeforeUpgradeCommit,
                    cancellationToken);
                (version, previousInstanceId) = (update.Found, update.PreviousInstanceId);
                upgradedFrom = update.Upgraded ? (int)update.Found : null;
                wasReset = !update.Upgraded && update.Found != 0 && update.Found < SchemaVersion;
            }
            if (version > SchemaVersion)
            {
                throw new StoreUnavailableException(new EngineMessage(EngineMessageCodes.StoreSchemaNewer));
            }
            // An edition may come from elsewhere; the host may have checked nothing.
            if (_sealed && !await SqliteSchema.IsUnchangedAsync(connection, cancellationToken))
            {
                throw new StoreFailureException(new EngineMessage(EngineMessageCodes.StoreDamaged));
            }
            await PrepareKeywordIndexAsync(connection, mode, policy, cancellationToken);
            // A sealed edition is never written; its signature covers the layout it has.
            if (mode == StoreOpenMode.ReadWrite && _mayUpgrade && !_sealed)
            {
                var compacted = await SqliteSchema.TryCompactAsync(connection, BeforeUpgradeCommit, BeforeShrinkVacuum, cancellationToken);
                if (compacted is not null)
                {
                    upgradedFrom ??= (int)compacted;
                }
            }
        }
        finally
        {
            upgradeGate.Release();
        }
        if (mode == StoreOpenMode.ReadWrite)
        {
            // Files written before the id existed have none. Another store may add it at the same moment: the first one wins.
            await connection.ExecuteAsync(new CommandDefinition(
                "INSERT INTO store_props(name, value) SELECT @name, @value " +
                "WHERE NOT EXISTS (SELECT 1 FROM store_props WHERE name = @name) ON CONFLICT(name) DO NOTHING;",
                new { name = SqliteSchema.InstanceProperty, value = NewInstanceId() }, cancellationToken: cancellationToken));
        }
        var info = new StoreInfo(await ReadFingerprintAsync(connection, cancellationToken), SchemaVersion, wasReset)
        {
            InstanceId = await ReadInstanceIdAsync(connection, cancellationToken),
            PreviousInstanceId = previousInstanceId,
            IsSealed = _sealed,
            UpgradedFromSchemaVersion = upgradedFrom,
        };
        if (!HasKeywordsInFile)
        {
            _keywords = new MemoryKeywordIndex(_readKeywordText);
            if (!_loadsKeywordsLater)
            {
                await _keywords.LoadAsync(connection, cancellationToken);
            }
        }
        return info;
    }

    private async Task OfferOldContentAsync(long version, CancellationToken cancellationToken)
    {
        var old = new SqliteOutdatedIndex(Path.GetFullPath(_path), version);
        try
        {
            await BeforeReset!(old, cancellationToken);
        }
        finally
        {
            old.End();
        }
    }

    /// <summary>Native: the id in <c>store_props</c>, written when the schema is created.</summary>
    protected override async ValueTask<string> RenewInstanceIdCoreAsync(CancellationToken cancellationToken)
    {
        var id = NewInstanceId();
        await using var connection = await OpenConnectionAsync(cancellationToken);
        await connection.ExecuteAsync(new CommandDefinition(
            "INSERT INTO store_props(name, value) VALUES(@name, @value) ON CONFLICT(name) DO UPDATE SET value = excluded.value;",
            new { name = SqliteSchema.InstanceProperty, value = id }, cancellationToken: cancellationToken));
        return id;
    }

    /// <inheritdoc/>
    protected override Exception? TranslateFailure(Exception exception) => SqliteFailures.Translate(exception);

    private static Task<string?> ReadInstanceIdAsync(SqliteConnection connection, CancellationToken cancellationToken) =>
        connection.ExecuteScalarAsync<string?>(new CommandDefinition(
            "SELECT value FROM store_props WHERE name = @name;", new { name = SqliteSchema.InstanceProperty },
            cancellationToken: cancellationToken));

    /// <inheritdoc/>
    protected override async ValueTask<string?> GetFormatFingerprintCoreAsync(CancellationToken cancellationToken)
    {
        await using var lease = await OpenReadAsync(cancellationToken);
        var connection = lease.Connection;
        return await ReadFingerprintAsync(connection, cancellationToken);
    }

    private static Task<string?> ReadFingerprintAsync(SqliteConnection connection, CancellationToken cancellationToken) =>
        connection.ExecuteScalarAsync<string?>(new CommandDefinition(
            "SELECT value FROM store_props WHERE name = @name;", new { name = FormatFingerprintProperty },
            cancellationToken: cancellationToken));

    /// <inheritdoc/>
    protected override async ValueTask SetFormatFingerprintCoreAsync(string fingerprint, CancellationToken cancellationToken)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken);
        await connection.ExecuteAsync(new CommandDefinition(
            "INSERT INTO store_props(name, value) VALUES(@name, @value) ON CONFLICT(name) DO UPDATE SET value = excluded.value;",
            new { name = FormatFingerprintProperty, value = fingerprint }, cancellationToken: cancellationToken));
    }

    /// <inheritdoc/>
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
        foreach (var index in _vectorIndexes.Values)
        {
            index.Dispose();
        }
        _vectorIndexes.Clear();
        _keywords?.Dispose();
        if (_connectionString.Length > 0)
        {
            using var connection = new SqliteConnection(_connectionString);
            SqliteConnection.ClearPool(connection);
        }
        _image?.Release();
        _image = null;
    }

    // ---------------------------------------------------------------- meta

    /// <inheritdoc/>
    protected override async ValueTask<string?> GetMetaCoreAsync(string key, CancellationToken cancellationToken)
    {
        await using var lease = await OpenReadAsync(cancellationToken);
        var connection = lease.Connection;
        return await connection.ExecuteScalarAsync<string?>(
            new CommandDefinition("SELECT value FROM meta WHERE key = @key;", new { key }, cancellationToken: cancellationToken));
    }

    /// <inheritdoc/>
    protected override async ValueTask SetMetaCoreAsync(string key, string? value, CancellationToken cancellationToken)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken);
        var sql = value is null
            ? "DELETE FROM meta WHERE key = @key;"
            : "INSERT INTO meta(key, value) VALUES(@key, @value) ON CONFLICT(key) DO UPDATE SET value = excluded.value;";
        await connection.ExecuteAsync(new CommandDefinition(sql, new { key, value }, cancellationToken: cancellationToken));
    }

    // ---------------------------------------------------------------- helpers

    /// <summary>
    /// The connection of one read: a pooled one, or the held one of a read snapshot. Never hold a lease while calling the caller's
    /// code or another read member: the held connection serves one read at a time.
    /// </summary>
    private async ValueTask<ReadLease> OpenReadAsync(CancellationToken cancellationToken) => _held is null
        ? new ReadLease(await OpenConnectionAsync(cancellationToken), null, _image)
        : new ReadLease(await _held.AcquireAsync(cancellationToken), _held, null);

    private async ValueTask<SqliteConnection> OpenConnectionAsync(CancellationToken cancellationToken)
    {
        if (_held is not null)
        {
            throw new StoreReadOnlyException();
        }
        var connection = new SqliteConnection(_connectionString);
        try
        {
            await connection.OpenAsync(cancellationToken);
            _image?.Attach(connection);
            if (ConnectionSettings is { Length: > 0 } settings)
            {
                await connection.ExecuteAsync(new CommandDefinition(settings, cancellationToken: cancellationToken));
            }
            return connection;
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }

    /// <summary>
    /// Opens a connection with an IMMEDIATE transaction (one writer at a time). Commit and raise the generation through
    /// <see cref="FactWriter"/>.
    /// </summary>
    private async ValueTask<(SqliteConnection Connection, SqliteTransaction Transaction, FactWriter Facts)> BeginWriteAsync(
        CancellationToken cancellationToken)
    {
        var connection = await OpenConnectionAsync(cancellationToken);
        try
        {
            var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken);
            return (connection, transaction, await FactWriter.BeginAsync(this, connection, transaction, cancellationToken));
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }

    private static string SourceText(Guid sourceId) => sourceId.ToString("D", CultureInfo.InvariantCulture);

    private static Guid ParseSource(string value) => SqliteFailures.Stored(value, static value => Guid.ParseExact(value, "D"));

    private static SqliteCommand Command(SqliteConnection connection, string sql, SqliteTransaction? transaction = null)
    {
        var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Transaction = transaction;
        return command;
    }

    /// <summary>Adds <c>@{prefix}0..n</c> parameters and returns the SQL list "(@p0, @p1, ...)".</summary>
    private static string AddList<T>(SqliteCommand command, string prefix, IEnumerable<T> values, Func<T, object> convert)
    {
        var names = new List<string>();
        foreach (var value in values)
        {
            var name = "@" + prefix + names.Count.ToString(CultureInfo.InvariantCulture);
            command.Parameters.AddWithValue(name, convert(value));
            names.Add(name);
        }
        return "(" + string.Join(", ", names) + ")";
    }

    /// <summary>Fills the connection's temporary key table with <paramref name="keys"/>.</summary>
    private static async Task FillKeyTableAsync(
        SqliteConnection connection, SqliteTransaction transaction, IEnumerable<string> keys, CancellationToken cancellationToken)
    {
        await connection.ExecuteAsync(
            "CREATE TEMP TABLE IF NOT EXISTS work_keys(k TEXT PRIMARY KEY) WITHOUT ROWID; DELETE FROM temp.work_keys;",
            transaction: transaction);
        await using var insert = Command(connection, "INSERT OR IGNORE INTO temp.work_keys(k) VALUES(@k);", transaction);
        var parameter = insert.Parameters.Add("@k", SqliteType.Text);
        foreach (var key in keys)
        {
            cancellationToken.ThrowIfCancellationRequested();
            parameter.Value = key;
            await insert.ExecuteNonQueryAsync(cancellationToken);
        }
    }

    /// <summary>
    /// Deletes the documents matching <paramref name="where"/> with their chunks, search rows, vectors and facts. Returns the count.
    /// </summary>
    private async Task<int> DeleteDocumentsWhereAsync(
        SqliteConnection connection, SqliteTransaction transaction, FactWriter facts, string where, object parameters)
    {
        await connection.ExecuteAsync("DROP TABLE IF EXISTS temp.doomed;", transaction: transaction);
        await connection.ExecuteAsync(
            $"CREATE TEMP TABLE doomed AS SELECT id FROM documents WHERE {where};", parameters, transaction);
        const string chunkIds = "SELECT c.id FROM chunks c WHERE c.document_id IN (SELECT id FROM temp.doomed)";
        await connection.ExecuteAsync($"DELETE FROM embeddings WHERE chunk_id IN ({chunkIds});", transaction: transaction);
        if (HasKeywordsInFile)
        {
            await connection.ExecuteAsync($"DELETE FROM chunks_fts WHERE rowid IN ({chunkIds});", transaction: transaction);
        }
        await connection.ExecuteAsync("DELETE FROM chunks WHERE document_id IN (SELECT id FROM temp.doomed);", transaction: transaction);
        await facts.DeleteDoomedAsync();
        var deleted = await connection.ExecuteAsync(
            "DELETE FROM documents WHERE id IN (SELECT id FROM temp.doomed);", transaction: transaction);
        await connection.ExecuteAsync("DROP TABLE temp.doomed;", transaction: transaction);
        return deleted;
    }

    private readonly struct ReadLease(SqliteConnection connection, HeldReadTransaction? held, EditionImage? image) : IAsyncDisposable
    {
        public SqliteConnection Connection => connection;

        public bool IsHeld => held is not null;

        public async ValueTask DisposeAsync()
        {
            if (held is null)
            {
                await connection.DisposeAsync();
                GC.KeepAlive(image);
                return;
            }
            held.Release();
        }
    }

    private void DropVectorIndexes(string collectionId)
    {
        foreach (var key in _vectorIndexes.Keys.Where(key => key.Collection == collectionId).ToArray())
        {
            if (_vectorIndexes.TryRemove(key, out var index))
            {
                index.Dispose();
            }
        }
    }
}
