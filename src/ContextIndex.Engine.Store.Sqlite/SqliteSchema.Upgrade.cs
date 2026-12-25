// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using Dapper;
using Microsoft.Data.Sqlite;

namespace ContextIndex.Engine.Store.Sqlite;

/// <summary>What <see cref="SqliteSchema.UpdateIfOlderAsync"/> did.</summary>
/// <param name="Found">The version found under the write lock; 0: no schema yet.</param>
/// <param name="Upgraded">The content of an older version was converted and is all there.</param>
/// <param name="PreviousInstanceId">The instance id before the content was dropped, or null.</param>
internal readonly record struct SchemaUpdate(long Found, bool Upgraded, string? PreviousInstanceId);

/// <summary>
/// The conversion of older files, in place and in one transaction: the passages, vectors, documents, ids and counters are copied by SQL
/// and the keyword index is built from the passages, so no document is read again and no embedding model is called. A conversion that fails or
/// is interrupted leaves the file as it was.
/// </summary>
internal static partial class SqliteSchema
{
    // Names that no engine table has, for a table that is being replaced.
    private const string ReplacedChunks = "contextindex_upgrade_chunks";
    private const string ReplacedEmbeddings = "contextindex_upgrade_embeddings";

    private const string ChunkColumns =
        "id, document_id, ordinal, text, search_text, text_hash, line_start, line_end, heading_path, page";

    /// <summary>The tables of version 1 with their columns. A file that has all of them can be converted.</summary>
    private static readonly (string Table, string[] Columns)[] TablesOfVersion1 =
    [
        ("store_props", ["name", "value"]),
        ("meta", ["key", "value"]),
        ("generations", ["collection_id", "generation"]),
        ("sweep_runs", ["collection_id", "source_id", "last_run"]),
        ("documents",
        [
            "id", "collection_id", "source_id", "doc_key", "kind", "content_hash", "change_token", "title", "language",
            "analyzer_fingerprint", "attributes", "chunk_count", "seen_run",
        ]),
        ("chunks", ChunkColumns.Split(", ")),
        ("embeddings", ["chunk_id", "model", "dimensions", "vector"]),
        ("graph_nodes", ["collection_id", "node_id", "kind", "label", "source_id", "doc_key"]),
        ("graph_edges", ["id", "collection_id", "from_id", "to_id", "kind"]),
    ];

    /// <summary>
    /// Gives an index of the current version that has the earlier layout the compact one, and then returns the freed space. It only converts a file
    /// that is exactly a schema of the engine. The earlier layout works as it is, so when this does not succeed (another writer, a full
    /// disk) the file stays as it was and a later open tries again. Returns whether this call converted the file.
    /// </summary>
    public static async Task<bool> TryCompactAsync(
        SqliteConnection connection, Func<Task>? beforeCommit, CancellationToken cancellationToken)
    {
        try
        {
            var (vectors, keywords) = await ReadEarlierLayoutAsync(connection, null);
            if (!vectors && !keywords)
            {
                return false;
            }
            await using var transaction = connection.BeginTransaction(deferred: false);
            // Another store may have done it since the look above.
            (vectors, keywords) = await ReadEarlierLayoutAsync(connection, transaction);
            if ((!vectors && !keywords) || !await IsUnchangedAsync(connection, cancellationToken, transaction))
            {
                return false;
            }
            if (keywords)
            {
                await ReplaceKeywordIndexAsync(connection, transaction, cancellationToken);
            }
            if (vectors)
            {
                await ReplaceEmbeddingsAsync(connection, transaction, cancellationToken);
            }
            if (beforeCommit is not null)
            {
                await beforeCommit();
            }
            await transaction.CommitAsync(cancellationToken);
        }
        catch (SqliteException)
        {
            return false;
        }
        try
        {
            await connection.ExecuteAsync(new CommandDefinition("VACUUM;", commandTimeout: 0, cancellationToken: cancellationToken));
        }
        catch (SqliteException)
        {
            // The file is converted; the freed pages are used by later writes.
        }
        return true;
    }

    /// <summary>Whether this engine can convert the content of <paramref name="version"/>.</summary>
    private static async Task<bool> CanConvertAsync(SqliteConnection connection, SqliteTransaction transaction, long version)
    {
        if (version != 1)
        {
            return false;
        }
        foreach (var (table, columns) in TablesOfVersion1)
        {
            var found = (await connection.QueryAsync<string>(
                "SELECT name FROM pragma_table_info(@table);", new { table }, transaction)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (!columns.All(found.Contains))
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>Version 1: the ids of the passages could be used again, and the layout of the vectors and keywords was the earlier one.</summary>
    private static async Task ConvertVersion1Async(
        SqliteConnection connection, SqliteTransaction transaction, CancellationToken cancellationToken)
    {
        // The keyword index first: a view of it would follow the table that is renamed.
        var secureDelete = await DropKeywordIndexAsync(connection, transaction);
        await ExecuteAsync(
            connection, transaction,
            $"ALTER TABLE chunks RENAME TO {ReplacedChunks}; DROP INDEX IF EXISTS chunks_text_hash; {CreateChunks} " +
            $"INSERT INTO chunks({ChunkColumns}) SELECT {ChunkColumns} FROM {ReplacedChunks} ORDER BY id; DROP TABLE {ReplacedChunks};",
            cancellationToken);
        await ReplaceEmbeddingsAsync(connection, transaction, cancellationToken);
        await BuildKeywordIndexAsync(connection, transaction, secureDelete, cancellationToken);
    }

    /// <summary>Which parts of the file have the earlier layout.</summary>
    private static async Task<(bool Vectors, bool Keywords)> ReadEarlierLayoutAsync(
        SqliteConnection connection, SqliteTransaction? transaction)
    {
        var (vectors, keywords) = await connection.QuerySingleAsync<(long, long)>(
            "SELECT " +
            "EXISTS(SELECT 1 FROM sqlite_master WHERE type = 'table' AND name = 'embeddings' AND sql LIKE '%WITHOUT ROWID'), " +
            "EXISTS(SELECT 1 FROM sqlite_master WHERE type = 'table' AND name = 'chunks_fts' AND instr(sql, 'chunk_search') = 0);",
            transaction: transaction);
        return (vectors != 0, keywords != 0);
    }

    private static async Task ReplaceEmbeddingsAsync(
        SqliteConnection connection, SqliteTransaction transaction, CancellationToken cancellationToken) =>
        await ExecuteAsync(
            connection, transaction,
            $"ALTER TABLE embeddings RENAME TO {ReplacedEmbeddings}; DROP INDEX IF EXISTS embeddings_model; {CreateEmbeddings} " +
            "INSERT INTO embeddings(chunk_id, model, dimensions, vector) " +
            $"SELECT chunk_id, model, dimensions, vector FROM {ReplacedEmbeddings} ORDER BY chunk_id, model; " +
            $"DROP TABLE {ReplacedEmbeddings}; {CreateVectorIndex}",
            cancellationToken);

    private static async Task ReplaceKeywordIndexAsync(
        SqliteConnection connection, SqliteTransaction transaction, CancellationToken cancellationToken)
    {
        var secureDelete = await DropKeywordIndexAsync(connection, transaction);
        await BuildKeywordIndexAsync(connection, transaction, secureDelete, cancellationToken);
    }

    /// <summary>Drops the keyword index and returns whether it was set to remove the words of deleted passages at once.</summary>
    private static async Task<bool> DropKeywordIndexAsync(SqliteConnection connection, SqliteTransaction transaction)
    {
        var secureDelete = await TableExistsAsync(connection, transaction, "chunks_fts_config")
            && await connection.ExecuteScalarAsync<long>(
                "SELECT COUNT(*) FROM chunks_fts_config WHERE k = 'secure-delete' AND v = 1;", transaction: transaction) > 0;
        await connection.ExecuteAsync(DropKeywordIndex, transaction: transaction);
        return secureDelete;
    }

    /// <summary>Creates the compact keyword index and fills it from the passages: the words of a passage, as before.</summary>
    private static async Task BuildKeywordIndexAsync(
        SqliteConnection connection, SqliteTransaction transaction, bool secureDelete, CancellationToken cancellationToken)
    {
        await ExecuteAsync(
            connection, transaction, CreateKeywordIndex + " INSERT INTO chunks_fts(chunks_fts) VALUES('rebuild');", cancellationToken);
        if (secureDelete)
        {
            await ExecuteAsync(
                connection, transaction, "INSERT INTO chunks_fts(chunks_fts, rank) VALUES('secure-delete', 1);", cancellationToken);
        }
    }

    private static async Task ExecuteAsync(
        SqliteConnection connection, SqliteTransaction transaction, string sql, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await connection.ExecuteAsync(new CommandDefinition(sql, transaction: transaction, cancellationToken: cancellationToken));
    }
}
