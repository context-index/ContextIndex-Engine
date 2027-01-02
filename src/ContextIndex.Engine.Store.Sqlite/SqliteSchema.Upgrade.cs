// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Globalization;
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

    /// <summary>
    /// Property of <c>store_props</c> written inside the same transaction as a conversion that frees pages (the layout compaction below, and
    /// the schema upgrade of <see cref="SqliteSchema.ConvertVersion1Async"/>), so it commits atomically with it, and cleared only once the
    /// <c>VACUUM</c> that reclaims those pages has itself succeeded. Its value is the version to report as <c>UpgradedFromSchemaVersion</c>.
    /// A kill between the commit and the <c>VACUUM</c> leaves the marker set, so the next writable open finds it, still reports the upgrade
    /// and finishes the shrink, instead of leaving the freed pages unreclaimed forever.
    /// </summary>
    private const string ShrinkPendingProperty = "shrink_pending";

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
    /// <returns>The version to report as <c>UpgradedFromSchemaVersion</c>, or null when there was nothing to shrink.</returns>
    public static async Task<long?> TryCompactAsync(
        SqliteConnection connection, Func<Task>? beforeCommit, Func<Task>? beforeShrinkVacuum, CancellationToken cancellationToken)
    {
        long? reported;
        try
        {
            var (vectors, keywords) = await ReadEarlierLayoutAsync(connection, null);
            // Not only a conversion run now: a schema upgrade, or an earlier call here, may have committed one and left the marker set
            // because the process died, or the VACUUM below failed, before it could be cleared.
            reported = !vectors && !keywords ? await ReadPendingShrinkVersionAsync(connection, null) : null;
            if (!vectors && !keywords && reported is null)
            {
                return null;
            }
            if (vectors || keywords)
            {
                await using var transaction = connection.BeginTransaction(deferred: false);
                // Another store may have done it since the look above.
                (vectors, keywords) = await ReadEarlierLayoutAsync(connection, transaction);
                if (vectors || keywords)
                {
                    if (!await IsUnchangedAsync(connection, cancellationToken, transaction))
                    {
                        return null;
                    }
                    if (keywords)
                    {
                        await ReplaceKeywordIndexAsync(connection, transaction, cancellationToken);
                    }
                    if (vectors)
                    {
                        await ReplaceEmbeddingsAsync(connection, transaction, cancellationToken);
                    }
                    // Committed atomically with the conversion itself, so a kill right after leaves it for the next open to find.
                    await MarkShrinkPendingAsync(connection, transaction, SqliteIndexStore.SchemaVersion);
                    if (beforeCommit is not null)
                    {
                        await beforeCommit();
                    }
                    await transaction.CommitAsync(cancellationToken);
                    reported = SqliteIndexStore.SchemaVersion;
                }
                else
                {
                    // Another store already converted it; only shrink if that store (or an earlier kill) left the marker set.
                    reported = await ReadPendingShrinkVersionAsync(connection, transaction);
                }
            }
            if (reported is null)
            {
                return null;
            }
        }
        catch (SqliteException)
        {
            return null;
        }
        if (beforeShrinkVacuum is not null)
        {
            await beforeShrinkVacuum();
        }
        try
        {
            await connection.ExecuteAsync(new CommandDefinition("VACUUM;", commandTimeout: 0, cancellationToken: cancellationToken));
            await ClearShrinkPendingAsync(connection, cancellationToken);
        }
        catch (SqliteException)
        {
            // The freed pages stay unreclaimed and the marker stays set; the next writable open tries the shrink again.
        }
        return reported;
    }

    /// <summary>
    /// Marks, inside the transaction that is about to commit a conversion, that its freed pages still need a <c>VACUUM</c>, with
    /// <paramref name="version"/> to report as <c>UpgradedFromSchemaVersion</c> once that <c>VACUUM</c> runs.
    /// </summary>
    private static Task MarkShrinkPendingAsync(SqliteConnection connection, SqliteTransaction transaction, long version) =>
        connection.ExecuteAsync(
            "INSERT INTO store_props(name, value) VALUES(@name, @value) ON CONFLICT(name) DO UPDATE SET value = @value;",
            new { name = ShrinkPendingProperty, value = version.ToString(CultureInfo.InvariantCulture) }, transaction);

    /// <summary>The version to report once the pending shrink's <c>VACUUM</c> runs, or null when nothing is pending.</summary>
    private static async Task<long?> ReadPendingShrinkVersionAsync(SqliteConnection connection, SqliteTransaction? transaction) =>
        await connection.QuerySingleOrDefaultAsync<string?>(
            "SELECT value FROM store_props WHERE name = @name;", new { name = ShrinkPendingProperty }, transaction) is { } value
            ? long.Parse(value, CultureInfo.InvariantCulture)
            : null;

    /// <summary>Clears the marker once the <c>VACUUM</c> that reclaims the freed pages has itself succeeded.</summary>
    private static Task ClearShrinkPendingAsync(SqliteConnection connection, CancellationToken cancellationToken) =>
        connection.ExecuteAsync(new CommandDefinition(
            "DELETE FROM store_props WHERE name = @name;", new { name = ShrinkPendingProperty }, cancellationToken: cancellationToken));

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
        SqliteConnection connection, SqliteTransaction transaction, long found, CancellationToken cancellationToken)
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
        // The renamed tables this dropped leave freed pages that only a VACUUM returns to the OS; TryCompactAsync (run on every
        // writable open right after this) finds the marker and runs it, even across a kill before that VACUUM ever got the chance to.
        await MarkShrinkPendingAsync(connection, transaction, found);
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
