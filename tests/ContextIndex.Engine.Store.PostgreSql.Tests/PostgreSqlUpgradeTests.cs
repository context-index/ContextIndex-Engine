// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Globalization;
using ContextIndex.Engine.Events;
using ContextIndex.Engine.Storage;
using ContextIndex.Engine.Testing;
using ContextIndex.Engine.Testing.Processes;
using Npgsql;
using OldFormatFixtures;

namespace ContextIndex.Engine.Store.PostgreSql.Tests;

/// <summary>
/// An index of version 1 is converted into the tables of version 2 when it is opened, and nothing is lost. The schemas in <c>OldFormats</c> were
/// written by the published packages (tools/old-format-fixtures): preview.1 (its layout stayed until preview.4), preview.5, which added facts,
/// and preview.6, which made version 2.
/// </summary>
public sealed class PostgreSqlUpgradeTests : IAsyncDisposable
{
    private readonly PostgreSqlStoreFactory _factory = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ValueTask DisposeAsync() => _factory.DisposeAsync();

    [Theory]
    [InlineData("preview1", false)]
    [InlineData("preview5", true)]
    public async Task An_index_of_version_1_is_upgraded_with_everything_it_had(string fixture, bool withFacts)
    {
        var schema = await LoadAsync(fixture);
        var tables = new List<string> { "meta", "sweep_runs", "documents", "chunks", "models", "embeddings", "graph_nodes", "graph_edges" };
        if (withFacts)
        {
            tables.AddRange(["fact_sets", "facts", "fact_state"]);
        }
        var before = await RowsAsync(schema, tables, "_1");
        Assert.Equal(9, before.Count(row => row.StartsWith("chunks ", StringComparison.Ordinal)));
        Assert.Equal(9, before.Count(row => row.StartsWith("embeddings ", StringComparison.Ordinal)));
        var generations = await RowsAsync(schema, ["generations"], "");
        var oldId = await PropertyAsync(schema, "instance_id");
        var events = new RecordingEventSink();

        await using var store = _factory.Create(fixture);
        var result = await EngineStoreOpener.OpenAsync(store, events: events, cancellationToken: Ct);

        Assert.False(result.Info.WasReset);
        Assert.False(result.RebuildRequired);
        Assert.Equal(1, result.Info.UpgradedFromSchemaVersion);
        Assert.Equal((oldId, (string?)null), (result.Info.InstanceId, result.Info.PreviousInstanceId));
        var upgraded = Assert.Single(events.OfType<StoreUpgraded>());
        Assert.Equal((1, PostgreSqlIndexStore.SchemaVersion, oldId), (upgraded.FromSchemaVersion, upgraded.SchemaVersion, upgraded.InstanceId));
        Assert.Empty(events.OfType<IndexReset>());
        // Every row with its ids, vectors and words; the old tables hold no content any more.
        Assert.Equal(before, await RowsAsync(schema, tables, "_2"));
        Assert.Empty(await RowsAsync(schema, tables, "_1"));
        Assert.Equal(generations, await RowsAsync(schema, ["generations"], ""));

        // And as a new index with the same content, through the store.
        var content = await OldFormatContent.ReadAsync(store, withFacts, Ct);
        await using var fresh = _factory.Create("fresh-" + fixture);
        await EngineStoreOpener.OpenAsync(fresh, cancellationToken: Ct);
        await Content.FillAsync(fresh);
        var expected = await OldFormatContent.ReadAsync(fresh, withFacts, Ct);
        Assert.Contains(expected, line => line.StartsWith("keyword order [{", StringComparison.Ordinal));
        Assert.Equal(expected, content);

        // Writes continue the ids of the old index.
        var lastDocument = (await store.ListDocumentsAsync(new DocumentListQuery("notes") { Limit = 100 }, Ct)).Items.Max(item => item.Id);
        await store.UpsertDocumentsAsync(
            [new IndexDocument
            {
                CollectionId = "notes", SourceId = Guid.NewGuid(), Key = "new", Kind = DocumentKind.Text, ContentHash = "new",
                Chunks = [new DocumentChunk(0, "a passage after the upgrade")],
            }], Ct);
        var added = (await store.ListDocumentsAsync(new DocumentListQuery("notes") { Limit = 100 }, Ct)).Items.Single(item => item.Key == "new");
        Assert.True(added.Id > lastDocument);

        await using var again = _factory.Create(fixture);
        var info = await again.OpenAsync(cancellationToken: Ct);
        Assert.Equal((false, (int?)null), (info.WasReset, info.UpgradedFromSchemaVersion));
    }

    [Fact]
    public async Task An_index_of_preview_6_is_current()
    {
        await LoadAsync("preview6");

        await using var store = _factory.Create("preview6");
        var info = (await EngineStoreOpener.OpenAsync(store, cancellationToken: Ct)).Info;

        Assert.Equal((false, (int?)null), (info.WasReset, info.UpgradedFromSchemaVersion));
        var content = await OldFormatContent.ReadAsync(store, withFacts: true, Ct);
        await using var fresh = _factory.Create("fresh-preview6");
        await EngineStoreOpener.OpenAsync(fresh, cancellationToken: Ct);
        await Content.FillAsync(fresh);
        Assert.Equal(await OldFormatContent.ReadAsync(fresh, withFacts: true, Ct), content);
    }

    [Fact]
    public async Task An_upgrade_that_is_interrupted_leaves_the_index_as_it_was()
    {
        var schema = await LoadAsync("preview5");
        List<string> tables = ["documents", "chunks", "embeddings", "facts"];
        var before = await RowsAsync(schema, tables, "_1");

        await using (var store = new PostgreSqlIndexStore(PostgreSqlTestServer.DataSource, schema)
        {
            BeforeUpgradeCommit = () => throw new OperationCanceledException("interrupted"),
        })
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await store.OpenAsync(cancellationToken: Ct));
        }

        Assert.Equal("1", await PropertyAsync(schema, "schema_version"));
        Assert.Equal(before, await RowsAsync(schema, tables, "_1"));
        Assert.False(await PostgreSqlStoreFactory.ScalarAsync<bool>($"SELECT to_regclass('{schema}.documents_2') IS NOT NULL", Ct));
        await using var again = _factory.Create("preview5");
        Assert.Equal(1, (await again.OpenAsync(cancellationToken: Ct)).UpgradedFromSchemaVersion);
        Assert.Equal(before, await RowsAsync(schema, tables, "_2"));
    }

    /// <summary>
    /// The token of the open is cancelled while a statement of the conversion runs: the documents and passages are copied, and the copy of the
    /// vectors waits for a lock that the test holds.
    /// </summary>
    [Fact]
    public async Task An_upgrade_that_is_cancelled_leaves_the_index_as_it_was()
    {
        var schema = await LoadAsync("preview5");
        var before = await RowsAsync(schema, Copied, "_1");
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);

        await using (var blocker = await BlockVectorsAsync(schema))
        await using (var store = _factory.Create("preview5"))
        {
            var open = Task.Run(async () => await store.OpenAsync(cancellationToken: cancel.Token), Ct);
            while (!await IsCopyWaitingAsync(schema) && !open.IsCompleted)
            {
                await Task.Delay(20, Ct);
            }
            Assert.False(open.IsCompleted);
            await cancel.CancelAsync();
            // The lock is still held: the running statement itself was cancelled.
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => open);
        }

        await CheckUnchangedThenUpgradesAsync(schema, before);
    }

    /// <summary>The process ends in the middle of a statement of the conversion, with no chance to clean up.</summary>
    [Fact]
    public async Task An_upgrade_whose_process_is_killed_loses_nothing()
    {
        var schema = await LoadAsync("preview5");
        var before = await RowsAsync(schema, Copied, "_1");
        var database = await PostgreSqlStoreFactory.ScalarAsync<string>("SELECT current_database()", Ct);

        await using (await BlockVectorsAsync(schema))
        {
            using var child = new ChildTestProcess(
                typeof(PostgreSqlUpgradeTests), nameof(The_process_that_is_killed), (ChildDatabase, database!), (ChildSchema, schema));
            await child.WaitUntilAsync(() => IsCopyWaitingAsync(schema), Ct);
            await child.KillAsync(Ct);
        }

        // The server notices that the client is gone when the statement ends, and then rolls the transaction back.
        while (await PostgreSqlStoreFactory.ScalarAsync<bool>(
            $"SELECT EXISTS(SELECT 1 FROM pg_stat_activity WHERE datname = current_database() AND application_name = '{ChildName}')", Ct))
        {
            await Task.Delay(20, Ct);
        }
        await CheckUnchangedThenUpgradesAsync(schema, before);
    }

    /// <summary>Not a test of its own: the process that <see cref="An_upgrade_whose_process_is_killed_loses_nothing"/> ends.</summary>
    [Fact]
    public async Task The_process_that_is_killed()
    {
        var database = Environment.GetEnvironmentVariable(ChildDatabase);
        Assert.SkipWhen(database is null, "Runs only as the child process of the test that kills an upgrade.");
        var settings = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable(PostgreSqlTestServer.Variable))
        {
            Database = database,
            ApplicationName = ChildName,
        };
        await using var source = NpgsqlDataSource.Create(settings.ToString());
        await using var store = new PostgreSqlIndexStore(source, Environment.GetEnvironmentVariable(ChildSchema)!);
        await store.OpenAsync(cancellationToken: Ct);
    }

    [Fact]
    public async Task Of_several_stores_that_open_at_once_one_upgrades()
    {
        await LoadAsync("preview5");
        var stores = Enumerable.Range(0, 4).Select(_ => _factory.Create("preview5")).ToArray();
        try
        {
            var infos = await Task.WhenAll(stores.Select(store => Task.Run(async () => await store.OpenAsync(cancellationToken: Ct), Ct)));

            Assert.Single(infos, info => info.UpgradedFromSchemaVersion == 1);
            Assert.Single(infos, info => info.UpgradedFromSchemaVersion is not null);
            Assert.DoesNotContain(infos, info => info.WasReset);
        }
        finally
        {
            foreach (var store in stores)
            {
                await store.DisposeAsync();
            }
        }
    }

    [Fact]
    public async Task A_store_that_may_not_upgrade_refuses_version_1_and_leaves_it()
    {
        var schema = await LoadAsync("preview1");
        var before = await RowsAsync(schema, ["chunks"], "_1");

        await using var store = _factory.Create("preview1");
        var failure = await Assert.ThrowsAsync<StoreUnavailableException>(
            async () => await store.OpenAsync(policy: StoreUpgradePolicy.NoUpgrades, cancellationToken: Ct));

        Assert.Equal(EngineMessageCodes.StoreSchemaOutdated, failure.EngineMessage.Code);
        Assert.Equal(before, await RowsAsync(schema, ["chunks"], "_1"));
    }

    private const string ChildDatabase = "CONTEXTINDEX_TEST_UPGRADE_DATABASE";
    private const string ChildSchema = "CONTEXTINDEX_TEST_UPGRADE_SCHEMA";
    private const string ChildName = "contextindex-upgrade-child";

    private static readonly string[] Copied = ["documents", "chunks", "embeddings", "facts"];

    /// <summary>A transaction that holds the vectors of version 1, so the conversion stops when it copies them.</summary>
    private static async Task<NpgsqlConnection> BlockVectorsAsync(string schema)
    {
        var connection = await PostgreSqlTestServer.DataSource.OpenConnectionAsync(Ct);
        // Closing the connection rolls it back.
        await using var command = new NpgsqlCommand($"BEGIN; LOCK TABLE {schema}.embeddings_1 IN ACCESS EXCLUSIVE MODE", connection);
        await command.ExecuteNonQueryAsync(Ct);
        return connection;
    }

    private static Task<bool> IsCopyWaitingAsync(string schema) => PostgreSqlStoreFactory.ScalarAsync<bool>(
        "SELECT EXISTS(SELECT 1 FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock' " +
        $"AND query LIKE 'INSERT INTO %{schema}%embeddings_2%')", Ct);

    private async Task CheckUnchangedThenUpgradesAsync(string schema, List<string> before)
    {
        Assert.Equal("1", await PropertyAsync(schema, "schema_version"));
        Assert.Equal(before, await RowsAsync(schema, Copied, "_1"));
        Assert.False(await PostgreSqlStoreFactory.ScalarAsync<bool>($"SELECT to_regclass('{schema}.documents_2') IS NOT NULL", Ct));

        await using var again = _factory.Create("preview5");
        var info = await again.OpenAsync(cancellationToken: Ct);
        Assert.Equal((1, false), (info.UpgradedFromSchemaVersion, info.WasReset));
        Assert.Equal(before, await RowsAsync(schema, Copied, "_2"));
    }

    /// <summary>Creates the schema of a fixture under the name of the storage of the same name.</summary>
    private async Task<string> LoadAsync(string fixture)
    {
        var schema = _factory.SchemaOf(fixture);
        var sql = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "OldFormats", fixture + ".sql"), Ct);
        await PostgreSqlStoreFactory.ExecuteAsync(sql.Replace("fixture_" + fixture, schema, StringComparison.Ordinal), Ct);
        return schema;
    }

    private static Task<string?> PropertyAsync(string schema, string name) =>
        PostgreSqlStoreFactory.ScalarAsync<string>(
            string.Create(CultureInfo.InvariantCulture, $"SELECT value FROM {schema}.store_props WHERE name = '{name}'"), Ct);

    private static async Task<List<string>> RowsAsync(string schema, IEnumerable<string> tables, string suffix)
    {
        var rows = new List<string>();
        foreach (var table in tables)
        {
            await using var command = PostgreSqlTestServer.DataSource.CreateCommand($"SELECT t::text FROM {schema}.{table}{suffix} t ORDER BY 1");
            await using var reader = await command.ExecuteReaderAsync(Ct);
            while (await reader.ReadAsync(Ct))
            {
                rows.Add(table + " " + reader.GetString(0));
            }
        }
        return rows;
    }
}
