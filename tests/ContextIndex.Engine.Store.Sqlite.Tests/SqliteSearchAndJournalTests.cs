// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Runs;
using ContextIndex.Engine.Storage;
using ContextIndex.Engine.Testing;

namespace ContextIndex.Engine.Store.Sqlite.Tests;

/// <summary>Hybrid search with the store's native vector search.</summary>
[RequiresNative("SQLite")]
public sealed class SqliteHybridSearchTests : HybridSearchTests<SqliteStoreFactory>;

/// <summary>Creates journals in a temporary folder; the same storage name is the same file, opened by a new journal.</summary>
public sealed class SqliteRunJournalFactory : IRunJournalFactory
{
    private readonly SqliteStoreFactory _files = new();

    public IRunJournal Create(string storage) => new SqliteRunJournal(_files.PathOf(storage));

    public ValueTask DisposeAsync() => _files.DisposeAsync();
}

[RequiresNative("SQLite")]
public sealed class SqliteRunJournalContractTests : RunJournalContractTests<SqliteRunJournalFactory>;

/// <summary>The journal table next to the tables of an index.</summary>
[RequiresNative("SQLite")]
public sealed class SqliteRunJournalFileTests : IAsyncDisposable
{
    private readonly SqliteStoreFactory _factory = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task In_the_index_file_the_history_survives_a_schema_reset()
    {
        await using var journal = new SqliteRunJournal(_factory.PathOf("main"));
        var run = new IndexRun { Id = Guid.NewGuid(), CollectionId = "collection", StartedAt = DateTimeOffset.UtcNow };
        await journal.StartAsync(run, Ct);
        // The journal created the file: the store still creates its schema and reports no reset.
        await using (var store = _factory.Create("main"))
        {
            Assert.False((await store.OpenAsync(StoreOpenMode.ReadWrite, StoreUpgradePolicy.AllowUpgrades, Ct)).WasReset);
        }
        await _factory.MarkSchemaOutdatedAsync("main", Ct);
        await using (var store = _factory.Create("main"))
        {
            Assert.True((await store.OpenAsync(StoreOpenMode.ReadWrite, StoreUpgradePolicy.AllowUpgrades, Ct)).WasReset);
        }
        Assert.Equal(IndexRunState.Running, (await journal.GetAsync(run.Id, Ct))!.State);
    }

    [Fact]
    public async Task Creating_a_journal_does_not_touch_the_file_and_disposing_releases_it()
    {
        var path = _factory.PathOf("journal");
        var journal = new SqliteRunJournal(path);
        Assert.False(File.Exists(path));
        Assert.Empty(await journal.ListAsync(new RunListQuery(), Ct));
        await journal.DisposeAsync();
        File.Delete(path);
        Assert.False(File.Exists(path));
    }

    public ValueTask DisposeAsync() => _factory.DisposeAsync();
}
