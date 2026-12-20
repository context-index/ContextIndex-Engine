// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Storage;
using ContextIndex.Engine.Testing;
using ContextIndex.Engine.Vectors;
using Microsoft.Data.Sqlite;

namespace ContextIndex.Engine.Store.Sqlite.Tests;

/// <summary>What the SQLite store's read snapshots do beyond the contract: the held transaction, its idle time, vector memory.</summary>
[RequiresNative("SQLite")]
public sealed class SqliteReadSnapshotTests : IAsyncDisposable
{
    private static readonly Guid Source = Guid.Parse("d7e1a3b5-2c4f-4e6a-9b8d-1f0e2d3c4b01");
    private static readonly float[] QueryVector = [1, 0, 0, 0];
    private readonly SqliteStoreFactory _factory = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_transaction_is_held_until_dispose()
    {
        await using var store = await OpenAsync("held");
        await WriteAsync(store, "a");
        var snapshot = await store.BeginReadSnapshotAsync("c", Ct);
        await WriteAsync(store, "b");
        Assert.False(await CanResetLogAsync(store.DatabasePath));
        await snapshot.DisposeAsync();
        Assert.True(await CanResetLogAsync(store.DatabasePath));
    }

    [Fact]
    public async Task Disposing_the_store_ends_its_snapshots_and_releases_the_file()
    {
        var store = await OpenAsync("store-disposed");
        await WriteAsync(store, "a");
        var snapshot = await store.BeginReadSnapshotAsync("c", Ct);
        await store.DisposeAsync();
        Assert.False(await snapshot.IsCurrentAsync(Ct));
        await Assert.ThrowsAsync<ObjectDisposedException>(async () => await snapshot.Reader.FindDocumentAsync("c", Source, "a", Ct));
        await snapshot.DisposeAsync();
        File.Delete(store.DatabasePath);
        Assert.False(File.Exists(store.DatabasePath));
    }

    [Fact]
    public async Task An_unused_snapshot_is_closed_after_the_idle_time_and_every_read_restarts_it()
    {
        var time = new ManualTime();
        await using var store = await OpenAsync("idle", time);
        await WriteAsync(store, "a");
        await using var snapshot = await store.BeginReadSnapshotAsync("c", Ct);
        await WriteAsync(store, "b");

        time.Advance(TimeSpan.FromSeconds(50));
        Assert.Null(await snapshot.Reader.FindDocumentAsync("c", Source, "b", Ct));
        time.Advance(TimeSpan.FromSeconds(50));
        Assert.Null(await snapshot.Reader.FindDocumentAsync("c", Source, "b", Ct));
        Assert.False(await CanResetLogAsync(store.DatabasePath));

        time.Advance(TimeSpan.FromSeconds(61));
        Assert.True(await CanResetLogAsync(store.DatabasePath));
        Assert.False(await snapshot.IsCurrentAsync(Ct));
        var error = await Assert.ThrowsAsync<StoreUnavailableException>(async () =>
            await snapshot.Reader.FindDocumentAsync("c", Source, "b", Ct));
        Assert.Equal(EngineMessageCodes.ReadSnapshotExpired, error.EngineMessage.Code);
    }

    [Fact]
    public async Task An_expired_snapshot_is_not_current_even_when_nothing_was_written()
    {
        var time = new ManualTime();
        await using var store = await OpenAsync("idle-unchanged", time);
        await WriteAsync(store, "a");
        await using var snapshot = await store.BeginReadSnapshotAsync("c", Ct);
        Assert.True(await snapshot.IsCurrentAsync(Ct));
        time.Advance(TimeSpan.FromSeconds(61));
        Assert.False(await snapshot.IsCurrentAsync(Ct));
    }

    [Fact]
    public void The_idle_time_is_positive_or_infinite()
    {
        Assert.Equal(TimeSpan.FromMinutes(1), SqliteReadSnapshotOptions.Default.IdleTimeout);
        Assert.Equal(Timeout.InfiniteTimeSpan, new SqliteReadSnapshotOptions { IdleTimeout = Timeout.InfiniteTimeSpan }.IdleTimeout);
        Assert.Throws<ArgumentOutOfRangeException>(() => new SqliteReadSnapshotOptions { IdleTimeout = TimeSpan.Zero });
    }

    [Fact]
    public async Task Vector_search_uses_the_shared_index_only_while_the_collection_is_unchanged()
    {
        await using var store = await OpenAsync("vectors");
        await WriteAsync(store, "a");
        await EmbedAsync(store);
        var query = new VectorQuery("m", QueryVector, 10, new SearchFilter(["c"]));
        await using var snapshot = await store.BeginReadSnapshotAsync("c", Ct);
        var reader = Assert.IsType<SqliteIndexStore>(snapshot.Reader);

        Assert.Single(await reader.SearchVectorsAsync(query, Ct));
        Assert.Equal(0, reader.TrimVectorIndexes(VectorIndexTrimReason.MemoryPressure));
        Assert.Equal(1, store.TrimVectorIndexes(VectorIndexTrimReason.MemoryPressure));

        await WriteAsync(store, "b");
        await EmbedAsync(store);
        Assert.Single(await reader.SearchVectorsAsync(query, Ct));
        Assert.Equal(0, store.TrimVectorIndexes(VectorIndexTrimReason.MemoryPressure));
        Assert.Equal(1, reader.TrimVectorIndexes(VectorIndexTrimReason.MemoryPressure));
        Assert.Equal(2, (await store.SearchVectorsAsync(query, Ct)).Count);
    }

    [Fact]
    public async Task A_snapshot_is_not_current_after_a_newer_engine_took_over_the_file()
    {
        await using var store = await OpenAsync("newer");
        await WriteAsync(store, "a");
        await using var snapshot = await store.BeginReadSnapshotAsync("c", Ct);
        await using (var connection = await ConnectAsync(store.DatabasePath))
        {
            await using var command = connection.CreateCommand();
            command.CommandText = $"PRAGMA user_version = {SqliteIndexStore.SchemaVersion + 1}; DROP TABLE generations;";
            await command.ExecuteNonQueryAsync(Ct);
        }
        Assert.False(await snapshot.IsCurrentAsync(Ct));
        Assert.NotNull(await snapshot.Reader.FindDocumentAsync("c", Source, "a", Ct));
        await Assert.ThrowsAsync<StoreUnavailableException>(async () => await store.BeginReadSnapshotAsync("c", Ct));
    }

    [Fact]
    public async Task A_store_opened_read_only_gives_snapshots_too()
    {
        await using var writer = await OpenAsync("read-only");
        await WriteAsync(writer, "a");
        await using var store = new SqliteIndexStore(writer.DatabasePath);
        await store.OpenAsync(StoreOpenMode.ReadOnly, cancellationToken: Ct);
        await using var snapshot = await store.BeginReadSnapshotAsync("c", Ct);
        await WriteAsync(writer, "b");
        Assert.Null(await snapshot.Reader.FindDocumentAsync("c", Source, "b", Ct));
        Assert.NotNull(await store.FindDocumentAsync("c", Source, "b", Ct));
        Assert.False(await snapshot.IsCurrentAsync(Ct));
    }

    public ValueTask DisposeAsync() => _factory.DisposeAsync();

    private async Task<SqliteIndexStore> OpenAsync(string name, TimeProvider? time = null)
    {
        var store = new SqliteIndexStore(_factory.PathOf(name))
        {
            ReadSnapshotOptions = new SqliteReadSnapshotOptions { TimeProvider = time ?? TimeProvider.System },
        };
        await store.OpenAsync(cancellationToken: Ct);
        return store;
    }

    private static async Task WriteAsync(SqliteIndexStore store, string key) =>
        await store.UpsertDocumentsAsync(
        [
            new IndexDocument
            {
                CollectionId = "c",
                SourceId = Source,
                Key = key,
                Kind = DocumentKind.Text,
                ContentHash = ContentHash.Compute(key),
                Chunks = [new DocumentChunk(0, "text of " + key)],
            },
        ], Ct);

    private static async Task EmbedAsync(SqliteIndexStore store)
    {
        var pending = (await store.GetPendingEmbeddingsPageAsync("c", "m", null, 100, Ct)).Items;
        await store.StoreEmbeddingsAsync("c", "m", [.. pending.Select(p => new ChunkEmbedding(p.ChunkId, QueryVector))], Ct);
    }

    /// <summary>A truncating checkpoint succeeds only when no connection reads an older state from the write-ahead log.</summary>
    private static async Task<bool> CanResetLogAsync(string path)
    {
        await using var connection = await ConnectAsync(path);
        await using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA wal_checkpoint(TRUNCATE);";
        await using var reader = await command.ExecuteReaderAsync(Ct);
        Assert.True(await reader.ReadAsync(Ct));
        return reader.GetInt64(0) == 0;
    }

    private static async Task<SqliteConnection> ConnectAsync(string path)
    {
        var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder { DataSource = path, Pooling = false, DefaultTimeout = 1 }.ToString());
        await connection.OpenAsync(Ct);
        return connection;
    }

    /// <summary>A clock that moves only by <see cref="Advance"/> and then runs the due timers on the caller's thread.</summary>
    private sealed class ManualTime : TimeProvider
    {
        private readonly List<ManualTimer> _timers = [];
        private long _ticks;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => _ticks;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new ManualTimer(this, () => callback(state));
            timer.Change(dueTime, period);
            _timers.Add(timer);
            return timer;
        }

        public void Advance(TimeSpan by)
        {
            _ticks += by.Ticks;
            foreach (var timer in _timers.ToArray())
            {
                timer.RunIfDue();
            }
        }

        private sealed class ManualTimer(ManualTime time, Action run) : ITimer
        {
            private long? _due;

            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                _due = dueTime == Timeout.InfiniteTimeSpan ? null : time._ticks + dueTime.Ticks;
                return true;
            }

            public void RunIfDue()
            {
                if (_due <= time._ticks)
                {
                    _due = null;
                    run();
                }
            }

            public void Dispose() => _due = null;

            public ValueTask DisposeAsync()
            {
                Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }
}
