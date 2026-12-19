// Copyright (c) 2026 Husam Ebish. All rights reserved. Licence terms to be added before the repository becomes public.

using Dapper;
using Microsoft.Data.Sqlite;

namespace ContextIndex.Engine.Store.Sqlite;

/// <summary>The schema of <see cref="SqliteIndexStore"/>. Indexes are rebuilt, never migrated: an older schema is dropped and recreated.</summary>
internal static class SqliteSchema
{
    /// <summary>
    /// Property with a random id written whenever the schema is created: it tells the content before a reset from the content after
    /// it. Files created before the property existed have none until their next reset, which is just as distinct.
    /// </summary>
    public const string InstanceProperty = "instance_id";

    private const string Create = """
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
        CREATE VIRTUAL TABLE chunks_fts USING fts5(
            search_text,
            tokenize = "unicode61 remove_diacritics 0 categories 'L* N* Co M*'");
        CREATE TABLE embeddings(
            chunk_id INTEGER NOT NULL,
            model TEXT NOT NULL,
            dimensions INTEGER NOT NULL,
            vector BLOB NOT NULL,
            PRIMARY KEY(chunk_id, model)) WITHOUT ROWID;
        CREATE INDEX embeddings_model ON embeddings(model, chunk_id);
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

    private static readonly string[] Tables =
    [
        "store_props", "meta", "generations", "sweep_runs", "documents", "chunks", "chunks_fts", "embeddings", "graph_nodes",
        "graph_edges",
    ];

    /// <summary>Drops every table of an older schema and creates the current one.</summary>
    public static async Task ResetAsync(SqliteConnection connection, CancellationToken cancellationToken)
    {
        // journal_mode cannot change inside a transaction: set it first.
        await connection.ExecuteAsync(new CommandDefinition("PRAGMA journal_mode = WAL;", cancellationToken: cancellationToken));
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken);
        foreach (var table in Tables)
        {
            await connection.ExecuteAsync($"DROP TABLE IF EXISTS {table};", transaction: transaction);
        }
        await connection.ExecuteAsync(Create, transaction: transaction);
        await connection.ExecuteAsync(
            "INSERT INTO store_props(name, value) VALUES(@name, @value);",
            new { name = InstanceProperty, value = Guid.NewGuid().ToString("N") }, transaction);
        await connection.ExecuteAsync($"PRAGMA user_version = {SqliteIndexStore.SchemaVersion};", transaction: transaction);
        await transaction.CommitAsync(cancellationToken);
    }
}
