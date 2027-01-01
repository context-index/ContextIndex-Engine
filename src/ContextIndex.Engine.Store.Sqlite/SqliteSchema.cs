// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Collections.Concurrent;
using Dapper;
using Microsoft.Data.Sqlite;

namespace ContextIndex.Engine.Store.Sqlite;

/// <summary>
/// The schema of <see cref="SqliteIndexStore"/>. An older file is converted in place when it is opened (SqliteSchema.Upgrade.cs); it is
/// dropped and recreated only when its content cannot be converted.
/// <para>
/// Version <see cref="SqliteIndexStore.SchemaVersion"/> has two layouts of the vectors and of the keyword index. Files are created with the
/// compact one, and those of 0.1.0-preview.6 and earlier are converted to it. The statements of the store are the same for both, also those
/// of the earlier engines, so no new version is needed, and a store that may not upgrade works with the earlier layout.
/// </para>
/// </summary>
internal static partial class SqliteSchema
{
    /// <summary>
    /// Property with a random id written whenever the schema is created (public as <c>StoreInfo.InstanceId</c>): it tells the content before a reset from the content after
    /// it. Files created before the property existed get one at their next read-write open.
    /// </summary>
    public const string InstanceProperty = "instance_id";

    private const string Tokenizer = """
        tokenize = "unicode61 remove_diacritics 0 categories 'L* N* Co M*'"
        """;

    /// <summary>
    /// The keyword index of a file. A file whose keyword index is in memory does not have it. It keeps no text of its own: it reads that of a
    /// passage through a view, also to take its words out again. So a passage is in <c>chunks</c> before it is added and until it is removed.
    /// <c>contentless_delete</c> would not need the view, but it changes the scores after deletions and keeps the words of deleted passages.
    /// </summary>
    public const string CreateKeywordIndex = $"""
        CREATE VIEW chunk_search(id, search_text) AS SELECT id, IFNULL(search_text, text) FROM chunks;
        CREATE VIRTUAL TABLE chunks_fts USING fts5(
            search_text,
            content = 'chunk_search', content_rowid = 'id',
            {Tokenizer});
        """;

    /// <summary>
    /// The keyword index with a copy of its text: the one of <see cref="MemoryKeywordIndex"/>, which has no passages to read it from, and of
    /// files of the earlier layout.
    /// </summary>
    public const string CreateKeywordIndexWithText = $"""
        CREATE VIRTUAL TABLE chunks_fts USING fts5(
            search_text,
            {Tokenizer});
        """;

    private const string DropKeywordIndex = "DROP TABLE IF EXISTS chunks_fts; DROP VIEW IF EXISTS chunk_search;";

    /// <summary>
    /// A table with row ids: in a <c>WITHOUT ROWID</c> table a row of more than about a quarter of a page continues on overflow pages of its
    /// own, so every vector of 384 numbers or more took more than a whole page.
    /// </summary>
    private const string CreateEmbeddings = """
        CREATE TABLE embeddings(
            chunk_id INTEGER NOT NULL,
            model TEXT NOT NULL,
            dimensions INTEGER NOT NULL,
            vector BLOB NOT NULL,
            UNIQUE(chunk_id, model));
        """;

    /// <summary>The table of the vectors in files of the earlier layout.</summary>
    private const string CreateEmbeddingsWithoutRowIds = """
        CREATE TABLE embeddings(
            chunk_id INTEGER NOT NULL,
            model TEXT NOT NULL,
            dimensions INTEGER NOT NULL,
            vector BLOB NOT NULL,
            PRIMARY KEY(chunk_id, model)) WITHOUT ROWID;
        """;

    /// <summary>The passages: a table of its own, because the upgrade of version 1 creates it again.</summary>
    private const string CreateChunks = """
        CREATE TABLE chunks(
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            document_id INTEGER NOT NULL,
            ordinal INTEGER NOT NULL,
            text TEXT NOT NULL,
            search_text TEXT,
            text_hash TEXT NOT NULL,
            line_start INTEGER,
            line_end INTEGER,
            heading_path TEXT,
            page INTEGER,
            UNIQUE(document_id, ordinal));
        CREATE INDEX chunks_text_hash ON chunks(text_hash);
        """;

    /// <summary>Everything but the table of the vectors and the keyword index, which differ between the two layouts.</summary>
    private const string CreateTables = $"""
        CREATE TABLE store_props(name TEXT PRIMARY KEY, value TEXT NOT NULL) WITHOUT ROWID;
        CREATE TABLE meta(key TEXT PRIMARY KEY, value TEXT NOT NULL) WITHOUT ROWID;
        CREATE TABLE generations(collection_id TEXT PRIMARY KEY, generation INTEGER NOT NULL) WITHOUT ROWID;
        CREATE TABLE sweep_runs(
            collection_id TEXT NOT NULL,
            source_id TEXT NOT NULL,
            last_run INTEGER NOT NULL,
            PRIMARY KEY(collection_id, source_id)) WITHOUT ROWID;
        CREATE TABLE documents(
            id INTEGER PRIMARY KEY,
            collection_id TEXT NOT NULL,
            source_id TEXT NOT NULL,
            doc_key TEXT NOT NULL,
            kind TEXT NOT NULL,
            content_hash TEXT NOT NULL,
            change_token TEXT,
            title TEXT,
            language TEXT,
            analyzer_fingerprint TEXT,
            attributes TEXT,
            chunk_count INTEGER NOT NULL,
            seen_run INTEGER NOT NULL DEFAULT 0,
            UNIQUE(collection_id, source_id, doc_key));
        CREATE INDEX documents_collection_kind ON documents(collection_id, kind);
        {CreateChunks}
        CREATE TABLE graph_nodes(
            collection_id TEXT NOT NULL,
            node_id TEXT NOT NULL,
            kind TEXT NOT NULL,
            label TEXT NOT NULL,
            source_id TEXT,
            doc_key TEXT,
            PRIMARY KEY(collection_id, node_id)) WITHOUT ROWID;
        CREATE TABLE graph_edges(
            id INTEGER PRIMARY KEY,
            collection_id TEXT NOT NULL,
            from_id TEXT NOT NULL,
            to_id TEXT NOT NULL,
            kind TEXT NOT NULL);
        CREATE INDEX graph_edges_collection ON graph_edges(collection_id);
        """;

    private const string CreateVectorIndex = "CREATE INDEX embeddings_model ON embeddings(model, chunk_id);";

    private static readonly string[] Tables =
    [
        "store_props", "meta", "generations", "sweep_runs", "documents", "chunks", "chunks_fts", "embeddings", "graph_nodes",
        "graph_edges", .. SqliteFactSchema.Tables,
    ];

    /// <summary>
    /// Brings an older file to the current version. Content that this engine can convert stays as it is (<see cref="CanConvertAsync"/>);
    /// otherwise every table is dropped and the current ones are created. After a drop two counters continue, because vector indexes of other
    /// open stores and processes still compare with them: generations rise by one, so none returns to a value from before the
    /// reset, and chunk ids are not reused, so an incremental refresh cannot keep an old vector under a new chunk's id.
    /// The version is read under the write lock. Nothing changes when it is already current or newer: another store updated the
    /// file first and may have written to it. <paramref name="beforeDrop"/> gets the version of older content before it is dropped; an
    /// exception of it keeps the content. <paramref name="beforeUpgradeCommit"/> runs when the content is converted and not yet committed; an
    /// exception of it, like any other failure of the conversion, leaves the file as it was.
    /// </summary>
    public static async Task<SchemaUpdate> UpdateIfOlderAsync(
        SqliteConnection connection, Func<long, Task>? beforeDrop, Func<Task>? beforeUpgradeCommit, CancellationToken cancellationToken)
    {
        // journal_mode cannot change inside a transaction: set it first.
        await connection.ExecuteAsync(new CommandDefinition("PRAGMA journal_mode = WAL;", cancellationToken: cancellationToken));
        // BEGIN IMMEDIATE: takes the write lock before the version is read.
        await using var transaction = connection.BeginTransaction(deferred: false);
        var found = await connection.ExecuteScalarAsync<long>("PRAGMA user_version;", transaction: transaction);
        if (found >= SqliteIndexStore.SchemaVersion)
        {
            return new SchemaUpdate(found, Upgraded: false, PreviousInstanceId: null);
        }
        if (await CanConvertAsync(connection, transaction, found))
        {
            await ConvertVersion1Async(connection, transaction, found, cancellationToken);
            await WriteVersionAsync(connection, transaction);
            if (beforeUpgradeCommit is not null)
            {
                await beforeUpgradeCommit();
            }
            await transaction.CommitAsync(cancellationToken);
            return new SchemaUpdate(found, Upgraded: true, PreviousInstanceId: null);
        }
        if (found > 0 && beforeDrop is not null)
        {
            await beforeDrop(found);
        }
        var previousInstanceId = await TableExistsAsync(connection, transaction, "store_props")
            ? await connection.ExecuteScalarAsync<string?>(
                "SELECT value FROM store_props WHERE name = @name;", new { name = InstanceProperty }, transaction)
            : null;
        IEnumerable<(string Collection, long Generation)> generations = await TableExistsAsync(connection, transaction, "generations")
            ? await SqliteFailures.StoredAsync(connection.QueryAsync<(string, long)>(
                "SELECT collection_id, generation FROM generations;", transaction: transaction))
            : [];
        // SQLite creates sqlite_sequence with the first AUTOINCREMENT table and removes a table's row when it is dropped.
        var lastChunkId = await TableExistsAsync(connection, transaction, "sqlite_sequence")
            ? await connection.ExecuteScalarAsync<long?>(
                "SELECT seq FROM sqlite_sequence WHERE name = 'chunks';", transaction: transaction)
            : null;
        // The keyword index first: its view reads a table that goes below.
        await connection.ExecuteAsync(DropKeywordIndex, transaction: transaction);
        foreach (var table in Tables)
        {
            await connection.ExecuteAsync($"DROP TABLE IF EXISTS {table};", transaction: transaction);
        }
        await connection.ExecuteAsync(CreateTables + CreateEmbeddings + CreateVectorIndex + CreateKeywordIndex, transaction: transaction);
        await connection.ExecuteAsync(
            "INSERT INTO generations(collection_id, generation) VALUES(@Collection, @Generation);",
            generations.Select(g => new { g.Collection, Generation = g.Generation + 1 }), transaction);
        if (lastChunkId is not null)
        {
            await connection.ExecuteAsync(
                "INSERT INTO sqlite_sequence(name, seq) VALUES('chunks', @lastChunkId);", new { lastChunkId }, transaction);
        }
        await connection.ExecuteAsync(
            "INSERT INTO store_props(name, value) VALUES(@name, @value);",
            new { name = InstanceProperty, value = Guid.NewGuid().ToString("N") }, transaction);
        await WriteVersionAsync(connection, transaction);
        await transaction.CommitAsync(cancellationToken);
        return new SchemaUpdate(found, Upgraded: false, previousInstanceId);
    }

    private static Task WriteVersionAsync(SqliteConnection connection, SqliteTransaction transaction) =>
        connection.ExecuteAsync($"PRAGMA user_version = {SqliteIndexStore.SchemaVersion};", transaction: transaction);

    /// <summary>
    /// Whether the file has exactly this schema, in either layout. A schema is code: a view, a computed column or an index with an expression in a file from
    /// elsewhere would run inside the queries of the store. Further tables and their plain indexes may exist; the store never reads them.
    /// </summary>
    public static async Task<bool> IsUnchangedAsync(
        SqliteConnection connection, CancellationToken cancellationToken, SqliteTransaction? transaction = null)
    {
        // The tables of the facts are not in every index. Those of a newer engine are further tables: nothing here reads them.
        // An index whose keyword index is in memory has no table for it.
        var found = await ReadAsync(connection, transaction, cancellationToken);
        // The definitions of the file only choose between the two layouts of the engine; the comparison below is exact.
        var keywords = found.FirstOrDefault(o => o.Name == "chunks_fts");
        var create = CreateTables
            + (found.Any(o => o.Name == "embeddings" && o.Sql.EndsWith("WITHOUT ROWID", StringComparison.Ordinal))
                ? CreateEmbeddingsWithoutRowIds : CreateEmbeddings)
            + CreateVectorIndex
            + (keywords is null ? "" : keywords.Sql.Contains("chunk_search", StringComparison.Ordinal) ? CreateKeywordIndex : CreateKeywordIndexWithText)
            + (await SqliteFactSchema.ReadLayoutAsync(connection, transaction, cancellationToken) == FactLayout.Current ? SqliteFactSchema.Create : "");
        if (!Expected.TryGetValue(create, out var expected))
        {
            Expected[create] = expected = await ReadExpectedAsync(create, cancellationToken);
        }
        return expected.IsSubsetOf(found) && found.Except(expected).All(extra =>
            extra.Type == "table" || (extra.Type == "index" && !expected.Any(own => own.Table.Equals(extra.Table, StringComparison.OrdinalIgnoreCase))));
    }

    /// <summary>Whether the file has the table of the keyword index.</summary>
    public static Task<bool> HasKeywordIndexAsync(SqliteConnection connection, SqliteTransaction? transaction) =>
        TableExistsAsync(connection, transaction, "chunks_fts");

    /// <summary>
    /// Creates or drops the table of the keyword index in an index without passages. False when there are passages: their words would have to be
    /// added, or would stay readable in the free pages of the file.
    /// </summary>
    public static async Task<bool> TryMoveKeywordIndexAsync(SqliteConnection connection, bool intoFile, CancellationToken cancellationToken)
    {
        await using var transaction = connection.BeginTransaction(deferred: false);
        // Another store may have done it since the caller looked.
        if (await HasKeywordIndexAsync(connection, transaction) == intoFile)
        {
            return true;
        }
        if (await connection.ExecuteScalarAsync<long>("SELECT EXISTS(SELECT 1 FROM chunks);", transaction: transaction) != 0)
        {
            return false;
        }
        await connection.ExecuteAsync(intoFile ? DropKeywordIndex + CreateKeywordIndex : DropKeywordIndex, transaction: transaction);
        await transaction.CommitAsync(cancellationToken);
        if (!intoFile)
        {
            // Words of earlier passages (before a reset, or deleted since) can be in the free pages. The file has no passages: this is quick.
            await connection.ExecuteAsync(new CommandDefinition("VACUUM;", commandTimeout: 0, cancellationToken: cancellationToken));
        }
        return true;
    }

    private static readonly ConcurrentDictionary<string, HashSet<SchemaObject>> Expected = new(StringComparer.Ordinal);

    private static async Task<HashSet<SchemaObject>> ReadExpectedAsync(string create, CancellationToken cancellationToken)
    {
        await using var connection = new SqliteConnection("Data Source=:memory:;Pooling=False");
        await connection.OpenAsync(cancellationToken);
        await connection.ExecuteAsync(new CommandDefinition(create, cancellationToken: cancellationToken));
        return await ReadAsync(connection, null, cancellationToken);
    }

    private static async Task<HashSet<SchemaObject>> ReadAsync(
        SqliteConnection connection, SqliteTransaction? transaction, CancellationToken cancellationToken)
    {
        var objects = await connection.QueryAsync<(string Type, string Name, string Table, string? Sql)>(new CommandDefinition(
            "SELECT type, name, tbl_name, sql FROM main.sqlite_master;", transaction: transaction, cancellationToken: cancellationToken));
        // The line breaks in the text are those of the computer that built the package.
        return [.. objects.Select(o => new SchemaObject(
            o.Type, o.Name, o.Table, string.Join(' ', (o.Sql ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))))];
    }

    private sealed record SchemaObject(string Type, string Name, string Table, string Sql);

    private static async Task<bool> TableExistsAsync(SqliteConnection connection, SqliteTransaction? transaction, string table) =>
        await connection.ExecuteScalarAsync<long>(
            "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = @table;", new { table }, transaction) > 0;
}
