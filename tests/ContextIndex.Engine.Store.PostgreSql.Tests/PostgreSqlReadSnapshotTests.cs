// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Storage;

namespace ContextIndex.Engine.Store.PostgreSql.Tests;

/// <summary>What the store's read snapshots do beyond the contract: the held transaction, its idle time, cancelled reads.</summary>
public sealed class PostgreSqlReadSnapshotTests : IAsyncDisposable
{
    private static readonly Guid Source = Guid.Parse("d7e1a3b5-2c4f-4e6a-9b8d-1f0e2d3c4b01");
    private readonly PostgreSqlStoreFactory _factory = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Disposing_the_snapshot_or_the_store_ends_its_transaction()
    {
        await using var source = PostgreSqlTestServer.CreateDataSource(settings => settings.ApplicationName = "snapshot-held");
        var store = await OpenAsync("held", source: source);
        await WriteAsync(store, "a");
        var snapshot = await store.BeginReadSnapshotAsync("c", Ct);
        Assert.Equal(1L, await CountTransactionsAsync("snapshot-held"));
        await snapshot.DisposeAsync();
        Assert.Equal(0L, await CountTransactionsAsync("snapshot-held"));

        snapshot = await store.BeginReadSnapshotAsync("c", Ct);
        await store.DisposeAsync();
        Assert.Equal(0L, await CountTransactionsAsync("snapshot-held"));
        Assert.False(await snapshot.IsCurrentAsync(Ct));
        await Assert.ThrowsAsync<ObjectDisposedException>(async () => await snapshot.Reader.FindDocumentAsync("c", Source, "a", Ct));
        await snapshot.DisposeAsync();
    }

    [Fact]
    public async Task An_unused_snapshot_is_closed_after_the_idle_time_and_every_read_restarts_it()
    {
        var time = new ManualTime();
        await using var store = await OpenAsync("idle", time);
        await WriteAsync(store, "a");
        await using var snapshot = await store.BeginReadSnapshotAsync("c", Ct);
        Assert.True(await snapshot.IsCurrentAsync(Ct));
        await WriteAsync(store, "b");
        for (var i = 0; i < 2; i++)
        {
            time.Advance(TimeSpan.FromSeconds(50));
            Assert.Null(await snapshot.Reader.FindDocumentAsync("c", Source, "b", Ct));
        }
        time.Advance(TimeSpan.FromSeconds(61));
        await AssertExpiredAsync(snapshot);
    }

    [Fact]
    public async Task A_read_that_runs_keeps_the_snapshot_open()
    {
        var time = new ManualTime();
        await using var store = await OpenAsync("running", time);
        await WriteAsync(store, "a");
        await WriteAsync(store, "b");
        var pending = (await store.GetPendingEmbeddingsPageAsync("c", "m", null, 10, Ct)).Items;
        await store.StoreEmbeddingsAsync("c", "m", [.. pending.Select(p => new ChunkEmbedding(p.ChunkId, new float[] { 1, 0 }))], Ct);
        await using var snapshot = await store.BeginReadSnapshotAsync("c", Ct);
        var read = 0;
        await foreach (var _ in snapshot.Reader.LoadVectorsAsync("c", "m", Ct))
        {
            time.Advance(TimeSpan.FromMinutes(5));
            Assert.NotNull(await snapshot.Reader.FindDocumentAsync("c", Source, "a", Ct));
            read++;
        }
        Assert.Equal(2, read);
        time.Advance(TimeSpan.FromMinutes(2));
        await AssertExpiredAsync(snapshot);
    }

    [Fact]
    public async Task A_cancelled_read_leaves_the_snapshot_usable()
    {
        await using var store = await OpenAsync("cancelled");
        await WriteAsync(store, "a");
        await using var snapshot = await store.BeginReadSnapshotAsync("c", Ct);
        await WriteAsync(store, "b");
        using var cancellation = new CancellationTokenSource();
        await foreach (var _ in snapshot.Reader.LoadVectorsAsync("c", "m", Ct))
        {
        }
        var reads = Enumerable.Range(0, 8).Select(_ => snapshot.Reader.FindDocumentAsync("c", Source, "a", cancellation.Token).AsTask()).ToArray();
        await cancellation.CancelAsync();
        try
        {
            await Task.WhenAll(reads);
        }
        catch (OperationCanceledException)
        {
        }
        Assert.NotNull(await snapshot.Reader.FindDocumentAsync("c", Source, "a", Ct));
        Assert.Null(await snapshot.Reader.FindDocumentAsync("c", Source, "b", Ct));
    }

    [Fact]
    public async Task A_snapshot_whose_transaction_the_server_ended_is_expired()
    {
        await using var source = PostgreSqlTestServer.CreateDataSource(settings => settings.ApplicationName = "snapshot-killed");
        await using var store = await OpenAsync("killed", source: source);
        await WriteAsync(store, "a");
        await using var snapshot = await store.BeginReadSnapshotAsync("c", Ct);
        await PostgreSqlStoreFactory.ExecuteAsync(
            "SELECT pg_terminate_backend(pid, 5000) FROM pg_stat_activity WHERE application_name = 'snapshot-killed' AND state = 'idle in transaction'", Ct);
        await AssertExpiredAsync(snapshot);
        Assert.NotNull(await store.FindDocumentAsync("c", Source, "a", Ct));
    }

    [Fact]
    public async Task A_snapshot_is_not_current_after_a_newer_engine_took_over_the_schema()
    {
        await using var store = await OpenAsync("newer");
        await WriteAsync(store, "a");
        await using var snapshot = await store.BeginReadSnapshotAsync("c", Ct);
        await _factory.SetSchemaVersionAsync("newer", PostgreSqlIndexStore.SchemaVersion + 1, Ct);
        Assert.False(await snapshot.IsCurrentAsync(Ct));
        Assert.NotNull(await snapshot.Reader.FindDocumentAsync("c", Source, "a", Ct));
        await Assert.ThrowsAsync<StoreUnavailableException>(async () => await store.BeginReadSnapshotAsync("c", Ct));
    }

    [Fact]
    public void The_idle_time_is_positive_or_infinite()
    {
        Assert.Equal(TimeSpan.FromMinutes(1), PostgreSqlReadSnapshotOptions.Default.IdleTimeout);
        Assert.Equal(Timeout.InfiniteTimeSpan, new PostgreSqlReadSnapshotOptions { IdleTimeout = Timeout.InfiniteTimeSpan }.IdleTimeout);
        Assert.Throws<ArgumentOutOfRangeException>(() => new PostgreSqlReadSnapshotOptions { IdleTimeout = TimeSpan.Zero });
    }

    public ValueTask DisposeAsync() => _factory.DisposeAsync();

    private static async Task AssertExpiredAsync(ReadSnapshot snapshot)
    {
        var error = await Assert.ThrowsAsync<StoreUnavailableException>(async () =>
            await snapshot.Reader.FindDocumentAsync("c", Source, "a", Ct));
        Assert.Equal(EngineMessageCodes.ReadSnapshotExpired, error.ErrorCode);
        Assert.False(await snapshot.IsCurrentAsync(Ct));
    }

    private static Task<long> CountTransactionsAsync(string application) => PostgreSqlStoreFactory.ScalarAsync<long>(
        $"SELECT count(*) FROM pg_stat_activity WHERE application_name = '{application}' AND state LIKE 'idle in transaction%'", Ct);

    private async Task<PostgreSqlIndexStore> OpenAsync(string storage, TimeProvider? time = null, Npgsql.NpgsqlDataSource? source = null)
    {
        var store = new PostgreSqlIndexStore(source ?? PostgreSqlTestServer.DataSource, _factory.SchemaOf(storage))
        {
            ReadSnapshotOptions = new PostgreSqlReadSnapshotOptions { TimeProvider = time ?? TimeProvider.System },
        };
        await store.OpenAsync(cancellationToken: Ct);
        return store;
    }

    private static async Task WriteAsync(IndexStoreBase store, string key) => await store.UpsertDocumentsAsync(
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
