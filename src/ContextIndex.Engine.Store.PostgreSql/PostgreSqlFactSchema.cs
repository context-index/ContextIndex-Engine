// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Globalization;
using Npgsql;

namespace ContextIndex.Engine.Store.PostgreSql;

/// <summary>What an index has for facts.</summary>
internal enum FactLayout
{
    /// <summary>No tables: nobody has written facts yet.</summary>
    None,

    /// <summary>Tables of an older version; they count as empty until the next write of facts.</summary>
    Outdated,

    /// <summary>The tables of this engine.</summary>
    Current,

    /// <summary>Tables of a newer engine: this one does not touch them.</summary>
    Newer,
}

/// <summary>
/// The tables of the facts. They are not part of <see cref="PostgreSqlIndexStore.SchemaVersion"/>: the first write of facts creates them, and they
/// have a version of their own, so facts never cost an index its passages and vectors.
/// </summary>
internal sealed class PostgreSqlFactSchema(PostgreSqlSchema tables)
{
    /// <summary>
    /// Version of the tables in <c>store_props</c>, and the end of their names. A change discards only the facts. The rows name documents of
    /// <see cref="PostgreSqlSchema.Documents"/> by their number, so new document tables need a new version here too.
    /// </summary>
    public const int Version = 2;

    public const string VersionProperty = "facts_version";

    /// <summary>One row for each producer and document.</summary>
    public string Sets { get; } = tables.Name + ".fact_sets_2";

    public string Facts { get; } = tables.Name + ".facts_2";

    /// <summary>
    /// The generation of a collection at the end of the last write by an engine that knows facts. Another number than in
    /// <c>generations</c> means that an engine without facts wrote since then: the facts may belong to documents that changed or are gone.
    /// </summary>
    public string State { get; } = tables.Name + ".fact_state_2";

    /// <summary>The collections whose facts fit their documents.</summary>
    public string CurrentCollections =>
        $"SELECT st.collection_id FROM {State} st JOIN {tables.Generations} g ON g.collection_id = st.collection_id AND g.generation = st.generation";

    public async Task<FactLayout> ReadLayoutAsync(NpgsqlConnection connection, CancellationToken cancellationToken)
    {
        if (await tables.ReadPropertyAsync(connection, VersionProperty, cancellationToken) is not { } value)
        {
            return FactLayout.None;
        }
        var version = PostgreSqlFailures.Stored(value, static value => int.Parse(value, NumberStyles.None, CultureInfo.InvariantCulture));
        return version < Version ? FactLayout.Outdated : version > Version ? FactLayout.Newer : FactLayout.Current;
    }

    /// <summary>
    /// Creates the tables, or empties those a reset of the index left. The caller holds the write lock alone. Readers of other tables do not wait:
    /// nothing that exists is altered or dropped.
    /// </summary>
    public async Task RecreateAsync(NpgsqlConnection connection, CancellationToken cancellationToken)
    {
        if (!await EmptyAsync(connection, cancellationToken))
        {
            await connection.ExecuteAsync(CreateTables(), [], cancellationToken);
        }
        await tables.WritePropertyAsync(connection, VersionProperty, Version.ToString(CultureInfo.InvariantCulture), cancellationToken);
    }

    /// <summary>DELETE, not TRUNCATE: read snapshots still see their rows. Returns false when there are no tables.</summary>
    public async Task<bool> EmptyAsync(NpgsqlConnection connection, CancellationToken cancellationToken)
    {
        if (!await tables.ExistsAsync(connection, Facts, cancellationToken))
        {
            return false;
        }
        await connection.ExecuteAsync($"DELETE FROM {Facts}; DELETE FROM {Sets}; DELETE FROM {State}", [], cancellationToken);
        return true;
    }

    // An entry of a B-tree has at most about 2,700 bytes and a key can be longer: hash indexes for keys, the beginning for names.
    private string CreateTables() => $"""
        CREATE TABLE {Sets}(
            id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
            document_id bigint NOT NULL,
            producer text COLLATE "C" NOT NULL,
            version text COLLATE "C" NOT NULL,
            problem text COLLATE "C",
            fact_count integer NOT NULL,
            UNIQUE (document_id, producer));
        CREATE TABLE {Facts}(
            id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
            set_id bigint NOT NULL,
            document_id bigint NOT NULL,
            kind text COLLATE "C" NOT NULL,
            fact_key text COLLATE "C" NOT NULL,
            target text COLLATE "C",
            name text COLLATE "C",
            name_folded text COLLATE "C",
            parent text COLLATE "C",
            certainty integer NOT NULL,
            ordinal integer,
            line_start integer,
            line_end integer,
            page integer,
            attributes text COLLATE "C",
            link_collection text COLLATE "C",
            link_key text COLLATE "C",
            link_state text COLLATE "C");
        CREATE INDEX ON {Facts}(set_id);
        CREATE INDEX ON {Facts} USING hash (fact_key);
        CREATE INDEX ON {Facts} USING hash (target) WHERE target IS NOT NULL;
        CREATE INDEX ON {Facts}(left(name_folded, 200)) WHERE name_folded IS NOT NULL;
        CREATE INDEX ON {Facts} USING hash (parent) WHERE parent IS NOT NULL;
        CREATE INDEX ON {Facts} USING hash (link_key) WHERE link_key IS NOT NULL;
        CREATE TABLE {State}(collection_id text COLLATE "C" PRIMARY KEY, generation bigint NOT NULL);
        """;
}
