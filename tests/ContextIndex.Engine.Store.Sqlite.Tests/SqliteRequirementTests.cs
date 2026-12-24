// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Events;
using ContextIndex.Engine.Searching;
using ContextIndex.Engine.Storage;
using ContextIndex.Engine.Stores;
using ContextIndex.Engine.Testing;
using ContextIndex.Engine.Vectors;
using Microsoft.Data.Sqlite;

namespace ContextIndex.Engine.Store.Sqlite.Tests;

[RequiresNative("SQLite")]
public sealed class SqliteRankingQualityTests : RankingQualityTests<SqliteStoreFactory>;

[RequiresNative("SQLite")]
public sealed class SqliteStoreSetTests : StoreSetTests<SqliteStoreFactory>
{
    protected override IndexStoreBase CreateFor(string storage, InMemoryVectorIndexOptions options) =>
        new SqliteIndexStore(Factory.PathOf(storage)) { VectorIndexOptions = options };

    [Fact]
    public async Task After_closing_a_store_its_folder_can_be_renamed_and_the_id_stays()
    {
        var before = Path.Combine(Factory.Directory, "subject");
        var after = Path.Combine(Factory.Directory, "renamed subject");
        Directory.CreateDirectory(before);
        await using var set = new StoreSet(new StoreSetOptions());
        set.Register(new StoreRegistration("s", options => new SqliteIndexStore(Path.Combine(before, "i.db")) { VectorIndexOptions = options }));
        using (var lease = await set.OpenAsync("s", Ct))
        {
            await WriteAsync(lease.Store, Doc("d", "alpha"));
        }
        var id = Assert.Single(set.Stores).InstanceId;

        Assert.True(await set.UnregisterAsync("s", Ct));
        Directory.Move(before, after);
        set.Register(new StoreRegistration("s", options => new SqliteIndexStore(Path.Combine(after, "i.db")) { VectorIndexOptions = options }));
        Assert.Single((await set.SearchAsync(new SearchQuery("alpha", [CollectionA]), cancellationToken: Ct)).Hits);
        Assert.NotNull(id);
        Assert.Equal(id, Assert.Single(set.Stores).InstanceId);
    }
}

public sealed class SqliteEngineExceptionTests : EngineExceptionTests
{
    protected override System.Reflection.Assembly[] Assemblies => [typeof(IndexStoreBase).Assembly, typeof(SqliteIndexStore).Assembly];
}

/// <summary>The public store id and the error codes of the SQLite store.</summary>
[RequiresNative("SQLite")]
public sealed class SqliteRequirementTests : IAsyncDisposable
{
    private readonly SqliteStoreFactory _factory = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_file_without_an_id_gets_one_at_the_next_read_write_open_only()
    {
        var path = _factory.PathOf("no-id");
        await OpenAndCloseAsync(path);
        await ExecuteAsync(path, "DELETE FROM store_props WHERE name = 'instance_id';");

        Assert.Null((await OpenAndCloseAsync(path, StoreOpenMode.ReadOnly)).InstanceId);
        var id = (await OpenAndCloseAsync(path)).InstanceId;
        Assert.Matches("^[0-9a-f]{32}$", id);
        Assert.Equal(id, (await OpenAndCloseAsync(path, StoreOpenMode.ReadOnly)).InstanceId);
    }

    [Fact]
    public async Task A_schema_reset_reports_the_old_and_the_new_id_in_the_event()
    {
        var path = _factory.PathOf("reset");
        var old = (await OpenAndCloseAsync(path)).InstanceId;
        await ExecuteAsync(path, $"PRAGMA user_version = {SqliteIndexStore.SchemaVersion - 1};");
        var events = new RecordingEventSink();
        await using var store = new SqliteIndexStore(path);
        var info = (await EngineStoreOpener.OpenAsync(store, events: events, cancellationToken: Ct)).Info;
        var reset = Assert.IsType<IndexReset>(Assert.Single(events.Events));
        Assert.Equal((old, info.InstanceId), (reset.PreviousInstanceId, reset.InstanceId));
        Assert.NotEqual(old, info.InstanceId);
    }

    [Fact]
    public async Task A_file_that_is_no_database_fails_with_StoreDamaged_and_without_its_path()
    {
        var path = _factory.PathOf("secret-name");
        await File.WriteAllTextAsync(path, new string('x', 5000), Ct);
        await using var store = new SqliteIndexStore(path);
        var error = await Assert.ThrowsAsync<StoreFailureException>(async () => await store.OpenAsync(cancellationToken: Ct));
        Assert.Equal(EngineMessageCodes.StoreDamaged, error.ErrorCode);
        Assert.IsType<SqliteException>(error.InnerException);
        Assert.DoesNotContain("secret-name", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Failures_after_the_open_have_a_code_in_reads_writes_streams_snapshots_and_through_decorators()
    {
        var path = _factory.PathOf("broken");
        await using var store = new CallCountingIndexStore(new SqliteIndexStore(path));
        await store.OpenAsync(cancellationToken: Ct);
        await using var snapshot = await store.BeginReadSnapshotAsync("c", Ct);
        await snapshot.DisposeAsync();
        await using var live = await store.BeginReadSnapshotAsync("c", Ct);
        await ExecuteAsync(path, "DROP TABLE documents; DROP TABLE generations;");
        Func<Task>[] calls =
        [
            async () => await store.FindDocumentAsync("c", Guid.Empty, "a", Ct),
            async () => await store.DeleteCollectionAsync("c", Ct),
            async () =>
            {
                await foreach (var _ in store.LoadVectorsAsync("c", "m", Ct))
                {
                }
            },
            async () => await live.IsCurrentAsync(Ct),
        ];
        foreach (var call in calls)
        {
            Assert.Equal(EngineMessageCodes.StoreFailed, (await Assert.ThrowsAsync<StoreFailureException>(call)).ErrorCode);
        }
    }

    [Fact]
    public async Task The_run_journal_reports_failures_with_a_code()
    {
        var path = _factory.PathOf("journal");
        await File.WriteAllTextAsync(path, new string('x', 5000), Ct);
        await using var journal = new SqliteRunJournal(path);
        var error = await Assert.ThrowsAsync<StoreFailureException>(async () => await journal.GetAsync(Guid.NewGuid(), Ct));
        Assert.Equal(EngineMessageCodes.StoreDamaged, error.ErrorCode);
    }

    [Fact]
    public async Task A_vector_search_that_fails_in_the_store_leaves_the_keyword_results_with_a_warning()
    {
        var path = _factory.PathOf("vectors");
        await using var store = new SqliteIndexStore(path);
        await store.OpenAsync(cancellationToken: Ct);
        await store.UpsertDocumentsAsync(
            [
                new IndexDocument
                {
                    CollectionId = "c", SourceId = Guid.Empty, Key = "a", Kind = DocumentKind.Text,
                    ContentHash = ContentHash.Compute("alpha"), Chunks = [new DocumentChunk(0, "alpha")],
                },
            ],
            Ct);
        await ExecuteAsync(path, "DROP TABLE embeddings;");
        using var searcher = new HybridSearcher(store, new HybridSearchOptions
        {
            EmbedderFor = _ => new QueryEmbedder("m", (_, _) => ValueTask.FromResult<ReadOnlyMemory<float>>(new float[] { 1 })),
        });
        var result = await searcher.SearchAsync(new SearchQuery("alpha", ["c"]), Ct);
        Assert.Single(result.Hits);
        var warning = Assert.Single(result.Warnings);
        Assert.Equal(EngineMessageCodes.SemanticSearchFailed, warning.Code);
        Assert.Equal(EngineMessageCodes.StoreFailed, warning.Args["Error"]);
    }

    public ValueTask DisposeAsync() => _factory.DisposeAsync();

    private static async Task<StoreInfo> OpenAndCloseAsync(string path, StoreOpenMode mode = StoreOpenMode.ReadWrite)
    {
        await using var store = new SqliteIndexStore(path);
        return await store.OpenAsync(mode, cancellationToken: Ct);
    }

    private static async Task ExecuteAsync(string path, string sql)
    {
        await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        await connection.OpenAsync(Ct);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(Ct);
    }
}
