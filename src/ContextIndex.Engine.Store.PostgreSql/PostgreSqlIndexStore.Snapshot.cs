// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Collections.Concurrent;
using ContextIndex.Engine.Storage;

namespace ContextIndex.Engine.Store.PostgreSql;

public sealed partial class PostgreSqlIndexStore
{
    /// <summary>The snapshots of this store that are not disposed yet; closed with the store.</summary>
    private readonly ConcurrentDictionary<PostgreSqlIndexStore, byte> _snapshotReaders = new();

    // Set only on the reader of a snapshot: the store it was begun on, and the state every read sees.
    private readonly PostgreSqlIndexStore? _live;
    private readonly HeldSnapshot? _held;

    /// <summary>The reader of a read snapshot.</summary>
    private PostgreSqlIndexStore(PostgreSqlIndexStore live, HeldSnapshot held)
    {
        _source = live._source;
        _t = live._t;
        _f = live._f;
        _vector = live._vector;
        _dictionaries = live._dictionaries;
        _live = live;
        _held = held;
        Schema = live.Schema;
        ApproximateVectorSearchThreshold = live.ApproximateVectorSearchThreshold;
        ReadSnapshotOptions = live.ReadSnapshotOptions;
        live._snapshotReaders[this] = 0;
        held.Closed = () => live._snapshotReaders.TryRemove(this, out _);
    }

    /// <summary>Options of the read transactions behind read snapshots (idle time).</summary>
    public PostgreSqlReadSnapshotOptions ReadSnapshotOptions { get; init; } = PostgreSqlReadSnapshotOptions.Default;

    /// <summary>
    /// Native: a REPEATABLE READ transaction on a connection of its own, held until the snapshot is disposed, unused for
    /// <see cref="PostgreSqlReadSnapshotOptions.IdleTimeout"/>, or the store is disposed. Writers are not blocked.
    /// </summary>
    protected override async ValueTask<ReadSnapshot> BeginReadSnapshotCoreAsync(string collectionId, CancellationToken cancellationToken)
    {
        if (_live is not null)
        {
            // A snapshot of a snapshot is the same state; only the outer one ends the transaction.
            var same = await ReadStampAsync(collectionId, cancellationToken);
            return new ReadSnapshot(collectionId, same.Generation, this, ct => IsSnapshotCurrentAsync(collectionId, same, ct));
        }
        var held = await HeldSnapshot.BeginAsync(_source, ReadSnapshotOptions, cancellationToken);
        var reader = new PostgreSqlIndexStore(this, held);
        try
        {
            await reader.OpenAsync(StoreOpenMode.ReadOnly, StoreUpgradePolicy.NoUpgrades, cancellationToken);
            var stamp = await reader.ReadStampAsync(collectionId, cancellationToken);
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
        await using var read = await OpenReadAsync(cancellationToken);
        var version = await _t.ReadVersionAsync(read.Connection, cancellationToken);
        if (version != SchemaVersion)
        {
            throw new StoreUnavailableException(new EngineMessage(
                version > SchemaVersion ? EngineMessageCodes.StoreSchemaNewer : EngineMessageCodes.StoreSchemaOutdated));
        }
        return new StoreInfo(await ReadFingerprintAsync(read.Connection, cancellationToken), SchemaVersion, WasReset: false)
        {
            InstanceId = await _t.ReadPropertyAsync(read.Connection, PostgreSqlSchema.InstanceProperty, cancellationToken),
        };
    }

    private ValueTask<bool> IsSnapshotCurrentAsync(string collectionId, Stamp stamp, CancellationToken cancellationToken) =>
        PostgreSqlFailures.GuardAsync(async () =>
            !_held!.IsClosed && await _live!.ReadStampAsync(collectionId, cancellationToken) == stamp);

    /// <summary>
    /// The identity of a collection's state, read in one statement. The generation keeps rising over a schema reset, the instance id
    /// changes with it, and the version changes when a newer engine takes over.
    /// </summary>
    private async ValueTask<Stamp> ReadStampAsync(string collectionId, CancellationToken cancellationToken)
    {
        await using var read = await OpenReadAsync(cancellationToken);
        await using var command = read.Connection.Command(
            $"SELECT (SELECT value FROM {_t.Props} WHERE name = $1), (SELECT value FROM {_t.Props} WHERE name = $2), " +
            $"coalesce((SELECT generation FROM {_t.Generations} WHERE collection_id = $3), 0)",
            PostgreSqlSchema.VersionProperty, PostgreSqlSchema.InstanceProperty, collectionId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        await reader.ReadAsync(cancellationToken);
        return new Stamp(reader.GetText(0), reader.GetText(1), reader.GetInt64(2));
    }

    private readonly record struct Stamp(string? Version, string? Instance, long Generation);
}
