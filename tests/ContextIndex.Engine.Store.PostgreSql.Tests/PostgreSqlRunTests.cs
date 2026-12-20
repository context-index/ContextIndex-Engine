// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Runs;
using ContextIndex.Engine.Storage;

namespace ContextIndex.Engine.Store.PostgreSql.Tests;

/// <summary>The write lease between processes, and the run journal next to an index.</summary>
public sealed class PostgreSqlRunTests : IAsyncDisposable
{
    private readonly PostgreSqlStoreFactory _factory = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task One_run_holds_a_collection_until_it_releases_the_lease()
    {
        var store = Guid.NewGuid().ToString("N");
        await using var otherProcess = PostgreSqlTestServer.CreateDataSource(_ => { });
        var first = new PostgreSqlWriteLease(PostgreSqlTestServer.DataSource);
        var second = new PostgreSqlWriteLease(otherProcess);
        var held = await first.TryAcquireAsync(store, "c", Ct);
        Assert.NotNull(held.Lease);
        Assert.Null((await second.TryAcquireAsync(store, "c", Ct)).Lease);
        Assert.Null((await first.TryAcquireAsync(store, "c", Ct)).Lease);
        await using (var otherCollection = (await second.TryAcquireAsync(store, "d", Ct)).Lease)
        await using (var otherStore = (await second.TryAcquireAsync(store + "c", "", Ct)).Lease)
        {
            Assert.NotNull(otherCollection);
            Assert.NotNull(otherStore);
        }
        await held.Lease.DisposeAsync();
        await held.Lease.DisposeAsync();
        var next = (await second.TryAcquireAsync(store, "c", Ct)).Lease;
        Assert.NotNull(next);
        await next.DisposeAsync();
    }

    [Fact]
    public async Task The_lease_of_a_process_that_ended_is_free_again()
    {
        var store = Guid.NewGuid().ToString("N");
        await using var ended = PostgreSqlTestServer.CreateDataSource(settings =>
        {
            settings.ApplicationName = "lease-ended";
            settings.MaxPoolSize = 1;
        });
        var held = (await new PostgreSqlWriteLease(ended).TryAcquireAsync(store, "c", Ct)).Lease;
        Assert.NotNull(held);
        await PostgreSqlStoreFactory.ExecuteAsync(
            "SELECT pg_terminate_backend(pid, 5000) FROM pg_stat_activity WHERE application_name = 'lease-ended'", Ct);
        var next = (await new PostgreSqlWriteLease(PostgreSqlTestServer.DataSource).TryAcquireAsync(store, "c", Ct)).Lease;
        Assert.NotNull(next);
        await next.DisposeAsync();
        await held.DisposeAsync();
        // The lost connection does not occupy its place in the pool.
        var again = (await new PostgreSqlWriteLease(ended).TryAcquireAsync(store, "c", Ct)).Lease;
        Assert.NotNull(again);
        await again.DisposeAsync();
    }

    [Fact]
    public async Task A_lease_that_cannot_be_asked_for_fails_with_a_code()
    {
        await using var source = Npgsql.NpgsqlDataSource.Create("Host=127.0.0.1;Port=1;Username=secret-user;Timeout=2");
        var error = await Assert.ThrowsAsync<StoreFailureException>(async () => await new PostgreSqlWriteLease(source).TryAcquireAsync("s", "c", Ct));
        Assert.Equal(EngineMessageCodes.StoreAccessFailed, error.ErrorCode);
        var journal = await Assert.ThrowsAsync<StoreFailureException>(async () => await new PostgreSqlRunJournal(source).GetAsync(Guid.NewGuid(), Ct));
        Assert.Equal(EngineMessageCodes.StoreAccessFailed, journal.ErrorCode);
        Assert.DoesNotContain("secret", journal.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task In_the_schema_of_an_index_the_history_survives_a_schema_reset()
    {
        var journal = new PostgreSqlRunJournal(PostgreSqlTestServer.DataSource, _factory.SchemaOf("main"));
        var run = new IndexRun { Id = Guid.NewGuid(), CollectionId = "collection", StartedAt = DateTimeOffset.UtcNow };
        await journal.StartAsync(run, Ct);
        // The journal created the schema: a store that may not create anything still finds none, and creating it is no reset.
        await using (var store = _factory.Create("main"))
        {
            var error = await Assert.ThrowsAsync<StoreUnavailableException>(async () =>
                await store.OpenAsync(StoreOpenMode.ReadWrite, StoreUpgradePolicy.NoUpgrades, Ct));
            Assert.Equal(EngineMessageCodes.StoreSchemaMissing, error.ErrorCode);
        }
        await using (var store = _factory.Create("main"))
        {
            Assert.False((await store.OpenAsync(cancellationToken: Ct)).WasReset);
        }
        await _factory.MarkSchemaOutdatedAsync("main", Ct);
        await using (var store = _factory.Create("main"))
        {
            Assert.True((await store.OpenAsync(cancellationToken: Ct)).WasReset);
        }
        Assert.Equal(IndexRunState.Running, (await journal.GetAsync(run.Id, Ct))!.State);
    }

    [Fact]
    public async Task Journals_that_create_their_table_together_all_work()
    {
        var schema = _factory.SchemaOf("together");
        var source = PostgreSqlTestServer.DataSource;
        var lists = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(async () =>
            await new PostgreSqlRunJournal(source, schema).ListAsync(new RunListQuery(), Ct), Ct)));
        Assert.All(lists, Assert.Empty);
    }

    public ValueTask DisposeAsync() => _factory.DisposeAsync();
}
