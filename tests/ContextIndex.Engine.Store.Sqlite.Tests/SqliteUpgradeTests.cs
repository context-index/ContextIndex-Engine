// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Events;
using ContextIndex.Engine.Storage;
using ContextIndex.Engine.Testing;
using ContextIndex.Engine.Testing.Processes;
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

    /// <summary>
    /// The process ends with no chance to clean up: once while the conversion runs, with pages of it already in the write-ahead log, and once when
    /// everything is converted and only the commit is missing. Version 2 of the fixture is the earlier layout.
    /// </summary>
    [Theory]
    [InlineData("v1", 1, false)]
    [InlineData("v1", 1, true)]
    [InlineData("preview6", 2, false)]
    [InlineData("preview6", 2, true)]
    public async Task An_upgrade_whose_process_is_killed_loses_nothing(string fixture, int version, bool beforeCommit)
    {
        var path = Copy(fixture);
        await GrowAsync(path);
        var rows = await RowsAsync(path);
        var layout = await LayoutAsync(path);
        var words = await KeywordIndexAsync(path);
        var ready = _factory.PathOf("ready");

        using (var child = new ChildTestProcess(
            typeof(SqliteUpgradeTests), nameof(The_process_that_is_killed), (ChildFile, path), (ChildReady, ready)))
        {
            await child.WaitUntilAsync(
                () => Task.FromResult(File.Exists(ready) || (!beforeCommit && LogLength(path) > SpilledBytes)), Ct);
            await child.KillAsync(Ct);
        }

        // What the process had written is on the disk, and none of it counts.
        Assert.True(LogLength(path) > SpilledBytes);
        // Windows can hold the killed process's file handle for a moment after WaitForExitAsync returns (disk I/O error 10
        // otherwise): retry briefly before the first real SQLite open.
        await WaitUntilOpenableAsync(path, Ct);
        Assert.Equal(layout, await LayoutAsync(path));
        Assert.Equal(rows, await RowsAsync(path));
        Assert.Equal(words, await KeywordIndexAsync(path));
        await CheckUpgradesAsync(path, version, rows, words);
    }

    /// <summary>Not a test of its own: the process that <see cref="An_upgrade_whose_process_is_killed_loses_nothing"/> ends.</summary>
    [Fact]
    public async Task The_process_that_is_killed()
    {
        var path = Environment.GetEnvironmentVariable(ChildFile);
        Assert.SkipWhen(path is null, "Runs only as the child process of the test that kills an upgrade.");
        await using var store = new SqliteIndexStore(path!)
        {
            BeforeUpgradeCommit = async () =>
            {
                await File.WriteAllTextAsync(Environment.GetEnvironmentVariable(ChildReady)!, "", Ct);
                await Task.Delay(Timeout.Infinite, Ct);
            },
        };
        await store.OpenAsync(cancellationToken: Ct);
    }

    /// <summary>The token of the open is cancelled while the conversion runs, as when a host stops an upgrade in the background.</summary>
    [Theory]
    [InlineData("v1", 1)]
    [InlineData("preview6", 2)]
    public async Task An_upgrade_that_is_cancelled_leaves_the_file_as_it_was(string fixture, int version)
    {
        var path = Copy(fixture);
        await GrowAsync(path);
        var rows = await RowsAsync(path);
        var layout = await LayoutAsync(path);
        var words = await KeywordIndexAsync(path);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        await using (var store = new SqliteIndexStore(path) { BeforeUpgradeCommit = () => cancelled.Task })
        {
            var open = Task.Run(async () => await store.OpenAsync(cancellationToken: cancel.Token), Ct);
            while (LogLength(path) <= SpilledBytes && !open.IsCompleted)
            {
                await Task.Delay(1, Ct);
            }
            await cancel.CancelAsync();
            cancelled.SetResult();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => open);
        }

        Assert.Equal(layout, await LayoutAsync(path));
        Assert.Equal(rows, await RowsAsync(path));
        Assert.Equal(words, await KeywordIndexAsync(path));
        await CheckUpgradesAsync(path, version, rows, words);
    }

    /// <summary>
    /// A process killed, or cancelled, after a shrink's conversion is committed but before the VACUUM that reclaims its freed pages leaves
    /// the file exactly that way: converted, and still bloated. The marker written inside that same commit is what the next writable open
    /// finds, so it still reports the upgrade and finishes the VACUUM, instead of the freed pages staying unreclaimed forever (R11e):
    /// "preview1" exercises the layout compaction of <c>TryCompactAsync</c>, "v1" the schema upgrade of <c>ConvertVersion1Async</c>, whose own
    /// VACUUM runs through the same recovery because <c>TryCompactAsync</c> always follows it on a writable open.
    /// </summary>
    [Theory]
    [InlineData("preview1", 2)]
    [InlineData("v1", 1)]
    public async Task A_kill_between_the_commit_and_the_VACUUM_still_shrinks_on_the_next_open(string fixture, int version)
    {
        var path = Copy(fixture);
        await GrowAsync(path);
        var rows = await RowsAsync(path);
        var words = await KeywordIndexAsync(path);

        await using (var store = new SqliteIndexStore(path) { BeforeShrinkVacuum = () => throw new OperationCanceledException("interrupted") })
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await store.OpenAsync(cancellationToken: Ct));
        }

        // The conversion committed; only the VACUUM is missing, so the freed pages are still there.
        Assert.True(await FreelistCountAsync(path) > 50);

        await using var again = new SqliteIndexStore(path);
        var info = await again.OpenAsync(cancellationToken: Ct);

        Assert.Equal(version, info.UpgradedFromSchemaVersion);
        Assert.False(info.WasReset);
        static bool Kept(string row) => !row.StartsWith("sqlite_sequence:", StringComparison.Ordinal)
            && !row.StartsWith("store_props: instance_id|", StringComparison.Ordinal)
            && !row.StartsWith("store_props: shrink_pending|", StringComparison.Ordinal);
        Assert.Equal(rows.Where(Kept), (await RowsAsync(path)).Where(Kept));
        Assert.Equal(words, await KeywordIndexAsync(path));
        Assert.True(await FreelistCountAsync(path) <= 1);
        await CheckIntegrityAsync(path, words.Count > 0);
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

    /// <summary>
    /// The same race as <see cref="Of_several_stores_that_open_at_once_one_upgrades"/>, triggered the same way but through differently
    /// spelled paths of the one file (the gate must see through that): the per-file gate used to key on the raw, unresolved path, so these
    /// opens got a semaphore each instead of sharing one, and raced exactly as before R11e.
    /// </summary>
    [Theory]
    [InlineData("v1", 1)]
    [InlineData("preview6", 2)]
    public async Task Of_several_stores_that_open_the_same_file_under_different_spellings_one_upgrades(string fixture, int version)
    {
        var path = Copy(fixture);
        var directory = Path.GetDirectoryName(path)!;
        var fileName = Path.GetFileName(path);
        string[] paths =
        [
            path,
            Path.Combine(directory, ".", fileName),
            Path.Combine(directory, ".", ".", fileName),
            Path.Combine(directory, "..", Path.GetFileName(directory), fileName),
        ];
        // Four spellings of the one file, confirmed here independently of the gate this test exercises.
        Assert.Single(paths.Select(Path.GetFullPath).Distinct(StringComparer.Ordinal));
        var stores = paths.Select(p => new SqliteIndexStore(p)).ToArray();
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

    /// <summary>
    /// The window <see cref="A_kill_between_the_commit_and_the_VACUUM_still_shrinks_on_the_next_open"/> shows for one path string: a second
    /// open that starts between a shrink's commit and its VACUUM must not see the still-set marker and also report the shrink, the exact
    /// double-report R11e's chained fix closed. Opening the same file under a different spelling must be refused the same window: the gate
    /// has to key on the resolved path, not the raw one, or this second open is not waiting for the gate at all and races the marker.
    /// </summary>
    [Theory]
    [InlineData("preview1", 2)]
    [InlineData("v1", 1)]
    public async Task A_second_spelling_of_the_same_file_waits_out_the_shrink_window_too(string fixture, int version)
    {
        var path = Copy(fixture);
        await GrowAsync(path);
        var otherPath = Path.Combine(Path.GetDirectoryName(path)!, ".", Path.GetFileName(path));
        Assert.Equal(Path.GetFullPath(path), Path.GetFullPath(otherPath));

        var reachedVacuum = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseVacuum = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var first = new SqliteIndexStore(path)
        {
            BeforeShrinkVacuum = async () =>
            {
                reachedVacuum.SetResult();
                await releaseVacuum.Task;
            },
        };
        await using var second = new SqliteIndexStore(otherPath);

        var firstOpen = Task.Run(async () => await first.OpenAsync(cancellationToken: Ct), Ct);
        await reachedVacuum.Task;
        // "first" committed the conversion and is paused right before the VACUUM that clears the shrink marker: a gate shared with
        // "second"'s differently spelled path must still make it wait here, instead of reading the still-set marker and also reporting the shrink.
        var secondOpen = Task.Run(async () => await second.OpenAsync(cancellationToken: Ct), Ct);
        var secondFinishedEarly = await Task.WhenAny(secondOpen, Task.Delay(TimeSpan.FromMilliseconds(300), Ct)) == secondOpen;

        releaseVacuum.SetResult();
        var infos = await Task.WhenAll(firstOpen, secondOpen);

        Assert.False(secondFinishedEarly, "The second open of the same file, under a different spelling, finished before the first released the shrink gate.");
        Assert.Equal(version, Assert.Single(infos, info => info.UpgradedFromSchemaVersion is not null).UpgradedFromSchemaVersion);
        Assert.DoesNotContain(infos, info => info.WasReset);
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

    private const string ChildFile = "CONTEXTINDEX_TEST_UPGRADE_FILE";
    private const string ChildReady = "CONTEXTINDEX_TEST_UPGRADE_READY";

    /// <summary>More than the page cache of a connection holds, so a part of the transaction is in the log.</summary>
    private const long SpilledBytes = 1024 * 1024;

    private static long LogLength(string path) => new FileInfo(path + "-wal") is { Exists: true } log ? log.Length : 0;

    /// <summary>Retries a real read for up to 15 s: on Windows a just-killed process's file handle can still be held by
    /// the OS for a moment after <c>WaitForExitAsync</c> returns, and the first read of the WAL after that sees SQLite
    /// error 10 (disk I/O). A bare open never touches the WAL content, so it does not detect this; a query does.</summary>
    private static async Task WaitUntilOpenableAsync(string path, CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (true)
        {
            try
            {
                await using var connection = new SqliteConnection($"Data Source={path}");
                await connection.OpenAsync(cancellationToken);
                await using var command = connection.CreateCommand();
                command.CommandText = "PRAGMA quick_check;";
                await command.ExecuteScalarAsync(cancellationToken);
                return;
            }
            catch (SqliteException ex) when (ex.SqliteErrorCode == 10 && DateTime.UtcNow < deadline)
            {
                await Task.Delay(50, cancellationToken);
            }
        }
    }

    /// <summary>Passages with vectors beside those of the fixture, in its tables, so that a conversion takes a while.</summary>
    private static Task GrowAsync(string path) => EditionFixture.ExecuteAsync(path,
        "WITH RECURSIVE n(i) AS (SELECT 1000 UNION ALL SELECT i + 1 FROM n WHERE i < 6999) " +
        "INSERT INTO chunks(id, document_id, ordinal, text, text_hash) SELECT i, 1, i, 'passage ' || hex(randomblob(300)), 'h' || i FROM n;" +
        "INSERT INTO chunks_fts(rowid, search_text) SELECT id, text FROM chunks WHERE id >= 1000;" +
        "INSERT INTO embeddings(chunk_id, model, dimensions, vector) SELECT id, 'model-a', 384, randomblob(1536) FROM chunks WHERE id >= 1000;");

    /// <summary>The next open upgrades what an interrupted one left, with every passage, vector and word.</summary>
    private static async Task CheckUpgradesAsync(string path, int version, List<string> rows, List<string> words)
    {
        await using (var store = new SqliteIndexStore(path))
        {
            var info = await store.OpenAsync(cancellationToken: Ct);
            Assert.Equal(version, info.UpgradedFromSchemaVersion);
            Assert.False(info.WasReset);
        }

        // The id and the counter of version 1 are new; everything else is as it was.
        static bool Kept(string row) => !row.StartsWith("sqlite_sequence:", StringComparison.Ordinal)
            && !row.StartsWith("store_props: instance_id|", StringComparison.Ordinal);
        Assert.Equal(rows.Where(Kept), (await RowsAsync(path)).Where(Kept));
        Assert.Equal(words, await KeywordIndexAsync(path));
        await CheckIntegrityAsync(path, hasKeywords: true);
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

    /// <summary>The pages a <c>VACUUM</c> of the file would reclaim: near 0 once one has actually run.</summary>
    private static async Task<long> FreelistCountAsync(string path) => long.Parse(Assert.Single(await QueryAsync(path, "PRAGMA freelist_count")));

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
