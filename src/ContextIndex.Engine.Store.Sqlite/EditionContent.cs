// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace ContextIndex.Engine.Store.Sqlite;

/// <summary>A table whose rows are in the content hash.</summary>
/// <param name="Name">The table.</param>
/// <param name="Columns">All its columns in their order.</param>
/// <param name="Order">Its key, so the rows come in one order wherever they lie in the file.</param>
/// <param name="Role">The part of the edition it belongs to; the tables of one part follow each other.</param>
internal sealed record EditionTable(string Name, string[] Columns, string Order, string Role)
{
    /// <summary>
    /// Not in every index: SQLite creates the table when it needs it, or the keyword index is in memory. The hash of the definitions tells when
    /// somebody removed one.
    /// </summary>
    public bool IsOptional => Name.StartsWith("sqlite_", StringComparison.Ordinal) || Name.StartsWith("chunks_fts_", StringComparison.Ordinal);

    public string Select => $"SELECT {string.Join(", ", Columns)} FROM {Name} ORDER BY {Order};";
}

/// <summary>
/// Reads an edition without trusting it: the definitions, the structure and all rows. Memory is limited by the page cache and the
/// longest single value (<see cref="MaxValueBytes"/>), not by the size of the file.
/// </summary>
internal sealed class EditionContent : IAsyncDisposable
{
    public const string ManifestTable = "edition_manifest";
    public const string CreateManifestTable =
        $"CREATE TABLE {ManifestTable}(id INTEGER PRIMARY KEY, manifest BLOB NOT NULL, signature BLOB NOT NULL)";

    /// <summary>The longest text or blob in a signed edition: 64 MiB.</summary>
    private const int MaxValueBytes = 64 * 1024 * 1024;
    private const int PageCacheKibibytes = 16 * 1024;

    /// <summary>Instructions of SQLite between two looks at the cancellation token.</summary>
    private const int CancellationInterval = 10_000;

    /// <summary>
    /// Every table with rows of its own. The tables behind the search index are here too: without them somebody could hide a passage
    /// from the search and leave its text untouched. A test compares the list with the schema.
    /// </summary>
    public static readonly EditionTable[] Tables =
    [
        new("store_props", ["name", "value"], "name", EditionPartRoles.Metadata),
        new("meta", ["key", "value"], "key", EditionPartRoles.Metadata),
        new("generations", ["collection_id", "generation"], "collection_id", EditionPartRoles.Metadata),
        new("sweep_runs", ["collection_id", "source_id", "last_run"], "collection_id, source_id", EditionPartRoles.Metadata),
        new("documents",
            ["id", "collection_id", "source_id", "doc_key", "kind", "content_hash", "change_token", "title", "language",
             "analyzer_fingerprint", "attributes", "chunk_count", "seen_run"], "id", EditionPartRoles.Documents),
        new("chunks",
            ["id", "document_id", "ordinal", "text", "search_text", "text_hash", "line_start", "line_end", "heading_path", "page"], "id", EditionPartRoles.Documents),
        new("chunks_fts_data", ["id", "block"], "id", EditionPartRoles.KeywordIndex),
        new("chunks_fts_idx", ["segid", "term", "pgno"], "segid, term", EditionPartRoles.KeywordIndex),
        new("chunks_fts_content", ["id", "c0"], "id", EditionPartRoles.KeywordIndex),
        new("chunks_fts_docsize", ["id", "sz"], "id", EditionPartRoles.KeywordIndex),
        new("chunks_fts_config", ["k", "v"], "k", EditionPartRoles.KeywordIndex),
        new("embeddings", ["chunk_id", "model", "dimensions", "vector"], "chunk_id, model", EditionPartRoles.Vectors),
        new("graph_nodes", ["collection_id", "node_id", "kind", "label", "source_id", "doc_key"], "collection_id, node_id", EditionPartRoles.Graph),
        new("graph_edges", ["id", "collection_id", "from_id", "to_id", "kind"], "id", EditionPartRoles.Graph),
        new("sqlite_sequence", ["name", "seq"], "name, seq", EditionPartRoles.Statistics),
        new("sqlite_stat1", ["tbl", "idx", "stat"], "tbl, idx, stat", EditionPartRoles.Statistics),
    ];

    /// <summary>
    /// The tables of the facts, which only an index with facts has (<see cref="SqliteFactSchema"/>). They come after all others, so the hash of
    /// an edition without facts is the one of an engine that does not know them.
    /// </summary>
    public static readonly EditionTable[] FactTables =
    [
        new("fact_sets", ["id", "document_id", "producer", "version", "problem", "fact_count"], "id", EditionPartRoles.Facts),
        new("facts",
            ["id", "set_id", "document_id", "kind", "fact_key", "target", "name", "name_folded", "parent", "certainty", "ordinal", "line_start",
             "line_end", "page", "attributes", "link_collection", "link_key", "link_state"], "id", EditionPartRoles.Facts),
        new("fact_state", ["collection_id", "generation"], "collection_id", EditionPartRoles.Facts),
    ];

    private static readonly HashSet<string> AllowedObjects =
    [
        .. Tables.Select(table => "table " + table.Name), "table chunks_fts", "table " + ManifestTable,
        "view chunk_search",
        "index sqlite_autoindex_documents_1", "index sqlite_autoindex_chunks_1", "index sqlite_autoindex_embeddings_1",
        "index documents_collection_kind", "index chunks_text_hash", "index embeddings_model", "index graph_edges_collection",
        .. FactTables.Select(table => "table " + table.Name), "index sqlite_autoindex_fact_sets_1",
        "index facts_set", "index facts_key", "index facts_target", "index facts_name", "index facts_parent", "index facts_link",
    ];

    private readonly SqliteConnection _connection;
    private readonly CancellationToken _cancellationToken;

    private EditionContent(SqliteConnection connection, CancellationToken cancellationToken)
    {
        _connection = connection;
        _cancellationToken = cancellationToken;
    }

    /// <summary>Opens the file as immutable: SQLite then neither reads nor writes a journal beside it.</summary>
    public static Task<EditionContent> OpenAsync(string path, CancellationToken cancellationToken) => OpenAsync(
        new SqliteConnectionStringBuilder
        {
            DataSource = EditionSeal.ImmutableDataSource(path), Mode = SqliteOpenMode.ReadOnly, Pooling = false,
        }, null, cancellationToken);

    /// <summary>Reads the bytes of an image instead of a path.</summary>
    public static Task<EditionContent> OpenAsync(EditionImage image, CancellationToken cancellationToken) => OpenAsync(
        new SqliteConnectionStringBuilder { DataSource = ":memory:", Mode = SqliteOpenMode.Memory, Pooling = false },
        image, cancellationToken);

    private static async Task<EditionContent> OpenAsync(
        SqliteConnectionStringBuilder source, EditionImage? image, CancellationToken cancellationToken)
    {
        var connection = new SqliteConnection(source.ToString());
        try
        {
            await connection.OpenAsync(cancellationToken);
            image?.Attach(connection);
            var handle = connection.Handle!;
            // Nothing in the definitions may run code.
            Configure(handle, raw.SQLITE_DBCONFIG_DEFENSIVE, 1);
            Configure(handle, raw.SQLITE_DBCONFIG_TRUSTED_SCHEMA, 0);
            Configure(handle, raw.SQLITE_DBCONFIG_ENABLE_TRIGGER, 0);
            Configure(handle, raw.SQLITE_DBCONFIG_ENABLE_VIEW, 0);
            raw.sqlite3_limit(handle, raw.SQLITE_LIMIT_LENGTH, MaxValueBytes);
            raw.sqlite3_progress_handler(
                handle, CancellationInterval, _ => cancellationToken.IsCancellationRequested ? 1 : 0, null);
            var content = new EditionContent(connection, cancellationToken);
            content.Execute($"PRAGMA cache_size = -{PageCacheKibibytes}; PRAGMA cell_size_check = ON; PRAGMA query_only = ON;");
            return content;
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }

    /// <summary>Whether there is a table, index, trigger or view that the engine never writes into an edition.</summary>
    public bool HasUnexpectedObjects()
    {
        using var command = Command("SELECT type, name FROM sqlite_schema;");
        using var reader = command.ExecuteReader();
        while (Next(reader))
        {
            if (reader.IsDBNull(0) || reader.IsDBNull(1) || !AllowedObjects.Contains($"{reader.GetString(0)} {reader.GetString(1)}"))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>The signed bytes and the signature. The table must look as the engine creates it and have one row.</summary>
    public (ManifestState State, byte[] Manifest, byte[] Signature) ReadManifest()
    {
        using (var command = Command($"SELECT sql FROM sqlite_schema WHERE type = 'table' AND name = '{ManifestTable}';"))
        {
            switch (command.ExecuteScalar())
            {
                case null:
                    return (ManifestState.Missing, [], []);
                case not CreateManifestTable:
                    return (ManifestState.Damaged, [], []);
            }
        }
        using var rows = Command(
            $"SELECT manifest, signature FROM {ManifestTable} WHERE typeof(manifest) = 'blob' AND typeof(signature) = 'blob' " +
            $"AND length(manifest) <= {EditionManifestFormat.MaxBytes} AND length(signature) <= 1024 " +
            $"AND (SELECT COUNT(*) FROM (SELECT 1 FROM {ManifestTable} LIMIT 2)) = 1;");
        using var reader = rows.ExecuteReader();
        return Next(reader)
            ? (ManifestState.Found, reader.GetFieldValue<byte[]>(0), reader.GetFieldValue<byte[]>(1))
            : (ManifestState.Damaged, [], []);
    }

    public enum ManifestState
    {
        Missing,
        Damaged,
        Found,
    }

    /// <summary>The hash of all definitions: nobody can add a column, a condition or an index, or change one.</summary>
    public EditionPart HashSchema()
    {
        using var hash = new Digest("schema");
        hash.BeginPart();
        Append(hash, "sqlite_schema", 4, "SELECT type, name, tbl_name, sql FROM sqlite_schema ORDER BY type, name;");
        var (_, size) = hash.EndPart();
        var whole = hash.Finish();
        return new EditionPart(EditionPartRoles.Schema, whole, size);
    }

    /// <summary>
    /// Whether SQLite finds the structure in order. The content hash reads the tables; this check makes sure that every index has
    /// exactly the rows of its table and that a lookup finds what a full read finds.
    /// </summary>
    public bool IsStructureSound()
    {
        using var command = Command("PRAGMA integrity_check(1);");
        return command.ExecuteScalar() is "ok";
    }

    /// <summary>
    /// The hash of every row of every table, with the type and length of each value, and in the same pass the hash of each part
    /// (<see cref="EditionTable.Role"/>) over its share of those bytes.
    /// </summary>
    public (string Content, IReadOnlyList<EditionPart> Parts) HashRows()
    {
        using var hash = new Digest("content");
        var parts = new List<EditionPart>();
        var present = ((EditionTable[])[.. Tables, .. FactTables])
            .Where(table => (!table.IsOptional && !FactTables.Contains(table)) || Exists(table.Name));
        foreach (var part in present.GroupBy(table => table.Role))
        {
            hash.BeginPart();
            foreach (var table in part)
            {
                Append(hash, table.Name, table.Columns.Length, table.Select);
            }
            var (sha256, size) = hash.EndPart();
            parts.Add(new EditionPart(part.Key, sha256, size));
        }
        return (hash.Finish(), parts);
    }

    /// <summary>What the edition contains, for its manifest.</summary>
    public (IReadOnlyList<EditionCollection> Collections, long Vectors) Count()
    {
        var collections = new List<EditionCollection>();
        // A rebuilt collection is stored under another id; the engine keeps the link in this meta value (CollectionVersions).
        using (var command = Command("""
            SELECT COALESCE(
                       (SELECT substr(m.key, 19, length(m.key) - 27) FROM meta m
                        WHERE m.key LIKE 'engine.collection.%.versions' AND json_valid(m.value)
                          AND json_extract(m.value, '$.Live.StoredId') = d.collection_id LIMIT 1),
                       d.collection_id),
                   COUNT(*), SUM(d.chunk_count)
            FROM documents d GROUP BY d.collection_id;
            """))
        {
            using var reader = command.ExecuteReader();
            while (Next(reader))
            {
                collections.Add(new EditionCollection(reader.GetString(0), reader.GetInt64(1), reader.GetInt64(2)));
            }
        }
        using var vectors = Command("SELECT COUNT(*) FROM embeddings;");
        return ([.. collections.OrderBy(collection => collection.Id, StringComparer.Ordinal)], (long)vectors.ExecuteScalar()!);
    }

    /// <summary>The embedding models with vectors, for the manifest.</summary>
    public IReadOnlyList<EditionEmbeddingModel> EmbeddingModels()
    {
        var rows = new List<(string Model, int Dimensions, string Collection, long Vectors)>();
        // The id of a rebuilt collection as in Count().
        using (var command = Command("""
            SELECT e.model, e.dimensions,
                   COALESCE(
                       (SELECT substr(m.key, 19, length(m.key) - 27) FROM meta m
                        WHERE m.key LIKE 'engine.collection.%.versions' AND json_valid(m.value)
                          AND json_extract(m.value, '$.Live.StoredId') = d.collection_id LIMIT 1),
                       d.collection_id),
                   COUNT(*)
            FROM embeddings e JOIN chunks c ON c.id = e.chunk_id JOIN documents d ON d.id = c.document_id
            GROUP BY e.model, e.dimensions, d.collection_id;
            """))
        {
            using var reader = command.ExecuteReader();
            while (Next(reader))
            {
                rows.Add((reader.GetString(0), reader.GetInt32(1), reader.GetString(2), reader.GetInt64(3)));
            }
        }
        return
        [
            .. rows.GroupBy(row => (row.Model, row.Dimensions))
                .OrderBy(model => model.Key.Model, StringComparer.Ordinal).ThenBy(model => model.Key.Dimensions)
                .Select(model => new EditionEmbeddingModel(
                    model.Key.Model, model.Key.Dimensions, model.Sum(row => row.Vectors),
                    [.. model.Select(row => row.Collection).Order(StringComparer.Ordinal)])),
        ];
    }

    public ValueTask DisposeAsync() => _connection.DisposeAsync();

    private static void Configure(sqlite3 handle, int option, int value) =>
        SqliteException.ThrowExceptionForRC(raw.sqlite3_db_config(handle, option, value, out _), handle);

    private bool Exists(string table)
    {
        using var command = Command("SELECT 1 FROM sqlite_schema WHERE type = 'table' AND name = @table;");
        command.Parameters.AddWithValue("@table", table);
        return command.ExecuteScalar() is not null;
    }

    private void Append(Digest hash, string name, int columns, string select)
    {
        hash.BeginTable(name, columns);
        using var command = Command(select);
        using var reader = command.ExecuteReader();
        // Straight from SQLite: no string or array per value, and the bytes as they are stored, also when they are no valid text.
        var row = reader.Handle!;
        while (Next(reader))
        {
            hash.BeginRow();
            for (var i = 0; i < columns; i++)
            {
                hash.AppendValue(row, i);
            }
        }
        hash.EndTable();
    }

    private bool Next(SqliteDataReader reader)
    {
        _cancellationToken.ThrowIfCancellationRequested();
        return reader.Read();
    }

    private void Execute(string sql)
    {
        using var command = Command(sql);
        command.ExecuteNonQuery();
    }

    private SqliteCommand Command(string sql)
    {
        _cancellationToken.ThrowIfCancellationRequested();
        var command = _connection.CreateCommand();
        command.CommandText = sql;
        command.CommandTimeout = 0;
        return command;
    }

    /// <summary>
    /// SHA-256 over a form that is unique for its content: every table begins with its name and the number of its columns and ends
    /// with the number of its rows, and every value has its type and, for texts and blobs, its length. So no value can move into the
    /// next column, row or table without a change of the hash. Numbers are big-endian.
    /// </summary>
    private sealed class Digest : IDisposable
    {
        private const byte Table = 0x10;
        private const byte Row = 0x11;
        private const byte End = 0x12;

        private readonly IncrementalHash _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        private readonly byte[] _buffer = new byte[64 * 1024];
        private int _used;
        private long _rows;
        // The part whose bytes go into a hash of their own as well.
        private IncrementalHash? _part;
        private long _partSize;

        public void BeginPart()
        {
            Flush();
            _part = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            _partSize = 0;
        }

        public (string Sha256, long Size) EndPart()
        {
            Flush();
            using var part = _part!;
            _part = null;
            return (Convert.ToHexStringLower(part.GetHashAndReset()), _partSize);
        }

        public Digest(string subject) => AppendText($"ContextIndex.Engine signed edition, {subject} format 1");

        public void BeginTable(string name, int columns)
        {
            _rows = 0;
            AppendByte(Table);
            AppendText(name);
            AppendNumber(columns);
        }

        public void BeginRow()
        {
            _rows++;
            AppendByte(Row);
        }

        public void EndTable()
        {
            AppendByte(End);
            AppendNumber(_rows);
        }

        public void AppendValue(sqlite3_stmt row, int column)
        {
            var type = raw.sqlite3_column_type(row, column);
            AppendByte((byte)type);
            switch (type)
            {
                case raw.SQLITE_INTEGER:
                    AppendNumber(raw.sqlite3_column_int64(row, column));
                    break;
                case raw.SQLITE_FLOAT:
                    AppendNumber(BitConverter.DoubleToInt64Bits(raw.sqlite3_column_double(row, column)));
                    break;
                case raw.SQLITE_TEXT or raw.SQLITE_BLOB:
                    var bytes = raw.sqlite3_column_blob(row, column);
                    AppendNumber(bytes.Length);
                    Append(bytes);
                    break;
            }
        }

        public string Finish()
        {
            Flush();
            return Convert.ToHexStringLower(_hash.GetHashAndReset());
        }

        public void Dispose()
        {
            _part?.Dispose();
            _hash.Dispose();
        }

        private void AppendText(string text)
        {
            var bytes = Encoding.UTF8.GetBytes(text);
            AppendNumber(bytes.Length);
            Append(bytes);
        }

        private void AppendNumber(long number)
        {
            Reserve(sizeof(long));
            BinaryPrimitives.WriteInt64BigEndian(_buffer.AsSpan(_used), number);
            _used += sizeof(long);
        }

        private void AppendByte(byte value)
        {
            Reserve(1);
            _buffer[_used++] = value;
        }

        private void Append(ReadOnlySpan<byte> bytes)
        {
            if (bytes.Length > _buffer.Length)
            {
                Flush();
                Hash(bytes);
                return;
            }
            Reserve(bytes.Length);
            bytes.CopyTo(_buffer.AsSpan(_used));
            _used += bytes.Length;
        }

        private void Reserve(int length)
        {
            if (_buffer.Length - _used < length)
            {
                Flush();
            }
        }

        private void Flush()
        {
            Hash(_buffer.AsSpan(0, _used));
            _used = 0;
        }

        private void Hash(ReadOnlySpan<byte> bytes)
        {
            _hash.AppendData(bytes);
            if (_part is not null)
            {
                _part.AppendData(bytes);
                _partSize += bytes.Length;
            }
        }
    }
}
