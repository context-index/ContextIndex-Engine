// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Text.Json;
using System.Text.Json.Serialization;
using ContextIndex.Engine.Chat;
using Dapper;
using Microsoft.Data.Sqlite;

namespace ContextIndex.Engine.Store.Sqlite;

/// <summary>A conversation in a <see cref="SqliteConversationStore"/>.</summary>
/// <param name="Id">The id the application gave it.</param>
/// <param name="Turns">How many turns it has.</param>
/// <param name="LastFinishedAt">When its last answer was finished.</param>
public sealed record StoredConversation(string Id, int Turns, DateTimeOffset LastFinishedAt);

/// <summary>
/// Conversations in an SQLite file; they survive a restart. A store object sees one subject: the user, the course or whatever else the
/// application keeps apart. Equal conversation ids of two subjects are two conversations, and no call reaches another subject. Many objects,
/// also of several processes, can use one file. Use a file of its own, not the index file: conversations are private and an index is made
/// again at any time. The file is not encrypted. Thread-safe.
/// </summary>
public sealed class SqliteConversationStore : IManagedConversationStore, IAsyncDisposable
{
    /// <summary>The longest subject and the longest conversation id, in UTF-16 code units.</summary>
    public const int MaxIdLength = 256;

    // The version is part of the name, because user_version belongs to the index schema.
    internal const string TableName = "chat_turn_1";

    private const string CreateTable = """
        CREATE TABLE IF NOT EXISTS chat_turn_1(
            id INTEGER PRIMARY KEY,
            subject TEXT NOT NULL,
            conversation_id TEXT NOT NULL,
            number INTEGER NOT NULL,
            finished_ticks INTEGER NOT NULL,
            question TEXT NOT NULL,
            answer TEXT NOT NULL,
            citations TEXT NOT NULL,
            reasoning TEXT NULL,
            reasoning_ticks INTEGER NULL,
            UNIQUE(subject, conversation_id, number));
        CREATE INDEX IF NOT EXISTS chat_turn_1_finished ON chat_turn_1(subject, conversation_id, finished_ticks);
        """;

    /// <summary>A file of an older version of the engine has <c>chat_turn_1</c> without these two columns.</summary>
    private static async Task AddReasoningColumnsAsync(SqliteConnection connection, CancellationToken cancellationToken)
    {
        var columns = await connection.QueryAsync<string>(
            new CommandDefinition("SELECT name FROM pragma_table_info('chat_turn_1');", cancellationToken: cancellationToken));
        var present = new HashSet<string>(columns, StringComparer.Ordinal);
        if (!present.Contains("reasoning"))
        {
            await connection.ExecuteAsync(
                new CommandDefinition("ALTER TABLE chat_turn_1 ADD COLUMN reasoning TEXT NULL;", cancellationToken: cancellationToken));
        }
        if (!present.Contains("reasoning_ticks"))
        {
            await connection.ExecuteAsync(
                new CommandDefinition("ALTER TABLE chat_turn_1 ADD COLUMN reasoning_ticks INTEGER NULL;", cancellationToken: cancellationToken));
        }
    }

    /// <summary>What is deleted is overwritten, and does not stay in the write-ahead log.</summary>
    private const string EraseBefore = "PRAGMA secure_delete = ON; ";
    private const string EraseAfter = " PRAGMA wal_checkpoint(TRUNCATE);";

    private static readonly JsonSerializerOptions Json = new()
    {
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Skip,
    };

    private readonly SqliteSideFile _file;

    /// <summary>Creates a store for the conversations of one subject; the file is created when it is first needed.</summary>
    /// <param name="databasePath">Path of the database file.</param>
    /// <param name="subject">
    /// Whose conversations these are, 1 to <see cref="MaxIdLength"/> code units; compared exactly. It is an id of the application, which checks
    /// before that the user may act for it.
    /// </param>
    public SqliteConversationStore(string databasePath, string subject)
    {
        CheckId(subject, nameof(subject));
        _file = new SqliteSideFile(databasePath, CreateTable, AddReasoningColumnsAsync);
        Subject = subject;
    }

    /// <summary>Path of the database file.</summary>
    public string DatabasePath => _file.DatabasePath;

    /// <summary>Whose conversations these are.</summary>
    public string Subject { get; }

    /// <inheritdoc/>
    public async ValueTask<IReadOnlyList<ChatTurn>> LoadAsync(string conversationId, int maxTurns, CancellationToken cancellationToken = default)
    {
        CheckId(conversationId, nameof(conversationId));
        // SQLite reads a negative limit as "no limit".
        var limit = Math.Max(0, maxTurns);
        return await _file.RunAsync<IReadOnlyList<ChatTurn>>(async connection =>
        {
            var rows = await SqliteFailures.StoredAsync(connection.QueryAsync<Row>(new CommandDefinition(
                """
                SELECT question AS Question, answer AS Answer, citations AS Citations, finished_ticks AS FinishedTicks,
                    reasoning AS Reasoning, reasoning_ticks AS ReasoningTicks FROM chat_turn_1
                WHERE subject = @Subject AND conversation_id = @conversationId ORDER BY number DESC LIMIT @limit;
                """,
                new { Subject, conversationId, limit }, cancellationToken: cancellationToken)));
            return [.. rows.Reverse().Select(row => SqliteFailures.Stored(row, static row => row.ToTurn()))];
        }, cancellationToken);
    }

    /// <inheritdoc/>
    public async ValueTask AppendAsync(string conversationId, ChatTurn turn, CancellationToken cancellationToken = default)
    {
        CheckId(conversationId, nameof(conversationId));
        ArgumentNullException.ThrowIfNull(turn);
        var citations = JsonSerializer.Serialize(turn.Citations.Select(StoredSource.From), Json);
        var reasoningTicks = turn.ReasoningTime?.Ticks;
        // One statement, so that two processes cannot give the same number.
        await _file.RunAsync(
            connection => connection.ExecuteAsync(new CommandDefinition(
                """
                INSERT INTO chat_turn_1(subject, conversation_id, number, finished_ticks, question, answer, citations, reasoning, reasoning_ticks)
                SELECT @Subject, @conversationId, COALESCE(MAX(number), 0) + 1, @ticks, @Question, @Answer, @citations, @reasoning, @reasoningTicks
                FROM chat_turn_1 WHERE subject = @Subject AND conversation_id = @conversationId;
                """,
                new
                {
                    Subject, conversationId, ticks = turn.FinishedAt.UtcTicks, turn.Question, turn.Answer, citations,
                    reasoning = turn.Reasoning, reasoningTicks,
                },
                cancellationToken: cancellationToken)),
            cancellationToken);
    }

    /// <summary>The conversations of the subject, the one with the newest answer first.</summary>
    /// <param name="limit">The most conversations to return, at least 1.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    public async ValueTask<IReadOnlyList<StoredConversation>> ListAsync(int limit = 100, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        var page = await ListPageAsync(limit, null, cancellationToken);
        return [.. page.Select(summary => new StoredConversation(summary.Id, summary.Turns, summary.LastFinishedAt))];
    }

    /// <inheritdoc/>
    public async ValueTask<IReadOnlyList<ConversationSummary>> ListPageAsync(
        int limit, ConversationSummary? after = null, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        if (after is not null)
        {
            CheckId(after.Id, nameof(after));
        }
        var (afterTicks, afterId) = (after?.LastFinishedAt.UtcTicks, after?.Id);
        return await _file.RunAsync<IReadOnlyList<ConversationSummary>>(async connection =>
        {
            var rows = await SqliteFailures.StoredAsync(connection.QueryAsync<(string Id, long Turns, long Ticks)>(new CommandDefinition(
                """
                SELECT conversation_id, COUNT(*), MAX(finished_ticks) FROM chat_turn_1 WHERE subject = @Subject
                GROUP BY conversation_id
                HAVING @afterTicks IS NULL OR MAX(finished_ticks) < @afterTicks OR (MAX(finished_ticks) = @afterTicks AND conversation_id > @afterId)
                ORDER BY MAX(finished_ticks) DESC, conversation_id LIMIT @limit;
                """,
                new { Subject, afterTicks, afterId, limit }, cancellationToken: cancellationToken)));
            return [.. rows.Select(row => SqliteFailures.Stored(
                row, static row => new ConversationSummary(row.Id, checked((int)row.Turns), new DateTimeOffset(row.Ticks, TimeSpan.Zero))))];
        }, cancellationToken);
    }

    /// <inheritdoc/>
    public ValueTask<int> CountAsync(CancellationToken cancellationToken = default) => _file.RunAsync(
        connection => connection.ExecuteScalarAsync<int>(new CommandDefinition(
            "SELECT COUNT(DISTINCT conversation_id) FROM chat_turn_1 WHERE subject = @Subject;",
            new { Subject }, cancellationToken: cancellationToken)),
        cancellationToken);

    /// <inheritdoc/>
    public async ValueTask<bool> ExistsAsync(string conversationId, CancellationToken cancellationToken = default)
    {
        CheckId(conversationId, nameof(conversationId));
        return await _file.RunAsync(
            connection => connection.ExecuteScalarAsync<bool>(new CommandDefinition(
                "SELECT EXISTS(SELECT 1 FROM chat_turn_1 WHERE subject = @Subject AND conversation_id = @conversationId);",
                new { Subject, conversationId }, cancellationToken: cancellationToken)),
            cancellationToken);
    }

    /// <summary>Deletes a conversation of the subject and overwrites its text in the file; false when there was none.</summary>
    public async ValueTask<bool> DeleteAsync(string conversationId, CancellationToken cancellationToken = default)
    {
        CheckId(conversationId, nameof(conversationId));
        return await DeleteTurnsAsync(" AND conversation_id = @conversationId", new { Subject, conversationId }, cancellationToken) > 0;
    }

    /// <summary>
    /// Deletes the conversations of the subject whose newest answer was finished before <paramref name="cutoff"/>, each as a whole, and overwrites
    /// their text in the file. A turn appended without <see cref="ChatTurn.FinishedAt"/> counts as older than any time.
    /// </summary>
    /// <param name="cutoff">Conversations last answered before this moment are deleted; one answered exactly then stays.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The number of deleted turns.</returns>
    public ValueTask<int> DeleteOlderThanAsync(DateTimeOffset cutoff, CancellationToken cancellationToken = default) => DeleteTurnsAsync(
        // One statement, so that an answer another process appends is counted before the conversation is chosen.
        """
         AND conversation_id IN (
            SELECT conversation_id FROM chat_turn_1 WHERE subject = @Subject GROUP BY conversation_id HAVING MAX(finished_ticks) < @ticks)
        """,
        new { Subject, ticks = cutoff.UtcTicks }, cancellationToken);

    /// <summary>Deletes all conversations of the subject, for example with the account of a user, and overwrites their text in the file.</summary>
    /// <returns>The number of deleted turns.</returns>
    public ValueTask<int> DeleteAllAsync(CancellationToken cancellationToken = default) => DeleteTurnsAsync("", new { Subject }, cancellationToken);

    /// <summary>Closes the pooled connections, so that the file can be moved or deleted.</summary>
    public ValueTask DisposeAsync()
    {
        _file.Release();
        return ValueTask.CompletedTask;
    }

    private ValueTask<int> DeleteTurnsAsync(string condition, object parameters, CancellationToken cancellationToken) => _file.RunAsync(
        async connection =>
        {
            await connection.ExecuteAsync(new CommandDefinition(EraseBefore, cancellationToken: cancellationToken));
            var deleted = await connection.ExecuteAsync(new CommandDefinition(
                "DELETE FROM chat_turn_1 WHERE subject = @Subject" + condition + ";", parameters, cancellationToken: cancellationToken));
            // While somebody reads, the log stays until the next checkpoint: no error.
            await connection.ExecuteAsync(new CommandDefinition(EraseAfter, cancellationToken: cancellationToken));
            return deleted;
        },
        cancellationToken);

    /// <summary>
    /// Half a surrogate pair is refused: SQLite would store every one as the same replacement character, and two ids would become one.
    /// </summary>
    private static void CheckId(string id, string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(id, name);
        if (id.Length > MaxIdLength || id.Contains('\0', StringComparison.Ordinal) || HasLoneSurrogate(id))
        {
            throw new ArgumentException("An id has 1 to 256 code units, no U+0000 and no half of a surrogate pair.", name);
        }
    }

    private static bool HasLoneSurrogate(string text)
    {
        for (var i = 0; i < text.Length; i++)
        {
            if (char.IsSurrogate(text[i]) && !(i + 1 < text.Length && char.IsSurrogatePair(text[i], text[++i])))
            {
                return true;
            }
        }
        return false;
    }

    private sealed class Row
    {
        public string Question { get; set; } = string.Empty;

        public string Answer { get; set; } = string.Empty;

        public string Citations { get; set; } = string.Empty;

        public long FinishedTicks { get; set; }

        public string? Reasoning { get; set; }

        public long? ReasoningTicks { get; set; }

        public ChatTurn ToTurn() => new(Question, Answer)
        {
            Citations = [.. (JsonSerializer.Deserialize<List<StoredSource>>(Citations, Json) ?? throw SqliteFailures.Damaged()).Select(source => source.ToSource())],
            FinishedAt = new DateTimeOffset(FinishedTicks, TimeSpan.Zero),
            Reasoning = Reasoning,
            ReasoningTime = ReasoningTicks is { } ticks ? TimeSpan.FromTicks(ticks) : null,
        };
    }

    /// <summary>The stored form of a <see cref="ChatSource"/>: without the ids that are valid only until the next write of the document.</summary>
    private sealed record StoredSource(
        string Id, string Text, string? StoreId, string Collection, Guid Source, string Key, int Ordinal, string Hash, string Kind, string? Title,
        IReadOnlyList<string>? Headings, int? FirstLine, int? LastLine, int? Page)
    {
        public static StoredSource From(ChatSource source)
        {
            var (citation, passage) = (source.Citation, source.Citation.Passage);
            return new StoredSource(
                source.Id, source.Text, source.StoreId, passage.CollectionId, passage.SourceId, passage.DocumentKey, passage.Ordinal, passage.TextHash,
                citation.Kind, citation.Title, citation.HeadingPath, citation.Lines?.Start, citation.Lines?.End, citation.Page);
        }

        public ChatSource ToSource() => new(
            Id,
            new Citation(new PassageRef(Collection, Source, Key, Ordinal, Hash), Kind)
            {
                Title = Title,
                HeadingPath = Headings,
                Lines = (FirstLine, LastLine) is ({ } first, { } last) ? new LineRange(first, last) : null,
                Page = Page,
            },
            Text)
        {
            StoreId = StoreId, DocumentId = 0, ChunkId = 0,
        };
    }
}
