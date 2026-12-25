// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Events;
using ContextIndex.Engine.Storage;
using ContextIndex.Engine.Testing;
using Microsoft.Data.Sqlite;
using OldFormatFixtures;

namespace ContextIndex.Engine.Store.Sqlite.Tests;

/// <summary>
/// Every on-disk format of an earlier engine is converted in place when it is opened, and nothing is lost. The files in <c>OldFormats</c> were
/// written by those engines (tools/old-format-fixtures): 1 is a build of before the first release, the others are the published packages.
/// preview.1 to preview.4 share one layout (the file of preview.3 is in <c>Preview3</c>); preview.5 added facts and conversations; preview.6
/// added the keyword index in memory and protected values.
/// </summary>
public sealed class SqliteUpgradeTests : IAsyncDisposable
{
    private readonly SqliteStoreFactory _factory = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ValueTask DisposeAsync() => _factory.DisposeAsync();

    public static TheoryData<string, int> Fixtures => new()
    {
        { "v1", 1 },
        { "preview1", 2 },
        { "preview5", 2 },
        { "preview6", 2 },
        { "preview6-memory", 2 },
        { "preview6-protected", 2 },
    };

    [Theory]
    [MemberData(nameof(Fixtures))]
    public async Task An_older_file_is_upgraded_in_place_with_everything_it_had(string fixture, int version)
    {
        var path = Copy(fixture);
        var rows = await RowsAsync(path);
        var words = await KeywordIndexAsync(path);
        Assert.Equal(9, rows.Count(row => row.StartsWith("chunks:", StringComparison.Ordinal)));
        Assert.Equal(9, rows.Count(row => row.StartsWith("embeddings:", StringComparison.Ordinal)));
        Assert.Equal(fixture.EndsWith("memory", StringComparison.Ordinal), words.Count == 0);
        var oldId = rows.SingleOrDefault(row => row.StartsWith("store_props: instance_id|", StringComparison.Ordinal))?.Split('|')[1];
        var events = new RecordingEventSink();

        List<string> content;
        await using (var store = Open(path, fixture))
        {
            var result = await EngineStoreOpener.OpenAsync(store, events: events, cancellationToken: Ct);

            Assert.False(result.Info.WasReset);
            Assert.False(result.RebuildRequired);
            Assert.Equal(version, result.Info.UpgradedFromSchemaVersion);
            Assert.Equal(SqliteIndexStore.SchemaVersion, result.Info.SchemaVersion);
            Assert.Null(result.Info.PreviousInstanceId);
            if (oldId is not null)
            {
                Assert.Equal(oldId, result.Info.InstanceId);
            }
            var upgraded = Assert.Single(events.OfType<StoreUpgraded>());
            Assert.Equal((version, SqliteIndexStore.SchemaVersion, result.Info.InstanceId),
                (upgraded.FromSchemaVersion, upgraded.SchemaVersion, upgraded.InstanceId));
            Assert.Empty(events.OfType<IndexReset>());
            content = await OldFormatContent.ReadAsync(store, HasFacts(fixture), Ct);
        }

        // Every row and every word of the keyword index, as before. Version 1 had no id yet and no counter for the ids of passages: the new
        // counter starts after the last one.
        var after = await RowsAsync(path);
        if (version == 1)
        {
            Assert.Equal(["sqlite_sequence: chunks|12"], after.Where(row => row.StartsWith("sqlite_sequence:", StringComparison.Ordinal)));
            after.RemoveAll(row => row.StartsWith("sqlite_sequence:", StringComparison.Ordinal)
                || (oldId is null && row.StartsWith("store_props: instance_id|", StringComparison.Ordinal)));
        }
        Assert.Equal(rows, after);
        Assert.Equal(words, await KeywordIndexAsync(path));
        await CheckIntegrityAsync(path, words.Count > 0);
        // And as a new file with the same content, through the store.
        var fresh = _factory.PathOf("fresh");
        await using (var store = Open(fresh, fixture))
        {
            await EngineStoreOpener.OpenAsync(store, cancellationToken: Ct);
            await Content.FillAsync(store);
            var expected = await OldFormatContent.ReadAsync(store, HasFacts(fixture), Ct);
            Assert.Contains(expected, line => line.StartsWith("keyword order [{", StringComparison.Ordinal));
            Assert.Equal(expected, content);
        }
        // The new file has the facts of the content; an index of before them gets their tables with the first write of facts.
        Assert.Equal(
            (await LayoutAsync(fresh)).Where(line => HasFacts(fixture) || !line.Contains("fact", StringComparison.Ordinal)),
            await LayoutAsync(path));

        // The next open has nothing to do.
        await using (var store = Open(path, fixture))
        {
            var info = await store.OpenAsync(cancellationToken: Ct);
            Assert.Null(info.UpgradedFromSchemaVersion);
            Assert.False(info.WasReset);
            Assert.Equal(content, await OldFormatContent.ReadAsync(store, HasFacts(fixture), Ct));
        }
    }

    [Theory]
    [InlineData("preview5")]
    [InlineData("preview6")]
    public async Task Conversations_in_the_file_stay(string fixture)
    {
        var path = Copy(fixture);
        await using (var store = new SqliteIndexStore(path))
        {
            Assert.NotNull((await store.OpenAsync(cancellationToken: Ct)).UpgradedFromSchemaVersion);
        }
        await using var conversations = new SqliteConversationStore(path, "fixture-user");
        var turns = await conversations.LoadAsync("c1", 10, Ct);
        Assert.Equal(["Where is the order form?", "And the invoice?"], turns.Select(turn => turn.Question));
    }

    [Theory]
    [MemberData(nameof(Fixtures))]
    public async Task An_upgrade_that_is_interrupted_leaves_the_file_as_it_was(string fixture, int version)
    {
        var path = Copy(fixture);
        var rows = await RowsAsync(path);
        var layout = await LayoutAsync(path);
        var words = await KeywordIndexAsync(path);

        await using (var store = new SqliteIndexStore(path)
        {
            KeywordIndex = Location(fixture),
            BeforeUpgradeCommit = () => throw new OperationCanceledException("interrupted"),
        })
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await store.OpenAsync(cancellationToken: Ct));
        }

        Assert.Equal(layout, await LayoutAsync(path));
        Assert.Equal(rows, await RowsAsync(path));
        Assert.Equal(words, await KeywordIndexAsync(path));
        await using var again = Open(path, fixture);
        var info = await again.OpenAsync(cancellationToken: Ct);
        Assert.Equal(version, info.UpgradedFromSchemaVersion);
        Assert.False(info.WasReset);
    }

    [Theory]
    [InlineData("v1", 1)]
    [InlineData("preview6", 2)]
    public async Task Of_several_stores_that_open_at_once_one_upgrades(string fixture, int version)
    {
        var path = Copy(fixture);
        var stores = Enumerable.Range(0, 4).Select(_ => new SqliteIndexStore(path)).ToArray();
        try
        {
            var infos = await Task.WhenAll(stores.Select(store => Task.Run(async () => await store.OpenAsync(cancellationToken: Ct), Ct)));

            Assert.Equal(version, Assert.Single(infos, info => info.UpgradedFromSchemaVersion is not null).UpgradedFromSchemaVersion);
            Assert.DoesNotContain(infos, info => info.WasReset);
            Assert.Equal(9, (await RowsAsync(path)).Count(row => row.StartsWith("chunks:", StringComparison.Ordinal)));
        }
        finally
        {
            foreach (var store in stores)
            {
                await store.DisposeAsync();
            }
        }
    }

    [Theory]
    [InlineData(StoreOpenMode.ReadWrite)]
    [InlineData(StoreOpenMode.ReadOnly)]
    public async Task A_store_that_may_not_upgrade_refuses_version_1_and_leaves_it(StoreOpenMode mode)
    {
        var path = Copy("v1");
        var before = await File.ReadAllBytesAsync(path, Ct);

        await using (var store = new SqliteIndexStore(path))
        {
            var failure = await Assert.ThrowsAsync<StoreUnavailableException>(
                async () => await store.OpenAsync(mode, StoreUpgradePolicy.NoUpgrades, Ct));
            Assert.Equal(EngineMessageCodes.StoreSchemaOutdated, failure.EngineMessage.Code);
        }

        Assert.Equal(before, await File.ReadAllBytesAsync(path, Ct));
    }

    [Fact]
    public async Task A_sealed_edition_of_an_earlier_layout_is_read_as_it_is()
    {
        var path = _factory.PathOf("edition");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Preview3", "edition.db"), path);
        File.SetAttributes(path, FileAttributes.Normal);
        var before = await File.ReadAllBytesAsync(path, Ct);

        await using (var store = new SqliteIndexStore(path))
        {
            var info = await store.OpenAsync(StoreOpenMode.ReadOnly, cancellationToken: Ct);
            Assert.True(info.IsSealed);
            Assert.Null(info.UpgradedFromSchemaVersion);
        }

        Assert.Equal(before, await File.ReadAllBytesAsync(path, Ct));
    }

    private string Copy(string fixture)
    {
        var path = _factory.PathOf(fixture);
        File.Copy(Path.Combine(AppContext.BaseDirectory, "OldFormats", fixture + ".db"), path);
        File.SetAttributes(path, FileAttributes.Normal);
        return path;
    }

    private static bool HasFacts(string fixture) =>
        fixture.StartsWith("preview5", StringComparison.Ordinal) || fixture.StartsWith("preview6", StringComparison.Ordinal);

    private static SqliteKeywordIndexLocation Location(string fixture) =>
        fixture.EndsWith("memory", StringComparison.Ordinal) ? SqliteKeywordIndexLocation.Memory : SqliteKeywordIndexLocation.File;

    private static IndexStoreBase Open(string path, string fixture)
    {
        var store = new SqliteIndexStore(path) { KeywordIndex = Location(fixture) };
        if (!fixture.EndsWith("protected", StringComparison.Ordinal))
        {
            return store;
        }
        // The key of tools/old-format-fixtures, not a secret: the bytes 0 to 31.
        return new ValueProtectingIndexStore(store, new AesGcmStoreValueCodec(Enumerable.Range(0, 32).Select(i => (byte)i).ToArray()));
    }

    private static async Task<List<string>> QueryAsync(string path, params string[] statements)
    {
        await using var connection = await EditionFixture.OpenAsync(path);
        var rows = new List<string>();
        foreach (var sql in statements)
        {
            rows.AddRange((await EditionFixture.ReadAsync(connection, sql)).Select(row => string.Join('|', row)));
        }
        return rows;
    }

    /// <summary>Every row of every table of content, with its ids.</summary>
    private static async Task<List<string>> RowsAsync(string path)
    {
        var present = await QueryAsync(path, "SELECT name FROM sqlite_master WHERE type = 'table'");
        var rows = new List<string>();
        foreach (var table in new[]
        {
            "store_props", "meta", "generations", "sweep_runs", "documents", "chunks", "embeddings", "graph_nodes", "graph_edges",
            "fact_sets", "facts", "fact_state", "chat_turn_1", "run_journal_1", "sqlite_sequence",
        }.Where(present.Contains))
        {
            // A table that was created again can come later in sqlite_sequence.
            rows.AddRange((await QueryAsync(path, $"SELECT * FROM {table}")).Order(StringComparer.Ordinal).Select(row => table + ": " + row));
        }
        return rows;
    }

    /// <summary>Every word of the keyword index in the file, with its passage and position.</summary>
    private static async Task<List<string>> KeywordIndexAsync(string path)
    {
        if ((await QueryAsync(path, "SELECT name FROM sqlite_master WHERE name = 'chunks_fts'")).Count == 0)
        {
            return [];
        }
        await using var connection = await EditionFixture.OpenAsync(path);
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = "CREATE VIRTUAL TABLE temp.words USING fts5vocab('main', 'chunks_fts', 'instance');";
            await command.ExecuteNonQueryAsync(Ct);
        }
        return [.. (await EditionFixture.ReadAsync(connection, "SELECT term, doc, col, offset FROM temp.words ORDER BY term, doc, offset"))
            .Select(row => string.Join('|', row))];
    }

    private static async Task CheckIntegrityAsync(string path, bool hasKeywords)
    {
        Assert.Equal(["ok"], await QueryAsync(path, "PRAGMA integrity_check"));
        if (hasKeywords)
        {
            // Fails when the index does not fit the passages it is built from.
            await EditionFixture.ExecuteAsync(path, "INSERT INTO chunks_fts(chunks_fts, rank) VALUES('integrity-check', 1);");
        }
    }

    /// <summary>All definitions with single spaces; a renamed table leaves nothing behind.</summary>
    private static async Task<List<string>> LayoutAsync(string path) =>
        [.. (await QueryAsync(path,
                "SELECT type || ' ' || name || ' ' || ifnull(sql, '') FROM sqlite_master WHERE name NOT IN ('chat_turn_1', 'run_journal_1') " +
                "AND tbl_name NOT IN ('chat_turn_1', 'run_journal_1')"))
            .Select(row => string.Join(' ', row.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).Replace("\"", "", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal),
            .. (await QueryAsync(path, "PRAGMA user_version")).Select(row => "version " + row)];
}
