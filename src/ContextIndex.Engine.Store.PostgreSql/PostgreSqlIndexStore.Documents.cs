// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Globalization;
using System.Text;
using System.Text.Json;
using Npgsql;

namespace ContextIndex.Engine.Store.PostgreSql;

public sealed partial class PostgreSqlIndexStore
{
    private const string DocumentColumns =
        "d.id, d.collection_id, d.source_id, d.doc_key, d.kind, d.content_hash, d.change_token, d.title, d.language, " +
        "d.analyzer_fingerprint, d.attributes, d.chunk_count";

    private const string ChunkColumns =
        "c.id, c.document_id, c.ordinal, c.text, c.search_text, c.text_hash, c.line_start, c.line_end, c.heading_path, c.page";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.General);

    // ---------------------------------------------------------------- write

    /// <inheritdoc/>
    protected override async ValueTask<IReadOnlyList<DocumentState>> GetDocumentStatesCoreAsync(
        string collectionId, Guid sourceId, CancellationToken cancellationToken)
    {
        await using var read = await OpenReadAsync(cancellationToken);
        await using var command = read.Connection.Command(
            $"SELECT source_id, doc_key, change_token, content_hash, analyzer_fingerprint FROM {_t.Documents} " +
            "WHERE collection_id = $1 AND source_id = $2 ORDER BY id",
            collectionId, sourceId);
        return await ReadListAsync(command, static reader => new DocumentState(
            reader.GetGuid(0),
            reader.GetString(1),
            reader.IsDBNull(2) ? null : reader.GetString(2),
            reader.GetText(3)!,
            reader.GetText(4)), cancellationToken);
    }

    /// <inheritdoc/>
    protected override async ValueTask UpsertDocumentsCoreAsync(
        IReadOnlyList<IndexDocument> documents, CancellationToken cancellationToken)
    {
        await using var write = await BeginDocumentWriteAsync(documents, cancellationToken);
        var writer = new DocumentWriter(this, write);
        foreach (var document in documents)
        {
            // Read before the write below deletes the old chunks and their vectors: only for the same document text under another
            // analyzer fingerprint, so this costs nothing for every other write.
            var carryable = await FindCarryableVectorsAsync(write.Connection, document, cancellationToken);
            var id = await writer.WriteAsync(document, cancellationToken);
            if (carryable.Count > 0)
            {
                await CarryVectorsAsync(write.Connection, document, id, carryable, cancellationToken);
            }
        }
        foreach (var collectionId in documents.Select(d => d.CollectionId).Distinct(StringComparer.Ordinal))
        {
            await write.Facts.BumpGenerationAsync(collectionId, cancellationToken);
        }
        await write.CommitAsync(cancellationToken);
    }

    /// <summary>
    /// The vectors of the old chunks of a document whose text (content hash) did not change but whose analyzer fingerprint did, keyed by
    /// chunk text hash: a new chunk with the same text as one of these keeps its vectors instead of being embedded again. Empty when the
    /// document is new, its content changed too, or its fingerprint did not change (the existing fast path above keeps everything then).
    /// </summary>
    private async Task<Dictionary<string, Queue<List<(string Model, float[] Vector)>>>> FindCarryableVectorsAsync(
        NpgsqlConnection connection, IndexDocument document, CancellationToken cancellationToken)
    {
        var carryable = new Dictionary<string, Queue<List<(string, float[])>>>(StringComparer.Ordinal);
        long storedId;
        await using (var find = connection.Command(
            $"SELECT id, content_hash, analyzer_fingerprint FROM {_t.Documents} WHERE collection_id = $1 AND source_id = $2 AND key_hash = $3",
            document.CollectionId, document.SourceId, Sql.KeyHash(document.Key)))
        await using (var reader = await find.ExecuteReaderAsync(cancellationToken))
        {
            if (!await reader.ReadAsync(cancellationToken))
            {
                return carryable;
            }
            storedId = reader.GetInt64(0);
            if (reader.GetText(1) != document.ContentHash || reader.GetText(2) == document.AnalyzerFingerprint)
            {
                return carryable;
            }
        }
        await using var old = connection.Command(
            $"SELECT c.id, c.text_hash, m.name, e.embedding::real[] FROM {_t.Chunks} c " +
            $"LEFT JOIN {_t.Embeddings} e ON e.chunk_id = c.id LEFT JOIN {_t.Models} m ON m.id = e.model_id " +
            "WHERE c.document_id = $1 ORDER BY c.id", storedId);
        await using var vectors = await old.ExecuteReaderAsync(cancellationToken);
        long? chunkId = null;
        var bundle = new List<(string, float[])>();
        var textHash = "";
        while (await vectors.ReadAsync(cancellationToken))
        {
            if (vectors.GetInt64(0) != chunkId)
            {
                Keep();
                chunkId = vectors.GetInt64(0);
                textHash = vectors.GetText(1)!;
                bundle = [];
            }
            if (!vectors.IsDBNull(2))
            {
                bundle.Add((vectors.GetText(2)!, vectors.GetFieldValue<float[]>(3)));
            }
        }
        Keep();
        return carryable;

        void Keep()
        {
            if (chunkId is not null)
            {
                (carryable.TryGetValue(textHash, out var bundles) ? bundles : carryable[textHash] = []).Enqueue(bundle);
            }
        }
    }

    /// <summary>Writes the vectors <see cref="FindCarryableVectorsAsync"/> found, onto the new chunks with the same text.</summary>
    private async Task CarryVectorsAsync(
        NpgsqlConnection connection, IndexDocument document, long documentId,
        Dictionary<string, Queue<List<(string Model, float[] Vector)>>> carryable, CancellationToken cancellationToken)
    {
        await using var ids = connection.Command($"SELECT ordinal, id FROM {_t.Chunks} WHERE document_id = $1", documentId);
        var chunkIdByOrdinal = (await ReadListAsync(ids, static r => (Ordinal: r.GetInt32(0), Id: r.GetInt64(1)), cancellationToken))
            .ToDictionary(row => row.Ordinal, row => row.Id);
        var modelIds = new Dictionary<string, int>(StringComparer.Ordinal);
        var rows = new List<(long ChunkId, int ModelId, float[] Vector)>();
        foreach (var chunk in document.Chunks)
        {
            if (!carryable.TryGetValue(chunk.TextHash, out var bundles) || !bundles.TryDequeue(out var bundle)
                || !chunkIdByOrdinal.TryGetValue(chunk.Ordinal, out var newChunkId))
            {
                continue;
            }
            foreach (var (model, vector) in bundle)
            {
                if (!modelIds.TryGetValue(model, out var modelId))
                {
                    modelId = await ModelIdAsync(connection, model, cancellationToken);
                    modelIds[model] = modelId;
                }
                rows.Add((newChunkId, modelId, vector));
            }
        }
        if (rows.Count > 0)
        {
            await InsertVectorsAsync(connection, document.CollectionId, rows, cancellationToken);
        }
    }

    /// <summary>
    /// Native: chunks are written in small groups as they arrive, inside one transaction. The document becomes visible at commit, or
    /// not at all when the stream fails, is cancelled or has invalid ordinals.
    /// </summary>
    protected override async ValueTask<UpsertResult> UpsertStreamedDocumentCoreAsync(
        IndexDocument document, IAsyncEnumerable<DocumentChunk> chunks, CancellationToken cancellationToken)
    {
        await using var write = await BeginDocumentWriteAsync([document], cancellationToken);
        if (await new DocumentWriter(this, write).WriteStreamedAsync(document, chunks, cancellationToken) is { } reason)
        {
            return new UpsertResult(0, [new DocumentRejection(document.CollectionId, document.SourceId, document.Key, reason)]);
        }
        await write.Facts.BumpGenerationAsync(document.CollectionId, cancellationToken);
        await write.CommitAsync(cancellationToken);
        return new UpsertResult(1, []);
    }

    /// <summary>
    /// Opens the transaction that writes documents, with the tables for their facts, and discards older facts that do not fit any more.
    /// </summary>
    private async ValueTask<WriteTransaction> BeginDocumentWriteAsync(
        IReadOnlyList<IndexDocument> documents, CancellationToken cancellationToken)
    {
        var collectionIds = documents.Select(d => d.CollectionId).Distinct(StringComparer.Ordinal).ToArray();
        var write = documents.Any(document => document.FactSets is { Count: > 0 })
            ? await BeginFactWriteAsync(collectionIds, cancellationToken)
            : await OpenWriteAsync(collectionIds, cancellationToken);
        try
        {
            foreach (var collectionId in collectionIds)
            {
                await write.Facts.SynchronizeAsync(collectionId, cancellationToken);
            }
            return write;
        }
        catch
        {
            await write.DisposeAsync();
            throw;
        }
    }

    /// <inheritdoc/>
    protected override async ValueTask<int> UpdateRevisionsCoreAsync(
        string collectionId, IReadOnlyList<RevisionUpdate> updates, CancellationToken cancellationToken)
    {
        await using var write = await BeginWriteAsync(collectionId, cancellationToken);
        var updated = 0;
        foreach (var update in updates)
        {
            updated += await write.Connection.ExecuteAsync(
                $"UPDATE {_t.Documents} SET change_token = $1 WHERE collection_id = $2 AND source_id = $3 AND key_hash = $4",
                [Sql.Text(update.ChangeToken), collectionId, update.SourceId, Sql.KeyHash(update.Key)], cancellationToken);
        }
        await write.Facts.BumpGenerationAsync(collectionId, cancellationToken);
        await write.CommitAsync(cancellationToken);
        return updated;
    }

    // ---------------------------------------------------------------- read

    /// <inheritdoc/>
    protected override async ValueTask<IReadOnlyList<StoredDocument>> GetDocumentsCoreAsync(
        IReadOnlyList<long> documentIds, CancellationToken cancellationToken)
    {
        if (documentIds.Count == 0)
        {
            return [];
        }
        await using var read = await OpenReadAsync(cancellationToken);
        await using var command = read.Connection.Command(
            $"SELECT {DocumentColumns} FROM unnest($1) WITH ORDINALITY AS i(id, no) JOIN {_t.Documents} d ON d.id = i.id ORDER BY i.no",
            documentIds.ToArray());
        return await ReadListAsync(command, ReadDocument, cancellationToken);
    }

    /// <inheritdoc/>
    protected override async ValueTask<StoredDocument?> FindDocumentCoreAsync(
        string collectionId, Guid sourceId, string key, CancellationToken cancellationToken)
    {
        await using var read = await OpenReadAsync(cancellationToken);
        await using var command = read.Connection.Command(
            $"SELECT {DocumentColumns} FROM {_t.Documents} d WHERE d.collection_id = $1 AND d.source_id = $2 AND d.key_hash = $3",
            collectionId, sourceId, Sql.KeyHash(key));
        return (await ReadListAsync(command, ReadDocument, cancellationToken)).SingleOrDefault();
    }

    /// <inheritdoc/>
    protected override async ValueTask<DocumentPage> ListDocumentsCoreAsync(DocumentListQuery query, CancellationToken cancellationToken)
    {
        await using var read = await OpenReadAsync(cancellationToken);
        await using var command = read.Connection.Command(string.Empty, query.CollectionId, query.AfterId ?? 0, query.Limit + 1);
        var sql = new StringBuilder($"SELECT {DocumentColumns} FROM {_t.Documents} d WHERE d.collection_id = $1 AND d.id > $2");
        void Filter(string column, object? value)
        {
            if (value is not null)
            {
                command.Parameters.Add([value]);
                sql.Append(CultureInfo.InvariantCulture, $" AND {column} = ${command.Parameters.Count}");
            }
        }
        Filter("d.source_id", query.SourceId);
        Filter("d.kind", query.Kind);
        Filter("d.language", query.Language is null ? null : Sql.Encode(query.Language));
        command.CommandText = sql.Append(" ORDER BY d.id LIMIT $3").ToString();
        var items = await ReadListAsync(command, ReadDocument, cancellationToken);
        return TakePage(items, query.Limit) ? new DocumentPage(items, items[^1].Id) : new DocumentPage(items, null);
    }

    /// <inheritdoc/>
    protected override async ValueTask<IReadOnlyList<StoredChunk>> GetChunksCoreAsync(
        IReadOnlyList<long> chunkIds, CancellationToken cancellationToken)
    {
        if (chunkIds.Count == 0)
        {
            return [];
        }
        await using var read = await OpenReadAsync(cancellationToken);
        await using var command = read.Connection.Command(
            $"SELECT {ChunkColumns} FROM unnest($1) WITH ORDINALITY AS i(id, no) JOIN {_t.Chunks} c ON c.id = i.id ORDER BY i.no",
            chunkIds.ToArray());
        return await ReadListAsync(command, ReadChunk, cancellationToken);
    }

    /// <inheritdoc/>
    protected override async ValueTask<IReadOnlyList<StoredChunk>> GetDocumentChunkPageCoreAsync(
        long documentId, int fromOrdinal, int count, CancellationToken cancellationToken)
    {
        await using var read = await OpenReadAsync(cancellationToken);
        await using var command = read.Connection.Command(
            $"SELECT {ChunkColumns} FROM {_t.Chunks} c WHERE c.document_id = $1 AND c.ordinal >= $2 ORDER BY c.ordinal LIMIT $3",
            documentId, fromOrdinal, count);
        return await ReadListAsync(command, ReadChunk, cancellationToken);
    }

    /// <inheritdoc/>
    protected override async ValueTask<IReadOnlyList<DocumentSection>> GetSectionsCoreAsync(
        long documentId, CancellationToken cancellationToken)
    {
        await using var read = await OpenReadAsync(cancellationToken);
        await using var command = read.Connection.Command(
            $"SELECT ordinal, heading_path, line_start, line_end FROM {_t.Chunks} WHERE document_id = $1 ORDER BY ordinal",
            documentId);
        var chunks = await ReadListAsync(
            command,
            static reader => PostgreSqlFailures.Stored(reader, static reader => (
                reader.GetInt32(0),
                (IReadOnlyList<string>?)ReadHeadings(reader, 1),
                reader.IsDBNull(2) || reader.IsDBNull(3) ? (LineRange?)null : new LineRange(reader.GetInt32(2), reader.GetInt32(3)))),
            cancellationToken);
        return CollectSections(chunks);
    }

    /// <inheritdoc/>
    protected override async ValueTask<string?> GetDocumentContentCoreAsync(long documentId, CancellationToken cancellationToken)
    {
        await using var read = await OpenReadAsync(cancellationToken);
        // One row with a null for a document without chunks, none for a missing document.
        await using var command = read.Connection.Command(
            $"SELECT c.text FROM {_t.Documents} d LEFT JOIN {_t.Chunks} c ON c.document_id = d.id WHERE d.id = $1 ORDER BY c.ordinal",
            documentId);
        var texts = await ReadListAsync(command, static reader => reader.GetText(0), cancellationToken);
        return texts.Count == 0 ? null : string.Join('\n', texts);
    }

    // ---------------------------------------------------------------- deletion

    /// <inheritdoc/>
    protected override async ValueTask<int> DeleteDocumentsCoreAsync(
        string collectionId, Guid sourceId, IReadOnlyCollection<string> keys, CancellationToken cancellationToken)
    {
        await using var write = await BeginWriteAsync(collectionId, cancellationToken);
        var deleted = await DeleteDocumentsWhereAsync(
            write, "collection_id = $1 AND source_id = $2 AND key_hash IN (SELECT unnest($3))",
            [collectionId, sourceId, keys.Select(Sql.KeyHash).ToArray()], cancellationToken);
        await write.Facts.BumpGenerationAsync(collectionId, cancellationToken);
        await write.CommitAsync(cancellationToken);
        return deleted;
    }

    /// <inheritdoc/>
    protected override async ValueTask<int> DeleteSourceCoreAsync(string collectionId, Guid sourceId, CancellationToken cancellationToken)
    {
        await using var write = await BeginWriteAsync(collectionId, cancellationToken);
        object[] source = [collectionId, sourceId];
        var deleted = await DeleteDocumentsWhereAsync(
            write, "collection_id = $1 AND source_id = $2", source, cancellationToken);
        await write.Connection.ExecuteAsync(
            $"DELETE FROM {_t.SweepRuns} WHERE collection_id = $1 AND source_id = $2", source, cancellationToken);
        await write.Facts.BumpGenerationAsync(collectionId, cancellationToken);
        await write.CommitAsync(cancellationToken);
        return deleted;
    }

    /// <inheritdoc/>
    protected override async ValueTask DeleteCollectionCoreAsync(string collectionId, CancellationToken cancellationToken)
    {
        await using var write = await BeginWriteAsync(collectionId, cancellationToken);
        await DeleteDocumentsWhereAsync(write, "collection_id = $1", [collectionId], cancellationToken);
        foreach (var table in new[] { _t.Corpus, _t.SweepRuns, _t.GraphNodes, _t.GraphEdges })
        {
            await write.Connection.ExecuteAsync($"DELETE FROM {table} WHERE collection_id = $1", [collectionId], cancellationToken);
        }
        // The generation counter stays (it must never go back) and is raised.
        await write.Facts.BumpGenerationAsync(collectionId, cancellationToken);
        await write.CommitAsync(cancellationToken);
    }

    /// <summary>Deletes the documents matching <paramref name="where"/> with their chunks, vectors and facts. Returns the count.</summary>
    private async Task<int> DeleteDocumentsWhereAsync(
        WriteTransaction write, string where, object[] values, CancellationToken cancellationToken) =>
        (int)await write.Connection.ScalarAsync<long>(
            $"WITH doomed AS (DELETE FROM {_t.Documents} WHERE {where} RETURNING id, collection_id), {DeleteChunksOfDoomed()}" +
            $"{await write.Facts.DeleteOfDoomedAsync(cancellationToken)} SELECT count(*) FROM doomed",
            values, cancellationToken);

    /// <summary>Common table expressions that delete the chunks and vectors of the documents in <c>doomed(id, collection_id)</c>.</summary>
    private string DeleteChunksOfDoomed() =>
        $"gone AS (DELETE FROM {_t.Chunks} c USING doomed WHERE c.document_id = doomed.id RETURNING c.id, c.word_count, doomed.collection_id), " +
        $"vectors AS (DELETE FROM {_t.Embeddings} e USING gone WHERE e.chunk_id = gone.id), " +
        $"totals AS (UPDATE {_t.Corpus} t SET chunks = t.chunks - g.chunks, words = t.words - g.words " +
        "FROM (SELECT collection_id, count(*) AS chunks, sum(word_count) AS words FROM gone GROUP BY collection_id) g " +
        "WHERE t.collection_id = g.collection_id)";

    // ---------------------------------------------------------------- row readers

    private static async Task<List<T>> ReadListAsync<T>(
        NpgsqlCommand command, Func<NpgsqlDataReader, T> read, CancellationToken cancellationToken)
    {
        var items = new List<T>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            items.Add(read(reader));
        }
        return items;
    }

    /// <summary>Removes the extra row that a page query asks for; true when there was one, so another page follows.</summary>
    private static bool TakePage<T>(List<T> items, int limit)
    {
        if (items.Count <= limit)
        {
            return false;
        }
        items.RemoveAt(items.Count - 1);
        return true;
    }

    private static StoredDocument ReadDocument(NpgsqlDataReader reader) => PostgreSqlFailures.Stored(reader, static reader => new StoredDocument
    {
        Id = reader.GetInt64(0),
        CollectionId = reader.GetString(1),
        SourceId = reader.GetGuid(2),
        Key = reader.GetString(3),
        Kind = reader.GetString(4),
        ContentHash = reader.GetText(5)!,
        ChangeToken = reader.GetText(6),
        Title = reader.GetText(7),
        Language = reader.GetText(8),
        AnalyzerFingerprint = reader.GetText(9),
        Attributes = new Dictionary<string, string>(
            (reader.IsDBNull(10) ? null : JsonSerializer.Deserialize<Dictionary<string, string>>(reader.GetString(10), Json)) ?? [],
            StringComparer.Ordinal),
        ChunkCount = reader.GetInt32(11),
    });

    private static StoredChunk ReadChunk(NpgsqlDataReader reader) => PostgreSqlFailures.Stored(reader, static reader => new StoredChunk
    {
        Id = reader.GetInt64(0),
        DocumentId = reader.GetInt64(1),
        Ordinal = reader.GetInt32(2),
        Text = reader.GetText(3)!,
        SearchText = reader.GetText(4),
        TextHash = reader.GetText(5)!,
        Lines = reader.IsDBNull(6) || reader.IsDBNull(7) ? null : new LineRange(reader.GetInt32(6), reader.GetInt32(7)),
        HeadingPath = ReadHeadings(reader, 8),
        Page = reader.IsDBNull(9) ? null : reader.GetInt32(9),
    });

    // JSON escapes the characters PostgreSQL refuses, so these columns are not encoded again.
    private static string[]? ReadHeadings(NpgsqlDataReader reader, int column) =>
        reader.IsDBNull(column)
            ? null
            : PostgreSqlFailures.Stored(reader.GetString(column), static json => JsonSerializer.Deserialize<string[]>(json, Json));

    /// <summary>Writes documents and their chunks in one write transaction.</summary>
    private sealed class DocumentWriter(PostgreSqlIndexStore store, WriteTransaction write)
    {
        private readonly NpgsqlConnection _connection = write.Connection;

        // Chunks are sent in groups; a streamed document keeps at most one group in memory.
        private const int MaxGroupChunks = 100;
        private const int MaxGroupCharacters = 500_000;

        private readonly PostgreSqlSchema _t = store._t;
        private readonly Dictionary<(string, Guid), long> _runs = [];
        private readonly List<DocumentChunk> _group = [];
        private int _groupCharacters;

        /// <summary>
        /// Writes one document. Same content hash and analyzer fingerprint: only the document fields change, chunks and vectors stay.
        /// Otherwise the chunks are replaced and the old vectors removed. Returns the document id.
        /// </summary>
        public async Task<long> WriteAsync(IndexDocument document, CancellationToken cancellationToken)
        {
            var (id, keepChunks) = await PrepareAsync(document, forceReplace: false, cancellationToken);
            if (!keepChunks)
            {
                var language = TextLanguage.Find(document.Language, store._dictionaries);
                foreach (var chunk in document.Chunks)
                {
                    await AddAsync(document.CollectionId, id, language, chunk, cancellationToken);
                }
                await FlushAsync(document.CollectionId, id, language, cancellationToken);
            }
            await WriteFactsAsync(id, document, cancellationToken);
            return id;
        }

        /// <summary>Streams the chunks of one document into the transaction; returns a rejection reason or null.</summary>
        public async Task<EngineMessage?> WriteStreamedAsync(
            IndexDocument document, IAsyncEnumerable<DocumentChunk> chunks, CancellationToken cancellationToken)
        {
            var (id, _) = await PrepareAsync(document, forceReplace: true, cancellationToken);
            var language = TextLanguage.Find(document.Language, store._dictionaries);
            int? previous = null;
            var count = 0;
            await foreach (var chunk in chunks.WithCancellation(cancellationToken))
            {
                if (ValidateNextChunk(previous, chunk) is { } reason)
                {
                    return reason;
                }
                previous = chunk.Ordinal;
                count++;
                await AddAsync(document.CollectionId, id, language, chunk, cancellationToken);
            }
            cancellationToken.ThrowIfCancellationRequested();
            await FlushAsync(document.CollectionId, id, language, cancellationToken);
            await _connection.ExecuteAsync(
                $"UPDATE {_t.Documents} SET chunk_count = $1 WHERE id = $2", [count, id], cancellationToken);
            await WriteFactsAsync(id, document, cancellationToken);
            return null;
        }

        private async Task WriteFactsAsync(long documentId, IndexDocument document, CancellationToken cancellationToken)
        {
            foreach (var set in document.FactSets ?? [])
            {
                await write.Facts.ReplaceAsync(documentId, set, cancellationToken);
            }
        }

        private async Task<(long Id, bool KeepChunks)> PrepareAsync(
            IndexDocument document, bool forceReplace, CancellationToken cancellationToken)
        {
            var keyHash = Sql.KeyHash(document.Key);
            (long Id, string ContentHash, string? Fingerprint, string? Language)? existing = null;
            await using (var find = _connection.Command(
                $"SELECT id, content_hash, analyzer_fingerprint, language FROM {_t.Documents} " +
                "WHERE collection_id = $1 AND source_id = $2 AND key_hash = $3",
                document.CollectionId, document.SourceId, keyHash))
            {
                await using var reader = await find.ExecuteReaderAsync(cancellationToken);
                if (await reader.ReadAsync(cancellationToken))
                {
                    existing = (reader.GetInt64(0), reader.GetText(1)!, reader.GetText(2), reader.GetText(3));
                }
            }
            var run = await CurrentRunAsync(document.CollectionId, document.SourceId, cancellationToken);
            object[] fields =
            [
                document.Kind, Sql.Text(document.ChangeToken), Sql.Text(document.Title), Sql.Text(document.Language),
                document.Attributes is { Count: > 0 } attributes ? JsonSerializer.Serialize(attributes, Json) : Sql.Text(null), run,
            ];
            if (existing is not { } stored)
            {
                var newId = await _connection.ScalarAsync<long>(
                    $"INSERT INTO {_t.Documents}(kind, change_token, title, language, attributes, seen_run, content_hash, " +
                    "analyzer_fingerprint, chunk_count, collection_id, source_id, doc_key, key_hash) " +
                    "VALUES ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12, $13) RETURNING id",
                    [
                        .. fields, Sql.Encode(document.ContentHash), Sql.Text(document.AnalyzerFingerprint), document.Chunks.Count,
                        document.CollectionId, document.SourceId, document.Key, keyHash,
                    ],
                    cancellationToken);
                return (newId, false);
            }
            const string setFields =
                "kind = $1, change_token = $2, title = $3, language = $4, attributes = $5, seen_run = greatest(seen_run, $6)";
            var isUnchanged = stored.ContentHash == document.ContentHash && stored.Fingerprint == document.AnalyzerFingerprint;
            if (isUnchanged && !forceReplace)
            {
                // Identical content: the chunks and their vectors stay; the other fields may change.
                await _connection.ExecuteAsync(
                    $"UPDATE {_t.Documents} SET {setFields} WHERE id = $7", [.. fields, stored.Id], cancellationToken);
                var language = TextLanguage.Find(document.Language, store._dictionaries);
                if (language != TextLanguage.Find(stored.Language, store._dictionaries))
                {
                    await RewriteWordsAsync(stored.Id, language, cancellationToken);
                }
                return (stored.Id, true);
            }
            await _connection.ExecuteAsync(
                $"WITH doomed(id, collection_id) AS (SELECT $1::bigint, $2), {store.DeleteChunksOfDoomed()}" +
                $"{(isUnchanged ? "" : await write.Facts.DeleteOfDoomedAsync(cancellationToken))} SELECT",
                [stored.Id, document.CollectionId], cancellationToken);
            await _connection.ExecuteAsync(
                $"UPDATE {_t.Documents} SET {setFields}, content_hash = $7, analyzer_fingerprint = $8, chunk_count = $9 WHERE id = $10",
                [.. fields, Sql.Encode(document.ContentHash), Sql.Text(document.AnalyzerFingerprint), document.Chunks.Count, stored.Id],
                cancellationToken);
            return (stored.Id, false);
        }

        /// <summary>The number of the sweep run in progress for the source: documents written now carry it.</summary>
        private async Task<long> CurrentRunAsync(string collectionId, Guid sourceId, CancellationToken cancellationToken)
        {
            if (!_runs.TryGetValue((collectionId, sourceId), out var run))
            {
                run = await _connection.ScalarAsync<long>(
                    $"SELECT last_run FROM {_t.SweepRuns} WHERE collection_id = $1 AND source_id = $2", [collectionId, sourceId],
                    cancellationToken);
                _runs[(collectionId, sourceId)] = run;
            }
            return run;
        }

        private async Task AddAsync(
            string collectionId, long documentId, TextLanguage? language, DocumentChunk chunk, CancellationToken cancellationToken)
        {
            _group.Add(chunk);
            _groupCharacters += chunk.Text.Length + (chunk.SearchText?.Length ?? 0);
            if (_group.Count >= MaxGroupChunks || _groupCharacters >= MaxGroupCharacters)
            {
                await FlushAsync(collectionId, documentId, language, cancellationToken);
            }
        }

        private async Task FlushAsync(string collectionId, long documentId, TextLanguage? language, CancellationToken cancellationToken)
        {
            if (_group.Count == 0)
            {
                return;
            }
            var (counts, vectors) = await WordsAsync([.. _group.Select(c => c.SearchText ?? c.Text)], language, cancellationToken);
            // The ids follow the order of the rows. The counters change in the same statement as the chunks.
            await _connection.ExecuteAsync(
                $"WITH added AS (INSERT INTO {_t.Chunks}(document_id, ordinal, text, search_text, text_hash, line_start, line_end, " +
                "heading_path, page, word_count, words) " +
                "SELECT $1, ordinal, body, search_text, text_hash, line_start, line_end, heading_path, page, word_count, words::tsvector " +
                "FROM unnest($2, $3, $4, $5, $6, $7, $8, $9, $10, $11) WITH ORDINALITY " +
                "AS n(ordinal, body, search_text, text_hash, line_start, line_end, heading_path, page, word_count, words, no) " +
                "ORDER BY no) " +
                $"INSERT INTO {_t.Corpus} AS t (collection_id, chunks, words) VALUES ($14, $12, $13) " +
                "ON CONFLICT (collection_id) DO UPDATE SET chunks = t.chunks + excluded.chunks, words = t.words + excluded.words",
                [
                    documentId,
                    _group.Select(c => c.Ordinal).ToArray(),
                    _group.Select(c => Sql.Encode(c.Text)).ToArray(),
                    _group.Select(c => c.SearchText is null ? null : Sql.Encode(c.SearchText)).ToArray(),
                    _group.Select(c => Sql.Encode(c.TextHash)).ToArray(),
                    _group.Select(c => c.Lines?.Start).ToArray(),
                    _group.Select(c => c.Lines?.End).ToArray(),
                    _group.Select(c => c.HeadingPath is { } path ? JsonSerializer.Serialize(path, Json) : null).ToArray(),
                    _group.Select(c => c.Page).ToArray(),
                    counts,
                    vectors,
                    (long)_group.Count,
                    counts.Sum(count => (long)count),
                    collectionId,
                ],
                cancellationToken);
            _group.Clear();
            _groupCharacters = 0;
        }

        /// <summary>The language of a document changed and its text did not: only the stems in the keyword index are written again.</summary>
        private async Task RewriteWordsAsync(long documentId, TextLanguage? language, CancellationToken cancellationToken)
        {
            long after = 0;
            while (true)
            {
                await using var page = _connection.Command(
                    $"SELECT id, coalesce(search_text, text) FROM {_t.Chunks} WHERE document_id = $1 AND id > $2 ORDER BY id LIMIT $3",
                    documentId, after, MaxGroupChunks);
                var chunks = await ReadListAsync(page, static reader => (Id: reader.GetInt64(0), Text: reader.GetText(1)!), cancellationToken);
                if (chunks.Count == 0)
                {
                    return;
                }
                var (_, vectors) = await WordsAsync([.. chunks.Select(c => c.Text)], language, cancellationToken);
                await _connection.ExecuteAsync(
                    $"UPDATE {_t.Chunks} c SET words = n.words::tsvector FROM unnest($1, $2) AS n(id, words) WHERE c.id = n.id",
                    [chunks.Select(c => c.Id).ToArray(), vectors], cancellationToken);
                after = chunks[^1].Id;
            }
        }

        /// <summary>The number of words and the tsvector literal of every text.</summary>
        private async Task<(int[] Counts, string[] Vectors)> WordsAsync(
            string[] texts, TextLanguage? language, CancellationToken cancellationToken)
        {
            var words = Array.ConvertAll(texts, FullText.Words);
            var stems = language is null
                ? new Dictionary<string, string>()
                : await language.StemsAsync(_connection, words.SelectMany(list => list), cancellationToken);
            return (Array.ConvertAll(words, list => list.Count), Array.ConvertAll(words, list => FullText.Vector(list, stems)));
        }
    }
}
