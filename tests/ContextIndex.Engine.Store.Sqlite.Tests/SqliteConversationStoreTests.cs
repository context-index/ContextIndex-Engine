// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Text;
using ContextIndex.Engine.Chat;
using ContextIndex.Engine.Storage;
using ContextIndex.Engine.Testing;
using Microsoft.Data.Sqlite;

namespace ContextIndex.Engine.Store.Sqlite.Tests;

[RequiresNative("SQLite")]
public sealed class SqliteConversationStoreContractTests : ManagedConversationStoreContractTests, IAsyncDisposable
{
    private readonly SqliteStoreFactory _files = new();
    private SqliteConversationStore? _store;

    protected override IManagedConversationStore CreateManagedStore() => _store = new SqliteConversationStore(_files.PathOf("chat"), "user-1");

    public async ValueTask DisposeAsync()
    {
        if (_store is not null)
        {
            await _store.DisposeAsync();
        }
        await _files.DisposeAsync();
    }
}

/// <summary>What the SQLite store adds to the contract: restarts, subjects, lists, deletion, damaged rows.</summary>
[RequiresNative("SQLite")]
public sealed class SqliteConversationStoreTests : IAsyncDisposable
{
    private readonly SqliteStoreFactory _files = new();
    private readonly string _path;

    public SqliteConversationStoreTests() => _path = _files.PathOf("chat");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ChatTurn Turn(string question, int minute = 0) =>
        new(question, "answer to " + question) { FinishedAt = new DateTimeOffset(2026, 12, 24, 10, minute, 0, TimeSpan.Zero) };

    [Fact]
    public async Task Conversations_survive_a_restart_and_the_file_is_released()
    {
        await using (var first = new SqliteConversationStore(_path, "u"))
        {
            Assert.False(File.Exists(_path));
            await first.AppendAsync("c", Turn("one"), Ct);
        }
        var moved = _path + ".moved";
        File.Move(_path, moved);
        await using var second = new SqliteConversationStore(moved, "u");
        await second.AppendAsync("c", Turn("two"), Ct);
        Assert.Equal(["one", "two"], (await second.LoadAsync("c", 10, Ct)).Select(turn => turn.Question));
        Assert.Equal((moved, "u"), (second.DatabasePath, second.Subject));
    }

    [Fact]
    public async Task A_subject_sees_and_deletes_only_its_own_conversations()
    {
        await using var ann = new SqliteConversationStore(_path, "ann");
        await using var ben = new SqliteConversationStore(_path, "Ann");
        await ann.AppendAsync("c", Turn("from ann"), Ct);
        await ben.AppendAsync("c", Turn("from ben"), Ct);
        Assert.Equal("from ann", Assert.Single(await ann.LoadAsync("c", 10, Ct)).Question);
        Assert.Equal(1, Assert.Single(await ann.ListAsync(cancellationToken: Ct)).Turns);

        Assert.Equal(1, await ann.DeleteAllAsync(Ct));
        Assert.Empty(await ann.LoadAsync("c", 10, Ct));
        Assert.Equal("from ben", Assert.Single(await ben.LoadAsync("c", 10, Ct)).Question);
        Assert.False(await ann.DeleteAsync("c", Ct));
        Assert.True(await ben.DeleteAsync("c", Ct));
        Assert.Empty(await ben.ListAsync(cancellationToken: Ct));
    }

    [Fact]
    public async Task The_list_has_the_newest_conversation_first()
    {
        await using var store = new SqliteConversationStore(_path, "u");
        await store.AppendAsync("old", Turn("1", 1), Ct);
        await store.AppendAsync("new", Turn("2", 2), Ct);
        await store.AppendAsync("old", Turn("3", 3), Ct);
        await store.AppendAsync("oldest", Turn("4", 0), Ct);
        Assert.Equal(
            [new("old", 2, Turn("", 3).FinishedAt), new("new", 1, Turn("", 2).FinishedAt), new StoredConversation("oldest", 1, Turn("", 0).FinishedAt)],
            await store.ListAsync(cancellationToken: Ct));
        Assert.Equal("old", Assert.Single(await store.ListAsync(1, Ct)).Id);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(async () => await store.ListAsync(0, Ct));
        Assert.Empty(await store.LoadAsync("old", -1, Ct));
    }

    [Fact]
    public async Task Deleted_text_does_not_stay_in_the_files()
    {
        const string secret = "MARKER-the-secret-question";
        await using (var store = new SqliteConversationStore(_path, "u"))
        {
            await store.AppendAsync("c", Turn(secret), Ct);
            await store.AppendAsync("other", Turn("kept-question"), Ct);
            Assert.True(await store.DeleteAsync("c", Ct));
        }
        var content = string.Concat(Directory.GetFiles(Path.GetDirectoryName(_path)!, Path.GetFileName(_path) + "*").Select(file => Encoding.Latin1.GetString(File.ReadAllBytes(file))));
        Assert.Contains("kept-question", content, StringComparison.Ordinal);
        Assert.DoesNotContain(secret, content, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Two_store_objects_number_the_turns_of_one_conversation_without_a_gap()
    {
        await using var a = new SqliteConversationStore(_path, "u");
        await using var b = new SqliteConversationStore(_path, "u");
        await Task.WhenAll(Enumerable.Range(0, 20).Select(i => Task.Run(async () => await (i % 2 == 0 ? a : b).AppendAsync("c", Turn("q" + i), Ct), Ct)));
        await using var connection = new SqliteConnection($"Data Source={_path};Pooling=False");
        await connection.OpenAsync(Ct);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) || '/' || MIN(number) || '/' || MAX(number) FROM chat_turn_1;";
        Assert.Equal("20/1/20", await command.ExecuteScalarAsync(Ct));
    }

    [Fact]
    public async Task Ids_that_could_be_confused_are_refused()
    {
        foreach (var id in new[] { "", new string('x', SqliteConversationStore.MaxIdLength + 1), "a\0b", "a\uD800", "\uDC00\uD800" })
        {
            Assert.ThrowsAny<ArgumentException>(() => new SqliteConversationStore(_path, id));
            await using var store = new SqliteConversationStore(_path, "u");
            await Assert.ThrowsAnyAsync<ArgumentException>(async () => await store.LoadAsync(id, 1, Ct));
            await Assert.ThrowsAnyAsync<ArgumentException>(async () => await store.AppendAsync(id, Turn("q"), Ct));
            await Assert.ThrowsAnyAsync<ArgumentException>(async () => await store.DeleteAsync(id, Ct));
        }
        await using var allowed = new SqliteConversationStore(_path, "🗼 user'; --");
        await allowed.AppendAsync(new string('x', SqliteConversationStore.MaxIdLength), Turn("q"), Ct);
        Assert.Single(await allowed.ListAsync(cancellationToken: Ct));
    }

    [Theory]
    [InlineData("citations = 'x'")]
    [InlineData("citations = 'null'")]
    [InlineData("citations = '[{\"Id\":\"P1\"}]'")]
    [InlineData("finished_ticks = -1")]
    public async Task A_row_the_engine_did_not_write_is_reported_as_damaged(string change)
    {
        await using var store = new SqliteConversationStore(_path, "u");
        await store.AppendAsync("c", Turn("q"), Ct);
        await using (var connection = new SqliteConnection($"Data Source={_path};Pooling=False"))
        {
            await connection.OpenAsync(Ct);
            await using var command = connection.CreateCommand();
            command.CommandText = "UPDATE chat_turn_1 SET " + change;
            await command.ExecuteNonQueryAsync(Ct);
        }
        var failure = await Assert.ThrowsAsync<StoreFailureException>(async () => await store.LoadAsync("c", 1, Ct));
        Assert.Equal(EngineMessageCodes.StoreDamaged, failure.ErrorCode);
    }

    [Fact]
    public async Task A_file_that_is_no_database_gets_a_code_of_the_engine()
    {
        await File.WriteAllTextAsync(_path, new string('x', 5000), Ct);
        await using var store = new SqliteConversationStore(_path, "u");
        var failure = await Assert.ThrowsAsync<StoreFailureException>(async () => await store.LoadAsync("c", 1, Ct));
        Assert.Equal(EngineMessageCodes.StoreDamaged, failure.ErrorCode);
    }

    [Fact]
    public async Task Conversations_in_an_index_file_never_reach_an_edition()
    {
        await using var index = _files.Create("chat");
        await index.OpenAsync(StoreOpenMode.ReadWrite, StoreUpgradePolicy.AllowUpgrades, Ct);
        await using var store = new SqliteConversationStore(((SqliteIndexStore)index).DatabasePath, "u");
        await store.AppendAsync("c", Turn("MARKER-private"), Ct);
        var edition = _files.PathOf("edition");
        await ((SqliteIndexStore)index).SealAsync(edition, Ct);
        Assert.DoesNotContain("MARKER-private", Encoding.Latin1.GetString(await File.ReadAllBytesAsync(edition, Ct)), StringComparison.Ordinal);
        Assert.Single(await store.LoadAsync("c", 1, Ct));
    }

    [Fact]
    public async Task Counting_and_deleting_by_age_reach_only_the_own_subject()
    {
        await using var ann = new SqliteConversationStore(_path, "ann");
        await using var ben = new SqliteConversationStore(_path, "ben");
        await ann.AppendAsync("c", Turn("old of ann", 1), Ct);
        await ben.AppendAsync("c", Turn("new of ben", 9), Ct);
        await ben.AppendAsync("d", Turn("old of ben", 1), Ct);
        // The newer answer of another subject with the same conversation id does not keep it.
        Assert.Equal(1, await ann.DeleteOlderThanAsync(Turn("", 5).FinishedAt, Ct));
        Assert.Equal((0, 2), (await ann.CountAsync(Ct), await ben.CountAsync(Ct)));
        Assert.False(await ann.ExistsAsync("c", Ct));
        Assert.True(await ben.ExistsAsync("c", Ct));
    }

    [Fact]
    public async Task A_delete_by_age_leaves_no_text_in_the_files()
    {
        const string secret = "MARKER-the-old-question";
        await using (var store = new SqliteConversationStore(_path, "u"))
        {
            await store.AppendAsync("old", Turn(secret, 1), Ct);
            await store.AppendAsync("new", Turn("kept-question", 9), Ct);
            Assert.Equal(1, await store.DeleteOlderThanAsync(Turn("", 5).FinishedAt, Ct));
        }
        var content = string.Concat(Directory.GetFiles(Path.GetDirectoryName(_path)!, Path.GetFileName(_path) + "*").Select(file => Encoding.Latin1.GetString(File.ReadAllBytes(file))));
        Assert.Contains("kept-question", content, StringComparison.Ordinal);
        Assert.DoesNotContain(secret, content, StringComparison.Ordinal);
    }

    /// <summary>The statements of 0.1.0-preview.5, written out: a file from then keeps its rows and gains the reasoning columns, once, in place.</summary>
    [Fact]
    public async Task A_file_of_the_first_release_gains_the_reasoning_columns_once()
    {
        const string columnNames = "SELECT group_concat(name, ',') FROM pragma_table_info('chat_turn_1') ORDER BY name;";
        await ExecuteAsync(_path, """
            CREATE TABLE IF NOT EXISTS chat_turn_1(
                id INTEGER PRIMARY KEY,
                subject TEXT NOT NULL,
                conversation_id TEXT NOT NULL,
                number INTEGER NOT NULL,
                finished_ticks INTEGER NOT NULL,
                question TEXT NOT NULL,
                answer TEXT NOT NULL,
                citations TEXT NOT NULL,
                UNIQUE(subject, conversation_id, number));
            CREATE INDEX IF NOT EXISTS chat_turn_1_finished ON chat_turn_1(subject, conversation_id, finished_ticks);
            INSERT INTO chat_turn_1(subject, conversation_id, number, finished_ticks, question, answer, citations) VALUES('u', 'c', 1, 5, 'q', 'a', '[]');
            """);

        await using (var store = new SqliteConversationStore(_path, "u"))
        {
            Assert.Equal(new ConversationSummary("c", 1, new DateTimeOffset(5, TimeSpan.Zero)), Assert.Single(await store.ListPageAsync(10, cancellationToken: Ct)));
            // A row of the old file reads back with no reasoning: the column did not exist when it was written.
            Assert.Null(Assert.Single(await store.LoadAsync("c", 10, Ct)).Reasoning);
            await store.AppendAsync("c", Turn("second") with { Reasoning = "thought about it", ReasoningTime = TimeSpan.FromSeconds(2) }, Ct);
        }
        var migratedColumns = await ScalarAsync(_path, columnNames);

        // Reopening the same file does not try to add the columns again (that would fail: they are already there).
        await using var reopened = new SqliteConversationStore(_path, "u");
        var turns = await reopened.LoadAsync("c", 10, Ct);
        Assert.Equal(["q", "second"], turns.Select(turn => turn.Question));
        Assert.Equal((null, null), (turns[0].Reasoning, turns[0].ReasoningTime));
        Assert.Equal(("thought about it", TimeSpan.FromSeconds(2)), (turns[1].Reasoning, turns[1].ReasoningTime));
        Assert.Equal(migratedColumns, await ScalarAsync(_path, columnNames));

        var fresh = _files.PathOf("fresh");
        await using var created = new SqliteConversationStore(fresh, "u");
        Assert.Equal(0, await created.CountAsync(Ct));
        Assert.Equal(migratedColumns, await ScalarAsync(fresh, columnNames));
    }

    private static async Task ExecuteAsync(string path, string sql) => await ScalarAsync(path, sql + " SELECT '';");

    private static async Task<string> ScalarAsync(string path, string sql)
    {
        await using var connection = new SqliteConnection($"Data Source={path};Pooling=False");
        await connection.OpenAsync(Ct);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return (string)(await command.ExecuteScalarAsync(Ct))!;
    }

    public ValueTask DisposeAsync() => _files.DisposeAsync();
}
