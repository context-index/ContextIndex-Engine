// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Collections.Concurrent;
using ContextIndex.Engine.Storage;
using ContextIndex.Engine.Vectors;
using Dapper;
using Microsoft.Data.Sqlite;

namespace ContextIndex.Engine.Store.Sqlite;

public sealed partial class SqliteIndexStore
{
    /// <summary>The snapshots of this store that are not disposed yet; closed with the store.</summary>
    private readonly ConcurrentDictionary<SqliteIndexStore, byte> _snapshotReaders = new();

    // Set only on the reader of a snapshot: the store it was begun on, and the transaction every read runs in.
    private readonly SqliteIndexStore? _live;
    private readonly HeldReadTransaction? _held;

    /// <summary>The reader of a read snapshot.</summary>
    private SqliteIndexStore(SqliteIndexStore live, HeldReadTransaction held)
    {
        _path = live._path;
        _live = live;
        _sealed = live._sealed;
        _held = held;
        VectorIndexOptions = live.VectorIndexOptions;
        ReadSnapshotOptions = live.ReadSnapshotOptions;
        KeywordIndex = live.KeywordIndex;
        _keywords = HasKeywordsInFile ? null : new MemoryKeywordIndex(live._readKeywordText);
        live._snapshotReaders[this] = 0;
        held.Closed = () =>
        {
            live._snapshotReaders.TryRemove(this, out _);
            TrimVectorIndexes(VectorIndexTrimReason.MemoryPressure);
            _keywords?.Dispose();
        };
    }

    /// <summary>Options of the read transactions behind read snapshots (idle time).</summary>
    public SqliteReadSnapshotOptions ReadSnapshotOptions { get; init; } = SqliteReadSnapshotOptions.Default;

    /// <summary>
    /// Native: a read transaction on a connection of its own, held until the snapshot is disposed, unused for
    /// <see cref="SqliteReadSnapshotOptions.IdleTimeout"/>, or the store is disposed. Writers are not blocked (WAL).
    /// </summary>
    protected override async ValueTask<ReadSnapshot> BeginReadSnapshotCoreAsync(string collectionId, CancellationToken cancellationToken)
    {
        if (_live is not null)
        {
            // A snapshot of a snapshot is the same state; only the outer one ends the transaction.
            var same = await ReadSnapshotStampAsync(collectionId, cancellationToken);
            return new ReadSnapshot(collectionId, same.Generation, this, ct => IsSnapshotCurrentAsync(collectionId, same, ct));
        }
        var held = await HeldReadTransaction.BeginAsync(_connectionString, _image, ConnectionSettings, ReadSnapshotOptions, cancellationToken);
        var reader = new SqliteIndexStore(this, held);
        try
        {
            // The first read of the transaction: it pins the state.
            await reader.OpenAsync(StoreOpenMode.ReadOnly, StoreUpgradePolicy.NoUpgrades, cancellationToken);
            var stamp = await reader.ReadSnapshotStampAsync(collectionId, cancellationToken);
            return new ReadSnapshot(
                collectionId, stamp.Generation, reader, ct => reader.IsSnapshotCurrentAsync(collectionId, stamp, ct), reader.DisposeAsync);
        }
        catch
        {
            await reader.DisposeAsync();
            throw;
        }
    }

    private async ValueTask<StoreInfo> OpenSnapshotReaderAsync(CancellationToken cancellationToken)
    {
        await using var lease = await OpenReadAsync(cancellationToken);
        var version = await lease.Connection.ExecuteScalarAsync<long>("PRAGMA user_version;");
        if (version != SchemaVersion)
        {
            throw new StoreUnavailableException(new EngineMessage(
                version > SchemaVersion ? EngineMessageCodes.StoreSchemaNewer : EngineMessageCodes.StoreSchemaOutdated));
        }
        return new StoreInfo(await ReadFingerprintAsync(lease.Connection, cancellationToken), SchemaVersion, WasReset: false)
        {
            InstanceId = await ReadInstanceIdAsync(lease.Connection, cancellationToken),
            IsSealed = _sealed,
        };
    }

    /// <summary>
    /// Vector search inside the snapshot. While the collection is unchanged, the live store's shared index gives the same answer
    /// and needs no extra memory; otherwise the snapshot loads an index of its own, dropped when it ends.
    /// </summary>
    private async ValueTask<IReadOnlyList<VectorHit>> SearchSnapshotAsync(
        VectorQuery query, string collectionId, CancellationToken cancellationToken)
    {
        var stamp = await ReadSnapshotStampAsync(collectionId, cancellationToken);
        if (await _live!.ReadStampAsync(collectionId, cancellationToken) == stamp)
        {
            var hits = await _live.SearchIndexAsync(query, collectionId, cancellationToken);
            if (await _live.ReadStampAsync(collectionId, cancellationToken) == stamp)
            {
                return hits;
            }
        }
        return await SearchIndexAsync(query, collectionId, cancellationToken);
    }

    private async ValueTask<bool> IsSnapshotCurrentAsync(string collectionId, Stamp stamp, CancellationToken cancellationToken)
    {
        try
        {
            return !_held!.IsClosed && await _live!.ReadStampAsync(collectionId, cancellationToken) == stamp;
        }
        catch (SqliteException exception)
        {
            throw SqliteFailures.Translate(exception)!;
        }
    }

    /// <summary>
    /// The identity of a collection's state. The generation keeps rising over a schema reset; the instance id also tells a reset by
    /// an engine version that started the counters again. Null when the file has another schema version now.
    /// </summary>
    private async ValueTask<Stamp?> ReadStampAsync(string collectionId, CancellationToken cancellationToken)
    {
        await using var lease = await OpenReadAsync(cancellationToken);
        // Version and stamp belong to one state; a held connection is inside its transaction already.
        await using var transaction = lease.IsHeld ? null : lease.Connection.BeginTransaction(deferred: true);
        if (await lease.Connection.ExecuteScalarAsync<long>("PRAGMA user_version;", transaction: transaction) != SchemaVersion)
        {
            return null;
        }
        var (instance, generation) = await SqliteFailures.StoredAsync(lease.Connection.QuerySingleAsync<(string? Instance, long Generation)>(
            new CommandDefinition(
                "SELECT (SELECT value FROM store_props WHERE name = @name), " +
                "IFNULL((SELECT generation FROM generations WHERE collection_id = @collectionId), 0);",
                new { name = SqliteSchema.InstanceProperty, collectionId }, transaction, cancellationToken: cancellationToken)));
        return new Stamp(instance, generation);
    }

    /// <summary>The stamp inside the snapshot, whose schema version was checked when its reader opened.</summary>
    private async ValueTask<Stamp> ReadSnapshotStampAsync(string collectionId, CancellationToken cancellationToken) =>
        (await ReadStampAsync(collectionId, cancellationToken))!.Value;

    private readonly record struct Stamp(string? Instance, long Generation);
}
