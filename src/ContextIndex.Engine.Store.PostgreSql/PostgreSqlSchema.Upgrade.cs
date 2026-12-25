// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using Npgsql;

namespace ContextIndex.Engine.Store.PostgreSql;

/// <summary>What <see cref="PostgreSqlSchema.UpdateIfOlderAsync"/> did.</summary>
/// <param name="Found">The version found under the write lock; null: the schema held no index.</param>
/// <param name="Upgraded">The content of an older version was converted and is all there.</param>
/// <param name="PreviousInstanceId">The instance id before the content was discarded, or null.</param>
internal readonly record struct SchemaUpdate(int? Found, bool Upgraded, string? PreviousInstanceId);

/// <summary>
/// The conversion of version 1 (0.1.0-preview.1 to preview.5): every row is copied by the server into the tables of version 2, with its ids
/// and vectors and the words of the keyword index, so no document is read again and no embedding model is called. It runs in the transaction of
/// the caller: when it fails or is interrupted, the index is as it was.
/// </summary>
internal sealed partial class PostgreSqlSchema
{
    private const string DocumentColumns =
        "id, collection_id, source_id, doc_key, key_hash, kind, content_hash, change_token, title, language, analyzer_fingerprint, " +
        "attributes, chunk_count, seen_run";

    private const string ChunkColumns =
        "id, document_id, ordinal, text, search_text, text_hash, line_start, line_end, heading_path, page, word_count, words";

    private const string FactSetColumns = "id, document_id, producer, version, problem, fact_count";

    private const string FactColumns =
        "id, set_id, document_id, kind, fact_key, target, name, name_folded, parent, certainty, ordinal, line_start, line_end, page, " +
        "attributes, link_collection, link_key, link_state";

    /// <summary>The content tables of version 1 with their columns. A schema that has all of them can be converted.</summary>
    private static readonly (string Table, string Columns)[] s_contentOfVersion1 =
    [
        ("meta_1", "key, value"),
        ("sweep_runs_1", "collection_id, source_id, last_run"),
        ("documents_1", DocumentColumns),
        ("chunks_1", ChunkColumns),
        ("models_1", "id, name"),
        ("embeddings_1", "chunk_id, model_id, dimensions, embedding"),
        ("graph_nodes_1", "id, collection_id, node_id, kind, label, source_id, doc_key"),
        ("graph_edges_1", "id, collection_id, from_id, to_id, kind"),
    ];

    /// <summary>Whether this engine can convert what the schema holds.</summary>
    private async Task<bool> CanConvertAsync(NpgsqlConnection connection, int? version, CancellationToken cancellationToken)
    {
        // Tables of version 2 beside those of version 1 were not made by an engine: nothing is copied into them.
        if (version != 1 || await ExistsAsync(connection, Documents, cancellationToken))
        {
            return false;
        }
        foreach (var (table, columns) in s_contentOfVersion1)
        {
            var names = columns.Split(", ");
            var found = await connection.ScalarAsync<long>(
                "SELECT count(*) FROM pg_catalog.pg_attribute a JOIN pg_catalog.pg_class c ON c.oid = a.attrelid " +
                "JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace " +
                "WHERE n.nspname = $1 AND c.relname = $2 AND NOT a.attisdropped AND a.attname = ANY($3)",
                [Name.Trim('"'), table, names], cancellationToken);
            if (found != names.Length)
            {
                return false;
            }
        }
        return true;
    }

    private async Task ConvertVersion1Async(NpgsqlConnection connection, CancellationToken cancellationToken)
    {
        await RunAsync(
            connection, DataTables(await VectorExtension.RequireAsync(connection, cancellationToken)), cancellationToken);
        await CopyAsync(connection, "meta_1", Meta, "key, value", identity: false, cancellationToken);
        await CopyAsync(connection, "sweep_runs_1", SweepRuns, "collection_id, source_id, last_run", identity: false, cancellationToken);
        await CopyAsync(connection, "documents_1", Documents, DocumentColumns, identity: true, cancellationToken);
        await CopyAsync(connection, "chunks_1", Chunks, ChunkColumns, identity: false, cancellationToken);
        await CopyAsync(connection, "models_1", Models, "id, name", identity: true, cancellationToken);
        await CopyAsync(connection, "embeddings_1", Embeddings, "chunk_id, model_id, dimensions, embedding", identity: false, cancellationToken);
        await CopyAsync(
            connection, "graph_nodes_1", GraphNodes, "id, collection_id, node_id, kind, label, source_id, doc_key", identity: true,
            cancellationToken);
        await CopyAsync(connection, "graph_edges_1", GraphEdges, "id, collection_id, from_id, to_id, kind", identity: true, cancellationToken);
        // Version 1 had one row of totals for the whole index; version 2 has one for each collection.
        await RunAsync(
            connection,
            $"INSERT INTO {Corpus}(collection_id, chunks, words) SELECT d.collection_id, count(*), sum(c.word_count) " +
            $"FROM {Chunks} c JOIN {Documents} d ON d.id = c.document_id GROUP BY d.collection_id",
            cancellationToken);
        await ConvertFactsAsync(connection, cancellationToken);
        // The rows are in the new tables: the old ones are emptied, or the text would be in the database twice.
        foreach (var table in s_tablesOfVersion1)
        {
            if (await ExistsAsync(connection, table, cancellationToken))
            {
                // DELETE, not TRUNCATE: read snapshots taken before still see their rows.
                await RunAsync(connection, $"DELETE FROM {Name}.{table}", cancellationToken);
            }
        }
        // Without statistics the first searches would be planned for empty tables.
        await RunAsync(connection, $"ANALYZE {Documents}, {Chunks}, {Embeddings}", cancellationToken);
    }

    /// <summary>Facts of version 1 (preview.5) name the documents by their ids, which stay.</summary>
    private async Task ConvertFactsAsync(NpgsqlConnection connection, CancellationToken cancellationToken)
    {
        if (await ReadPropertyAsync(connection, PostgreSqlFactSchema.VersionProperty, cancellationToken) != "1"
            || !await ExistsAsync(connection, "facts_1", cancellationToken))
        {
            return;
        }
        var facts = new PostgreSqlFactSchema(this);
        await facts.RecreateAsync(connection, cancellationToken);
        await CopyAsync(connection, "fact_sets_1", facts.Sets, FactSetColumns, identity: true, cancellationToken);
        await CopyAsync(connection, "facts_1", facts.Facts, FactColumns, identity: true, cancellationToken);
        await CopyAsync(connection, "fact_state_1", facts.State, "collection_id, generation", identity: false, cancellationToken);
    }

    /// <summary>
    /// Copies the rows of a table of version 1. With <paramref name="identity"/> the ids are copied too, and new ones continue after the last one
    /// that the old table gave out, so no id is used again.
    /// </summary>
    private async Task CopyAsync(
        NpgsqlConnection connection, string from, string to, string columns, bool identity, CancellationToken cancellationToken)
    {
        var source = Name + "." + from;
        await RunAsync(
            connection,
            $"INSERT INTO {to}({columns}) {(identity ? "OVERRIDING SYSTEM VALUE " : "")}SELECT {columns} FROM {source}",
            cancellationToken);
        if (identity)
        {
            await connection.ExecuteAsync(
                "SELECT setval(pg_get_serial_sequence($1, 'id'), nextval(pg_get_serial_sequence($2, 'id')))", [to, source],
                cancellationToken);
        }
    }

    // A copy of a large index takes longer than the usual time limit of a command.
    private static async Task RunAsync(NpgsqlConnection connection, string sql, CancellationToken cancellationToken)
    {
        await using var command = connection.Command(sql);
        command.CommandTimeout = 0;
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}
