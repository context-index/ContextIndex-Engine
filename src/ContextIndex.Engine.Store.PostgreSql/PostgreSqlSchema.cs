// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Globalization;
using Npgsql;

namespace ContextIndex.Engine.Store.PostgreSql;

/// <summary>
/// The tables of one index, all in one schema. <c>store_props</c>, <c>generations</c> and the sequence <c>chunk_ids</c> keep their names
/// for ever: every engine version reads the schema version there, and both counters continue over a reset. The names of all other
/// tables end in the schema version: an engine with a newer schema creates its own tables, so a reset never waits for a reader of
/// the old ones. An older version is converted into the new tables when it can be (PostgreSqlSchema.Upgrade.cs), and discarded otherwise.
/// </summary>
internal sealed partial class PostgreSqlSchema
{
    public const string VersionProperty = "schema_version";
    public const string InstanceProperty = "instance_id";
    public const string FormatProperty = "format_fingerprint";

    /// <summary>
    /// The tables of version 1 that hold content. A conversion and a reset empty them, or the old text would stay in the database.
    /// </summary>
    private static readonly string[] s_tablesOfVersion1 =
    [
        "embeddings_1", "chunks_1", "documents_1", "models_1", "sweep_runs_1", "meta_1", "graph_nodes_1", "graph_edges_1",
        "facts_1", "fact_sets_1", "fact_state_1",
    ];

    private readonly string _schema;

    public PostgreSqlSchema(string schema)
    {
        Name = Sql.QuoteSchema(schema);
        Props = Name + ".store_props";
        Generations = Name + ".generations";
        ChunkIds = Name + ".chunk_ids";
        Meta = Name + ".meta_2";
        Corpus = Name + ".corpus_2";
        SweepRuns = Name + ".sweep_runs_2";
        Documents = Name + ".documents_2";
        Chunks = Name + ".chunks_2";
        Models = Name + ".models_2";
        Embeddings = Name + ".embeddings_2";
        GraphNodes = Name + ".graph_nodes_2";
        GraphEdges = Name + ".graph_edges_2";
        _schema = schema;
        WriteLock = Sql.LockKey("contextindex.engine.write", schema);
        FactCleanupLock = Sql.LockKey("contextindex.engine.write.facts", schema);
        SetupLock = Sql.LockKey("contextindex.engine.setup", schema);
    }

    /// <summary>The quoted schema name.</summary>
    public string Name { get; }

    public string Props { get; }

    public string Generations { get; }

    public string ChunkIds { get; }

    public string Meta { get; }

    /// <summary>
    /// One row for each collection: the number of its chunks and of their words (the totals of the keyword ranking). One row for all
    /// collections would make every write wait for the one that changed it last.
    /// </summary>
    public string Corpus { get; }

    public string SweepRuns { get; }

    public string Documents { get; }

    public string Chunks { get; }

    public string Models { get; }

    public string Embeddings { get; }

    public string GraphNodes { get; }

    public string GraphEdges { get; }

    /// <summary>
    /// The advisory lock of the whole index. A write to collections shares it; a write that concerns all of them (a reset, new tables, the format
    /// fingerprint, removing models) holds it alone. Version 1 always held it alone, so the two never write at once.
    /// </summary>
    public long WriteLock { get; }

    /// <summary>
    /// The advisory lock for removing facts whose document is gone. They belong to no collection any more, so two writers could meet there.
    /// </summary>
    public long FactCleanupLock { get; }

    /// <summary>
    /// The advisory lock for creating this schema and its tables, taken after the write lock. One per schema: it is held until all tables
    /// are committed, and indexes in other schemas must not wait for that.
    /// </summary>
    private long SetupLock { get; }

    /// <summary>
    /// The advisory lock of one collection, taken after <see cref="WriteLock"/>: one writer at a time, so the chunk ids of a collection
    /// become visible in their order.
    /// </summary>
    public long CollectionLock(string collectionId) => Sql.LockKey("contextindex.engine.write.collection", _schema, collectionId);

    /// <summary>The name of the approximate index of one model and dimension count.</summary>
    public static string VectorIndexName(int modelId, int dimensions) =>
        string.Create(CultureInfo.InvariantCulture, $"embeddings_2_hnsw_{modelId}_{dimensions}");

    /// <summary>The stored schema version, or null when the schema holds no index.</summary>
    public async Task<int?> ReadVersionAsync(NpgsqlConnection connection, CancellationToken cancellationToken)
    {
        if (!await ExistsAsync(connection, Props, cancellationToken))
        {
            return null;
        }
        var value = await ReadPropertyAsync(connection, VersionProperty, cancellationToken);
        return value is null ? null : int.Parse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
    }

    public Task<string?> ReadPropertyAsync(NpgsqlConnection connection, string name, CancellationToken cancellationToken) =>
        connection.ScalarAsync<string>($"SELECT value FROM {Props} WHERE name = $1", [name], cancellationToken);

    public Task WritePropertyAsync(NpgsqlConnection connection, string name, string value, CancellationToken cancellationToken) =>
        connection.ExecuteAsync(
            $"INSERT INTO {Props}(name, value) VALUES ($1, $2) ON CONFLICT (name) DO UPDATE SET value = excluded.value",
            [name, value], cancellationToken);

    /// <summary>Creates the schema when it is missing. The caller has an open transaction.</summary>
    public async Task CreateSchemaAsync(NpgsqlConnection connection, CancellationToken cancellationToken)
    {
        // CREATE SCHEMA IF NOT EXISTS needs the right to create schemas even when there is nothing to do, and two of them can collide.
        await connection.ExecuteAsync("SELECT pg_advisory_xact_lock($1)", [SetupLock], cancellationToken);
        if (!await connection.ScalarAsync<bool>(
            "SELECT EXISTS(SELECT 1 FROM pg_catalog.pg_namespace WHERE nspname = $1)", [Name.Trim('"')], cancellationToken))
        {
            await connection.ExecuteAsync($"CREATE SCHEMA {Name}", [], cancellationToken);
        }
    }

    /// <summary>
    /// Creates the current tables, or brings an index with an older version to them. Content that can be converted stays, with its ids and
    /// generations (<see cref="CanConvertAsync"/>). Otherwise the tables are emptied, and two counters continue, because vector
    /// indexes of other open stores and processes still compare with them: generations rise by one and chunk ids are not reused.
    /// The caller holds the write lock alone. A current or newer index is left alone (another store updated it first).
    /// </summary>
    public async Task<SchemaUpdate> UpdateIfOlderAsync(NpgsqlConnection connection, CancellationToken cancellationToken)
    {
        var found = await ReadVersionAsync(connection, cancellationToken);
        if (found >= PostgreSqlIndexStore.SchemaVersion)
        {
            return new SchemaUpdate(found, Upgraded: false, PreviousInstanceId: null);
        }
        if (await CanConvertAsync(connection, found, cancellationToken))
        {
            await ConvertVersion1Async(connection, cancellationToken);
            await WriteVersionAsync(connection, cancellationToken);
            return new SchemaUpdate(found, Upgraded: true, PreviousInstanceId: null);
        }
        string? previousInstanceId = null;
        if (found is null)
        {
            await CreateSchemaAsync(connection, cancellationToken);
            // Without IF NOT EXISTS: tables of another application in this schema are an error, never reused.
            await connection.ExecuteAsync(CounterTables(), [], cancellationToken);
        }
        else
        {
            previousInstanceId = await ReadPropertyAsync(connection, InstanceProperty, cancellationToken);
            await connection.ExecuteAsync(
                $"UPDATE {Generations} SET generation = generation + 1; DELETE FROM {Props}", [], cancellationToken);
        }
        if (found is null || !await ExistsAsync(connection, Documents, cancellationToken))
        {
            await connection.ExecuteAsync(DataTables(await VectorExtension.RequireAsync(connection, cancellationToken)), [], cancellationToken);
        }
        else
        {
            // DELETE, not TRUNCATE: read snapshots taken before the reset still see their rows.
            foreach (var table in new[] { Embeddings, Chunks, Documents, Corpus, Models, SweepRuns, Meta, GraphNodes, GraphEdges })
            {
                await connection.ExecuteAsync($"DELETE FROM {table}", [], cancellationToken);
            }
            await new PostgreSqlFactSchema(this).EmptyAsync(connection, cancellationToken);
        }
        if (found is not null)
        {
            foreach (var table in s_tablesOfVersion1)
            {
                if (await ExistsAsync(connection, table, cancellationToken))
                {
                    await connection.ExecuteAsync($"DELETE FROM {Name}.{table}", [], cancellationToken);
                }
            }
        }
        await WriteVersionAsync(connection, cancellationToken);
        return new SchemaUpdate(found, Upgraded: false, previousInstanceId);
    }

    private Task WriteVersionAsync(NpgsqlConnection connection, CancellationToken cancellationToken) => WritePropertyAsync(
        connection, VersionProperty, PostgreSqlIndexStore.SchemaVersion.ToString(CultureInfo.InvariantCulture), cancellationToken);

    /// <summary>
    /// Whether a table or index of this schema exists. Reads the catalog itself: to_regclass answers from a cache of the session that a
    /// wait for an advisory lock does not refresh, so it could miss what the previous holder of the lock created.
    /// </summary>
    /// <param name="connection">The connection.</param>
    /// <param name="relation">The name, with or without the schema.</param>
    /// <param name="cancellationToken">Cancels the query.</param>
    public Task<bool> ExistsAsync(NpgsqlConnection connection, string relation, CancellationToken cancellationToken) =>
        connection.ScalarAsync<bool>(
            "SELECT EXISTS(SELECT 1 FROM pg_catalog.pg_class c JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace " +
            "WHERE n.nspname = $1 AND c.relname = $2)",
            [Name.Trim('"'), relation[(relation.IndexOf('.') + 1)..]], cancellationToken);

    private string CounterTables() => $"""
        CREATE TABLE {Props}(name text COLLATE "C" PRIMARY KEY, value text COLLATE "C" NOT NULL);
        CREATE TABLE {Generations}(collection_id text COLLATE "C" PRIMARY KEY, generation bigint NOT NULL);
        CREATE SEQUENCE {ChunkIds};
        """;

    // Every text is compared by its bytes (COLLATE "C"): ordinal, whatever the language of the database is.
    private string DataTables(VectorExtension vector) => $"""
        CREATE TABLE {Meta}(key text COLLATE "C" PRIMARY KEY, value text COLLATE "C" NOT NULL);
        CREATE TABLE {Corpus}(collection_id text COLLATE "C" PRIMARY KEY, chunks bigint NOT NULL, words bigint NOT NULL);
        CREATE TABLE {SweepRuns}(
            collection_id text COLLATE "C" NOT NULL,
            source_id uuid NOT NULL,
            last_run bigint NOT NULL,
            PRIMARY KEY (collection_id, source_id));
        CREATE TABLE {Documents}(
            id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
            collection_id text COLLATE "C" NOT NULL,
            source_id uuid NOT NULL,
            doc_key text COLLATE "C" NOT NULL,
            key_hash bytea NOT NULL,
            kind text COLLATE "C" NOT NULL,
            content_hash text COLLATE "C" NOT NULL,
            change_token text COLLATE "C",
            title text COLLATE "C",
            language text COLLATE "C",
            analyzer_fingerprint text COLLATE "C",
            attributes text COLLATE "C",
            chunk_count integer NOT NULL,
            seen_run bigint NOT NULL DEFAULT 0,
            UNIQUE (collection_id, source_id, key_hash));
        CREATE TABLE {Chunks}(
            id bigint PRIMARY KEY DEFAULT nextval('{ChunkIds}'),
            document_id bigint NOT NULL,
            ordinal integer NOT NULL,
            text text COLLATE "C" NOT NULL,
            search_text text COLLATE "C",
            text_hash text COLLATE "C" NOT NULL,
            line_start integer,
            line_end integer,
            heading_path text COLLATE "C",
            page integer,
            word_count integer NOT NULL,
            words tsvector NOT NULL,
            UNIQUE (document_id, ordinal));
        CREATE INDEX ON {Chunks} USING hash (text_hash);
        CREATE INDEX ON {Chunks} USING gin (words);
        CREATE TABLE {Models}(id integer GENERATED ALWAYS AS IDENTITY PRIMARY KEY, name text COLLATE "C" NOT NULL UNIQUE);
        CREATE TABLE {Embeddings}(
            chunk_id bigint NOT NULL,
            model_id integer NOT NULL,
            dimensions integer NOT NULL,
            embedding {vector.Type} NOT NULL,
            PRIMARY KEY (chunk_id, model_id));
        CREATE INDEX ON {Embeddings}(model_id, chunk_id);
        CREATE TABLE {GraphNodes}(
            id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
            collection_id text COLLATE "C" NOT NULL,
            node_id text COLLATE "C" NOT NULL,
            kind text COLLATE "C" NOT NULL,
            label text COLLATE "C" NOT NULL,
            source_id uuid,
            doc_key text COLLATE "C");
        CREATE INDEX ON {GraphNodes}(collection_id);
        CREATE TABLE {GraphEdges}(
            id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
            collection_id text COLLATE "C" NOT NULL,
            from_id text COLLATE "C" NOT NULL,
            to_id text COLLATE "C" NOT NULL,
            kind text COLLATE "C" NOT NULL);
        CREATE INDEX ON {GraphEdges}(collection_id);
        """;
}

/// <summary>The pgvector extension of the database: its names are qualified, so the search path of the connections does not matter.</summary>
/// <param name="Type">The vector type.</param>
/// <param name="Distance">The cosine distance operator.</param>
/// <param name="CosineOperators">The operator class of a cosine index.</param>
/// <param name="HasIterativeScan">Version 0.8 or later: an index scan continues until enough rows pass the filter.</param>
internal sealed record VectorExtension(string Type, string Distance, string CosineOperators, bool HasIterativeScan)
{
    /// <summary>The installed extension, or null.</summary>
    public static async Task<VectorExtension?> FindAsync(NpgsqlConnection connection, CancellationToken cancellationToken)
    {
        await using var command = connection.Command(
            "SELECT n.nspname, e.extversion FROM pg_extension e JOIN pg_namespace n ON n.oid = e.extnamespace WHERE e.extname = 'vector'");
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            return null;
        }
        var schema = Sql.Quote(reader.GetString(0));
        return new VectorExtension(
            schema + ".vector", $"OPERATOR({schema}.<=>)", schema + ".vector_cosine_ops",
            Version.TryParse(reader.GetString(1), out var version) && version >= new Version(0, 8));
    }

    /// <summary>The installed extension; installs it when the user may. The caller has an open transaction.</summary>
    public static async Task<VectorExtension> RequireAsync(NpgsqlConnection connection, CancellationToken cancellationToken)
    {
        if (await FindAsync(connection, cancellationToken) is { } installed)
        {
            return installed;
        }
        // The extension belongs to the whole database. Always the last lock a transaction takes, so two of them cannot wait for each other.
        await connection.ExecuteAsync("SELECT pg_advisory_xact_lock($1)", [Sql.LockKey("contextindex.engine.extension")], cancellationToken);
        if (await FindAsync(connection, cancellationToken) is { } installedMeanwhile)
        {
            return installedMeanwhile;
        }
        try
        {
            await connection.ExecuteAsync("CREATE EXTENSION vector", [], cancellationToken);
        }
        catch (PostgresException exception)
        {
            throw Missing(exception);
        }
        return await FindAsync(connection, cancellationToken) ?? throw Missing(null);
    }

    public static StoreFailureException Missing(Exception? exception) =>
        PostgreSqlFailures.Unusable("the database has no pgvector extension; an administrator installs it with CREATE EXTENSION vector", exception);
}
