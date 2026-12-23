// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Globalization;
using Dapper;
using Microsoft.Data.Sqlite;

namespace ContextIndex.Engine.Store.Sqlite;

/// <summary>What an index file has for facts.</summary>
internal enum FactLayout
{
    /// <summary>No tables: nobody has written facts yet.</summary>
    None,

    /// <summary>Tables of an older version; they count as empty and are created again by the next write of facts.</summary>
    Outdated,

    /// <summary>The tables of this engine.</summary>
    Current,

    /// <summary>Tables of a newer engine: this one does not touch them.</summary>
    Newer,
}

/// <summary>
/// The tables of the facts. They are not part of <see cref="SqliteIndexStore.SchemaVersion"/>: the first write of facts creates them, and they
/// have a version of their own, so facts never cost an index its passages and vectors.
/// </summary>
internal static class SqliteFactSchema
{
    /// <summary>Version of the tables in <c>store_props</c>. A change drops only the facts.</summary>
    public const int Version = 1;

    public const string VersionProperty = "facts_version";

    /// <summary>
    /// <c>fact_state</c> has the generation of a collection at the end of the last write by an engine that knows facts. Another number than in
    /// <c>generations</c> means that an engine without facts wrote since then: the facts may belong to documents that changed or are gone.
    /// </summary>
    public const string Create = """
        CREATE TABLE fact_sets(
            id INTEGER PRIMARY KEY,
            document_id INTEGER NOT NULL,
            producer TEXT NOT NULL,
            version TEXT NOT NULL,
            problem TEXT,
            fact_count INTEGER NOT NULL,
            UNIQUE(document_id, producer));
        CREATE TABLE facts(
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            set_id INTEGER NOT NULL,
            document_id INTEGER NOT NULL,
            kind TEXT NOT NULL,
            fact_key TEXT NOT NULL,
            target TEXT,
            name TEXT,
            name_folded TEXT,
            parent TEXT,
            certainty INTEGER NOT NULL,
            ordinal INTEGER,
            line_start INTEGER,
            line_end INTEGER,
            page INTEGER,
            attributes TEXT,
            link_collection TEXT,
            link_key TEXT,
            link_state TEXT);
        CREATE INDEX facts_set ON facts(set_id);
        CREATE INDEX facts_key ON facts(fact_key);
        CREATE INDEX facts_target ON facts(target) WHERE target IS NOT NULL;
        CREATE INDEX facts_name ON facts(name_folded) WHERE name_folded IS NOT NULL;
        CREATE INDEX facts_parent ON facts(parent) WHERE parent IS NOT NULL;
        CREATE INDEX facts_link ON facts(link_key) WHERE link_key IS NOT NULL;
        CREATE TABLE fact_state(collection_id TEXT PRIMARY KEY, generation INTEGER NOT NULL) WITHOUT ROWID;
        """;

    public static readonly string[] Tables = ["fact_sets", "facts", "fact_state"];

    /// <summary>The collections whose facts fit their documents.</summary>
    public const string CurrentCollections =
        "SELECT st.collection_id FROM fact_state st JOIN generations g ON g.collection_id = st.collection_id AND g.generation = st.generation";

    public static async Task<FactLayout> ReadLayoutAsync(
        SqliteConnection connection, SqliteTransaction? transaction, CancellationToken cancellationToken)
    {
        var value = await connection.ExecuteScalarAsync<string?>(new CommandDefinition(
            "SELECT value FROM store_props WHERE name = @name;", new { name = VersionProperty }, transaction,
            cancellationToken: cancellationToken));
        if (value is null)
        {
            return FactLayout.None;
        }
        var version = SqliteFailures.Stored(value, static value => int.Parse(value, NumberStyles.None, CultureInfo.InvariantCulture));
        return version < Version ? FactLayout.Outdated : version > Version ? FactLayout.Newer : FactLayout.Current;
    }

    /// <summary>Creates empty tables in place of whatever is there. Fact ids continue, because an application may still hold old ones.</summary>
    public static async Task RecreateAsync(SqliteConnection connection, SqliteTransaction transaction)
    {
        // The table exists: the ids of the passages are AUTOINCREMENT too.
        var lastFactId = await connection.ExecuteScalarAsync<long?>(
            "SELECT seq FROM sqlite_sequence WHERE name = 'facts';", transaction: transaction);
        await DropAsync(connection, transaction);
        await connection.ExecuteAsync(Create, transaction: transaction);
        if (lastFactId is not null)
        {
            await connection.ExecuteAsync(
                "INSERT INTO sqlite_sequence(name, seq) VALUES('facts', @lastFactId);", new { lastFactId }, transaction);
        }
        await connection.ExecuteAsync(
            "INSERT INTO store_props(name, value) VALUES(@name, @value);",
            new { name = VersionProperty, value = Version.ToString(CultureInfo.InvariantCulture) }, transaction);
    }

    public static async Task DropAsync(SqliteConnection connection, SqliteTransaction transaction)
    {
        foreach (var table in Tables)
        {
            await connection.ExecuteAsync($"DROP TABLE IF EXISTS {table};", transaction: transaction);
        }
        await connection.ExecuteAsync("DELETE FROM store_props WHERE name = @name;", new { name = VersionProperty }, transaction);
    }

    /// <summary>
    /// For the copy that becomes an edition: removes facts that no longer fit their documents, and the tables when no set is left, so that an
    /// edition without facts looks as if there had never been any.
    /// </summary>
    public static async Task CleanCopyAsync(SqliteConnection connection, CancellationToken cancellationToken)
    {
        await using var transaction = connection.BeginTransaction();
        var layout = await ReadLayoutAsync(connection, transaction, cancellationToken);
        if (layout == FactLayout.None)
        {
            return;
        }
        if (layout == FactLayout.Current)
        {
            const string fitting =
                $"SELECT s.id FROM fact_sets s JOIN documents d ON d.id = s.document_id WHERE d.collection_id IN ({CurrentCollections})";
            await connection.ExecuteAsync(new CommandDefinition(
                $"DELETE FROM facts WHERE set_id NOT IN ({fitting}); DELETE FROM fact_sets WHERE id NOT IN ({fitting}); " +
                $"DELETE FROM fact_state WHERE collection_id NOT IN ({CurrentCollections});",
                transaction: transaction, commandTimeout: 0, cancellationToken: cancellationToken));
        }
        if (layout != FactLayout.Current
            || await connection.ExecuteScalarAsync<long>("SELECT COUNT(*) FROM (SELECT 1 FROM fact_sets LIMIT 1);", transaction: transaction) == 0)
        {
            await DropAsync(connection, transaction);
        }
        await transaction.CommitAsync(cancellationToken);
    }
}
