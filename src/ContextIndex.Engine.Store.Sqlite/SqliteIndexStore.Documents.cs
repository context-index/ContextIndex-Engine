// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Globalization;
using System.Text;
using System.Text.Json;
using Dapper;
using Microsoft.Data.Sqlite;

namespace ContextIndex.Engine.Store.Sqlite;

public sealed partial class SqliteIndexStore
{
    private const string DocumentColumns =
        "d.id, d.collection_id, d.source_id, d.doc_key, d.kind, d.content_hash, d.change_token, d.title, d.language, " +
        "d.analyzer_fingerprint, d.attributes, d.chunk_count";

    private const string ChunkColumns =
        "c.id, c.document_id, c.ordinal, c.text, c.search_text, c.text_hash, c.line_start, c.line_end, c.heading_path, c.page";

    // ---------------------------------------------------------------- write

    /// <inheritdoc/>
    protected override async ValueTask<IReadOnlyList<DocumentState>> GetDocumentStatesCoreAsync(
        string collectionId, Guid sourceId, CancellationToken cancellationToken)
    {
        await using var lease = await OpenReadAsync(cancellationToken);
        var connection = lease.Connection;
        await using var command = Command(connection,
            "SELECT source_id, doc_key, change_token, content_hash, analyzer_fingerprint FROM documents " +
            "WHERE collection_id = @c AND source_id = @s ORDER BY id;");
        command.Parameters.AddWithValue("@c", collectionId);
        command.Parameters.AddWithValue("@s", SourceText(sourceId));
        var states = new List<DocumentState>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            states.Add(SqliteFailures.Stored(reader, static reader => new DocumentState(
                ParseSource(reader.GetString(0)),
                reader.GetString(1),
                reader.IsDBNull(2) ? null : reader.GetString(2),
                reader.GetString(3),
                reader.IsDBNull(4) ? null : reader.GetString(4))));
        }
        return states;
    }

    /// <inheritdoc/>
    protected override async ValueTask UpsertDocumentsCoreAsync(
        IReadOnlyList<IndexDocument> documents, CancellationToken cancellationToken)
    {
        var (connection, transaction, facts) = await BeginWriteAsync(cancellationToken);
        await using (connection)
        await using (transaction)
        await using (facts)
        {
            await PrepareFactsAsync(facts, documents, cancellationToken);
            var writer = new DocumentWriter(connection, transaction, facts, HasKeywordsInFile);
            await using (writer)
            {
                foreach (var document in documents)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    await writer.WriteAsync(document, document.Chunks, cancellationToken);
                }
            }
            foreach (var collectionId in documents.Select(d => d.CollectionId).Distinct(StringComparer.Ordinal))
            {
                await facts.BumpGenerationAsync(collectionId);
            }
            await facts.CommitAsync(cancellationToken);
        }
    }

    /// <inheritdoc/>
    protected override async ValueTask<UpsertResult> UpsertStreamedDocumentCoreAsync(
        IndexDocument document, IAsyncEnumerable<DocumentChunk> chunks, CancellationToken cancellationToken)
    {
        // Native: chunks are written as they arrive inside one transaction (memory bounded by one chunk); the document becomes
        // visible at commit, or not at all when the stream fails, is cancelled or has invalid ordinals.
        var (connection, transaction, facts) = await BeginWriteAsync(cancellationToken);
        await using (connection)
        await using (transaction)
        await using (facts)
        {
            await PrepareFactsAsync(facts, [document], cancellationToken);
            var writer = new DocumentWriter(connection, transaction, facts, HasKeywordsInFile);
            await using (writer)
            {
                var reason = await writer.WriteStreamedAsync(document, chunks, cancellationToken);
                if (reason is not null)
                {
                    await transaction.RollbackAsync(CancellationToken.None);
                    return new UpsertResult(0, [new DocumentRejection(document.CollectionId, document.SourceId, document.Key, reason)]);
                }
            }
            await facts.BumpGenerationAsync(document.CollectionId);
            await facts.CommitAsync(cancellationToken);
            return new UpsertResult(1, []);
        }
    }

    /// <summary>Before documents are written: discards facts that do not fit any more, and creates the tables when there are new ones.</summary>
    private static async Task PrepareFactsAsync(
        FactWriter facts, IReadOnlyList<IndexDocument> documents, CancellationToken cancellationToken)
    {
        if (documents.Any(document => document.FactSets is { Count: > 0 }))
        {
            await facts.RequireAsync(cancellationToken);
        }
        foreach (var collectionId in documents.Select(d => d.CollectionId).Distinct(StringComparer.Ordinal))
        {
            await facts.SynchronizeAsync(collectionId);
        }
    }

    /// <inheritdoc/>
    protected override async ValueTask<int> UpdateRevisionsCoreAsync(
        string collectionId, IReadOnlyList<RevisionUpdate> updates, CancellationToken cancellationToken)
    {
        var (connection, transaction, facts) = await BeginWriteAsync(cancellationToken);
        await using (connection)
        await using (transaction)
        await using (facts)
        {
            await using var command = Command(connection,
                "UPDATE documents SET change_token = @t WHERE collection_id = @c AND source_id = @s AND doc_key = @k;", transaction);
            command.Parameters.AddWithValue("@c", collectionId);
            var source = command.Parameters.Add("@s", SqliteType.Text);
            var key = command.Parameters.Add("@k", SqliteType.Text);
            var token = command.Parameters.Add("@t", SqliteType.Text);
            var updated = 0;
            foreach (var update in updates)
            {
                cancellationToken.ThrowIfCancellationRequested();
                source.Value = SourceText(update.SourceId);
                key.Value = update.Key;
                token.Value = (object?)update.ChangeToken ?? DBNull.Value;
                updated += await command.ExecuteNonQueryAsync(cancellationToken);
            }
            await facts.BumpGenerationAsync(collectionId);
            await facts.CommitAsync(cancellationToken);
            return updated;
        }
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
        await using var lease = await OpenReadAsync(cancellationToken);
        var connection = lease.Connection;
        await using var command = Command(connection,
            $"SELECT {DocumentColumns} FROM documents d WHERE d.id IN (SELECT value FROM json_each(@ids));");
        command.Parameters.AddWithValue("@ids", JsonSerializer.Serialize(documentIds, Json));
        var byId = new Dictionary<long, StoredDocument>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var document = ReadDocument(reader);
            byId[document.Id] = document;
        }
        return [.. documentIds.Where(byId.ContainsKey).Select(id => byId[id])];
    }

    /// <inheritdoc/>
    protected override async ValueTask<StoredDocument?> FindDocumentCoreAsync(
        string collectionId, Guid sourceId, string key, CancellationToken cancellationToken)
    {
        await using var lease = await OpenReadAsync(cancellationToken);
        var connection = lease.Connection;
        await using var command = Command(connection,
            $"SELECT {DocumentColumns} FROM documents d WHERE d.collection_id = @c AND d.source_id = @s AND d.doc_key = @k;");
        command.Parameters.AddWithValue("@c", collectionId);
        command.Parameters.AddWithValue("@s", SourceText(sourceId));
        command.Parameters.AddWithValue("@k", key);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadDocument(reader) : null;
    }

    /// <inheritdoc/>
    protected override async ValueTask<DocumentPage> ListDocumentsCoreAsync(
        DocumentListQuery query, CancellationToken cancellationToken)
    {
        await using var lease = await OpenReadAsync(cancellationToken);
        var connection = lease.Connection;
        await using var command = Command(connection, string.Empty);
        var sql = new StringBuilder($"SELECT {DocumentColumns} FROM documents d WHERE d.collection_id = @c AND d.id > @after");
        command.Parameters.AddWithValue("@c", query.CollectionId);
        command.Parameters.AddWithValue("@after", query.AfterId ?? 0);
        if (query.SourceId is { } sourceId)
        {
            sql.Append(" AND d.source_id = @s");
            command.Parameters.AddWithValue("@s", SourceText(sourceId));
        }
        if (query.Kind is not null)
        {
            sql.Append(" AND d.kind = @kind");
            command.Parameters.AddWithValue("@kind", query.Kind);
        }
        if (query.Language is not null)
        {
            sql.Append(" AND d.language = @language");
            command.Parameters.AddWithValue("@language", query.Language);
        }
        sql.Append(" ORDER BY d.id LIMIT @limit;");
        command.Parameters.AddWithValue("@limit", query.Limit + 1);
        command.CommandText = sql.ToString();
        var items = new List<StoredDocument>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            items.Add(ReadDocument(reader));
        }
        if (items.Count > query.Limit)
        {
            items.RemoveAt(items.Count - 1);
            return new DocumentPage(items, items[^1].Id);
        }
        return new DocumentPage(items, null);
    }

    /// <inheritdoc/>
    protected override async ValueTask<IReadOnlyList<StoredChunk>> GetChunksCoreAsync(
        IReadOnlyList<long> chunkIds, CancellationToken cancellationToken)
    {
        if (chunkIds.Count == 0)
        {
            return [];
        }
        await using var lease = await OpenReadAsync(cancellationToken);
        var connection = lease.Connection;
        await using var command = Command(connection,
            $"SELECT {ChunkColumns} FROM chunks c WHERE c.id IN (SELECT value FROM json_each(@ids));");
        command.Parameters.AddWithValue("@ids", JsonSerializer.Serialize(chunkIds, Json));
        var byId = new Dictionary<long, StoredChunk>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var chunk = ReadChunk(reader);
            byId[chunk.Id] = chunk;
        }
        return [.. chunkIds.Where(byId.ContainsKey).Select(id => byId[id])];
    }

    /// <inheritdoc/>
    protected override async ValueTask<IReadOnlyList<StoredChunk>> GetDocumentChunkPageCoreAsync(
        long documentId, int fromOrdinal, int count, CancellationToken cancellationToken)
    {
        await using var lease = await OpenReadAsync(cancellationToken);
        var connection = lease.Connection;
        await using var command = Command(connection,
            $"SELECT {ChunkColumns} FROM chunks c WHERE c.document_id = @d AND c.ordinal >= @from ORDER BY c.ordinal LIMIT @n;");
        command.Parameters.AddWithValue("@d", documentId);
        command.Parameters.AddWithValue("@from", fromOrdinal);
        command.Parameters.AddWithValue("@n", count);
        var chunks = new List<StoredChunk>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            chunks.Add(ReadChunk(reader));
        }
        return chunks;
    }

    /// <inheritdoc/>
    protected override async ValueTask<IReadOnlyList<DocumentSection>> GetSectionsCoreAsync(
        long documentId, CancellationToken cancellationToken)
    {
        await using var lease = await OpenReadAsync(cancellationToken);
        var connection = lease.Connection;
        await using var command = Command(connection,
            "SELECT ordinal, heading_path, line_start, line_end FROM chunks WHERE document_id = @d ORDER BY ordinal;");
        command.Parameters.AddWithValue("@d", documentId);
        var chunks = new List<(int Ordinal, IReadOnlyList<string>? HeadingPath, LineRange? Lines)>();
        // Neighbouring passages mostly share their headings: each distinct text is read once.
        var paths = new Dictionary<string, string[]>(StringComparer.Ordinal);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            chunks.Add(SqliteFailures.Stored(reader, reader =>
            {
                string[]? path = null;
                if (!reader.IsDBNull(1))
                {
                    var json = reader.GetString(1);
                    if (!paths.TryGetValue(json, out path))
                    {
                        path = JsonSerializer.Deserialize<string[]>(json, Json) ?? [];
                        paths[json] = path;
                    }
                }
                LineRange? lines = reader.IsDBNull(2) || reader.IsDBNull(3) ? null : new LineRange(reader.GetInt32(2), reader.GetInt32(3));
                return (reader.GetInt32(0), (IReadOnlyList<string>?)path, lines);
            }));
        }
        return CollectSections(chunks);
    }

    /// <inheritdoc/>
    protected override async ValueTask<string?> GetDocumentContentCoreAsync(long documentId, CancellationToken cancellationToken)
    {
        await using var lease = await OpenReadAsync(cancellationToken);
        var connection = lease.Connection;
        var exists = await connection.ExecuteScalarAsync<long>(new CommandDefinition(
            "SELECT COUNT(*) FROM documents WHERE id = @documentId;", new { documentId }, cancellationToken: cancellationToken));
        if (exists == 0)
        {
            return null;
        }
        var texts = await SqliteFailures.StoredAsync(connection.QueryAsync<string>(new CommandDefinition(
            "SELECT text FROM chunks WHERE document_id = @documentId ORDER BY ordinal;", new { documentId },
            cancellationToken: cancellationToken)));
        return string.Join('\n', texts);
    }

    /// <inheritdoc/>
    protected override async ValueTask<IReadOnlyList<long>> FindDocumentIdsCoreAsync(
        string collectionId, string keyPrefix, CancellationToken cancellationToken)
    {
        await using var lease = await OpenReadAsync(cancellationToken);
        await using var command = Command(lease.Connection,
            "SELECT id FROM documents WHERE collection_id = @collection AND substr(doc_key, 1, length(@keyPrefix)) = @keyPrefix ORDER BY id;");
        command.Parameters.AddWithValue("@collection", collectionId);
        command.Parameters.AddWithValue("@keyPrefix", keyPrefix);
        var ids = new List<long>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            ids.Add(reader.GetInt64(0));
        }
        return ids;
    }

    // ---------------------------------------------------------------- keyword search

    /// <inheritdoc/>
    protected override async ValueTask<IReadOnlyList<KeywordHit>> KeywordSearchCoreAsync(
        KeywordQuery query, CancellationToken cancellationToken)
    {
        IReadOnlyList<string> phrases = [.. BuildPhrases(query.Terms, prefix: false), .. BuildPhrases(query.PrefixTerms, prefix: true)];
        if (phrases.Count == 0)
        {
            return [];
        }
        await using var lease = await OpenReadAsync(cancellationToken);
        var connection = lease.Connection;
        if (!HasKeywordsInFile)
        {
            return await SearchKeywordsInMemoryAsync(lease, query, phrases, cancellationToken);
        }
        if (query.LeaveOutCommonTerms)
        {
            phrases = await WithoutCommonAsync(connection, phrases, cancellationToken);
        }
        await using var command = Command(connection, string.Empty);
        command.Parameters.AddWithValue("@q", string.Join(" OR ", phrases));
        command.Parameters.AddWithValue("@n", query.Limit);
        var sql = new StringBuilder(
            "SELECT c.id, c.document_id, d.source_id, d.doc_key, d.kind, bm25(chunks_fts) AS score " +
            "FROM chunks_fts JOIN chunks c ON c.id = chunks_fts.rowid JOIN documents d ON d.id = c.document_id " +
            "WHERE chunks_fts MATCH @q");
        sql.Append(" AND d.collection_id IN ").Append(AddList(command, "c", query.Filter.CollectionIds, v => v));
        if (query.Filter.SourceIds is { } sources)
        {
            sql.Append(" AND d.source_id IN ").Append(AddList(command, "s", sources, v => SourceText(v)));
        }
        if (query.Filter.Kinds is { } kinds)
        {
            sql.Append(" AND d.kind IN ").Append(AddList(command, "k", kinds, v => v));
        }
        if (query.Filter.KeyPrefix is { } keyPrefix)
        {
            // Not LIKE or GLOB: the prefix is text, not a pattern, and it is case-sensitive.
            sql.Append(" AND substr(d.doc_key, 1, length(@keyPrefix)) = @keyPrefix");
            command.Parameters.AddWithValue("@keyPrefix", keyPrefix);
        }
        if (query.Filter.Languages is { } languages)
        {
            sql.Append(" AND d.language IN ").Append(AddList(command, "l", languages, v => v));
        }
        sql.Append(" ORDER BY score, c.id LIMIT @n;");
        command.CommandText = sql.ToString();
        var hits = new List<KeywordHit>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            hits.Add(SqliteFailures.Stored(reader, static reader => new KeywordHit(
                reader.GetInt64(0), reader.GetInt64(1), ParseSource(reader.GetString(2)), reader.GetString(3), reader.GetString(4),
                -reader.GetDouble(5))));
        }
        return hits;
    }

    /// <summary>
    /// The words of one term that are searched. FTS5 holds the positions of every word of a phrase in memory at the same time, so a phrase of
    /// many frequent words could take gigabytes. The engine itself sends single words.
    /// </summary>
    private const int MaxWordsPerTerm = 64;

    /// <summary>The phrases that are not common (<see cref="KeywordQuery.LeaveOutCommonTerms"/>), or all when every one is.</summary>
    private static async Task<IReadOnlyList<string>> WithoutCommonAsync(
        SqliteConnection connection, IReadOnlyList<string> phrases, CancellationToken cancellationToken)
    {
        await using var count = Command(connection, "SELECT count(*) FROM chunks;");
        var limit = KeywordQuery.CommonTermLimit((long)(await count.ExecuteScalarAsync(cancellationToken))!);
        // Counts no further than needed: a common word is in most passages.
        count.CommandText = "SELECT count(*) FROM (SELECT 1 FROM chunks_fts WHERE chunks_fts MATCH @q LIMIT @n);";
        var phrase = count.Parameters.Add("@q", SqliteType.Text);
        count.Parameters.AddWithValue("@n", limit + 1);
        var rare = new List<string>();
        foreach (var candidate in phrases)
        {
            phrase.Value = candidate;
            if ((long)(await count.ExecuteScalarAsync(cancellationToken))! <= limit)
            {
                rare.Add(candidate);
            }
        }
        return rare.Count == 0 ? phrases : rare;
    }

    /// <summary>
    /// The terms of an FTS5 query: every term with a word as a quoted phrase. With <paramref name="prefix"/> a star after the closing
    /// quotation mark makes its last word a beginning; everything inside the quotation marks is text, also a star.
    /// </summary>
    internal static IEnumerable<string> BuildPhrases(IReadOnlyList<string> terms, bool prefix) =>
        terms
            .Where(term => !string.IsNullOrWhiteSpace(term))
            .Select(term => (Text: FirstWords(term), Length: term.Length))
            // FTS5 would end the query at a NUL character; it separates words like a space.
            .Select(term => (Text: term.Text.Replace('\0', ' '), IsCut: term.Text.Length < term.Length))
            .Where(term => term.Text.EnumerateRunes().Any(rune => IsWordCharacter(Rune.GetUnicodeCategory(rune))))
            // The last word left of a longer term is a whole word: only the last word of the term is a beginning.
            .Select(term => "\"" + term.Text.Replace("\"", "\"\"", StringComparison.Ordinal) + (prefix && !term.IsCut ? "\"*" : "\""))
            .Distinct(StringComparer.Ordinal);

    /// <summary>The beginning of a term up to <see cref="MaxWordsPerTerm"/>; a word is never cut.</summary>
    private static string FirstWords(string term)
    {
        var words = 0;
        var inWord = false;
        for (var i = 0; i < term.Length; i += char.IsSurrogatePair(term, i) ? 2 : 1)
        {
            var isWord = IsWordCharacter(CharUnicodeInfo.GetUnicodeCategory(term, i));
            if (isWord && !inWord && ++words > MaxWordsPerTerm)
            {
                return term[..i];
            }
            inWord = isWord;
        }
        return term;
    }

    /// <summary>The categories in the tokenizer of <c>chunks_fts</c>: letters, numbers, marks and private use.</summary>
    private static bool IsWordCharacter(UnicodeCategory category) => category
        is <= UnicodeCategory.OtherNumber or UnicodeCategory.PrivateUse;

    // ---------------------------------------------------------------- deletion

    /// <inheritdoc/>
    protected override async ValueTask<int> DeleteDocumentsCoreAsync(
        string collectionId, Guid sourceId, IReadOnlyCollection<string> keys, CancellationToken cancellationToken)
    {
        var (connection, transaction, facts) = await BeginWriteAsync(cancellationToken);
        await using (connection)
        await using (transaction)
        await using (facts)
        {
            await FillKeyTableAsync(connection, transaction, keys, cancellationToken);
            var deleted = await DeleteDocumentsWhereAsync(connection, transaction, facts,
                "collection_id = @c AND source_id = @s AND doc_key IN (SELECT k FROM temp.work_keys)",
                new { c = collectionId, s = SourceText(sourceId) });
            await facts.BumpGenerationAsync(collectionId);
            await facts.CommitAsync(cancellationToken);
            return deleted;
        }
    }

    /// <inheritdoc/>
    protected override async ValueTask<int> DeleteSourceCoreAsync(
        string collectionId, Guid sourceId, CancellationToken cancellationToken)
    {
        var (connection, transaction, facts) = await BeginWriteAsync(cancellationToken);
        await using (connection)
        await using (transaction)
        await using (facts)
        {
            var parameters = new { c = collectionId, s = SourceText(sourceId) };
            var deleted = await DeleteDocumentsWhereAsync(connection, transaction, facts, "collection_id = @c AND source_id = @s", parameters);
            await connection.ExecuteAsync(
                "DELETE FROM sweep_runs WHERE collection_id = @c AND source_id = @s;", parameters, transaction);
            await facts.BumpGenerationAsync(collectionId);
            await facts.CommitAsync(cancellationToken);
            return deleted;
        }
    }

    /// <inheritdoc/>
    protected override async ValueTask DeleteCollectionCoreAsync(string collectionId, CancellationToken cancellationToken)
    {
        var (connection, transaction, facts) = await BeginWriteAsync(cancellationToken);
        await using (connection)
        await using (transaction)
        await using (facts)
        {
            var parameters = new { c = collectionId };
            await DeleteDocumentsWhereAsync(connection, transaction, facts, "collection_id = @c", parameters);
            await connection.ExecuteAsync("DELETE FROM sweep_runs WHERE collection_id = @c;", parameters, transaction);
            await connection.ExecuteAsync("DELETE FROM graph_nodes WHERE collection_id = @c;", parameters, transaction);
            await connection.ExecuteAsync("DELETE FROM graph_edges WHERE collection_id = @c;", parameters, transaction);
            // The generation counter stays (it must never go back) and is raised.
            await facts.BumpGenerationAsync(collectionId);
            await facts.CommitAsync(cancellationToken);
        }
        DropVectorIndexes(collectionId);
    }

    // ---------------------------------------------------------------- row readers

    private static StoredDocument ReadDocument(SqliteDataReader reader) => SqliteFailures.Stored(reader, static reader => new StoredDocument
    {
        Id = reader.GetInt64(0),
        CollectionId = reader.GetString(1),
        SourceId = ParseSource(reader.GetString(2)),
        Key = reader.GetString(3),
        Kind = reader.GetString(4),
        ContentHash = reader.GetString(5),
        ChangeToken = reader.IsDBNull(6) ? null : reader.GetString(6),
        Title = reader.IsDBNull(7) ? null : reader.GetString(7),
        Language = reader.IsDBNull(8) ? null : reader.GetString(8),
        AnalyzerFingerprint = reader.IsDBNull(9) ? null : reader.GetString(9),
        Attributes = reader.IsDBNull(10)
            ? new Dictionary<string, string>(StringComparer.Ordinal)
            : new Dictionary<string, string>(
                JsonSerializer.Deserialize<Dictionary<string, string>>(reader.GetString(10), Json) ?? [], StringComparer.Ordinal),
        ChunkCount = reader.GetInt32(11),
    });

    private static StoredChunk ReadChunk(SqliteDataReader reader) => SqliteFailures.Stored(reader, static reader => new StoredChunk
    {
        Id = reader.GetInt64(0),
        DocumentId = reader.GetInt64(1),
        Ordinal = reader.GetInt32(2),
        Text = reader.GetString(3),
        SearchText = reader.IsDBNull(4) ? null : reader.GetString(4),
        TextHash = reader.GetString(5),
        Lines = reader.IsDBNull(6) || reader.IsDBNull(7) ? null : new LineRange(reader.GetInt32(6), reader.GetInt32(7)),
        HeadingPath = reader.IsDBNull(8) ? null : JsonSerializer.Deserialize<string[]>(reader.GetString(8), Json),
        Page = reader.IsDBNull(9) ? null : reader.GetInt32(9),
    });

    /// <summary>Writes documents and their chunks on one write transaction with prepared commands.</summary>
    /// <summary>One row of <c>embeddings</c> carried forward from a chunk of the old text to its match in the new one.</summary>
    private sealed record CarriedVector(string Model, int Dimensions, byte[] Vector);

    private sealed class DocumentWriter : IAsyncDisposable
    {
        private readonly SqliteConnection _connection;
        private readonly SqliteTransaction _transaction;
        private readonly FactWriter _facts;
        private readonly SqliteCommand _find;
        private readonly SqliteCommand _insertChunk;
        // Null when the keyword index is in memory.
        private readonly SqliteCommand? _insertFts;
        private readonly Dictionary<(string, string), long> _runs = [];

        public DocumentWriter(SqliteConnection connection, SqliteTransaction transaction, FactWriter facts, bool hasKeywordsInFile)
        {
            _connection = connection;
            _transaction = transaction;
            _facts = facts;
            _find = Command(connection,
                "SELECT id, content_hash, analyzer_fingerprint FROM documents " +
                "WHERE collection_id = @c AND source_id = @s AND doc_key = @k;", transaction);
            _find.Parameters.Add("@c", SqliteType.Text);
            _find.Parameters.Add("@s", SqliteType.Text);
            _find.Parameters.Add("@k", SqliteType.Text);
            _insertChunk = Command(connection,
                "INSERT INTO chunks(document_id, ordinal, text, search_text, text_hash, line_start, line_end, heading_path, page) " +
                "VALUES(@d, @o, @t, @st, @h, @ls, @le, @hp, @p); SELECT last_insert_rowid();", transaction);
            foreach (var name in new[] { "@d", "@o", "@t", "@st", "@h", "@ls", "@le", "@hp", "@p" })
            {
                _insertChunk.Parameters.Add(new SqliteParameter { ParameterName = name });
            }
            if (!hasKeywordsInFile)
            {
                return;
            }
            _insertFts = Command(connection, "INSERT INTO chunks_fts(rowid, search_text) VALUES(@id, @st);", transaction);
            _insertFts.Parameters.Add("@id", SqliteType.Integer);
            _insertFts.Parameters.Add("@st", SqliteType.Text);
        }

        /// <summary>
        /// Writes one document. Same content hash and analyzer fingerprint: only the document fields change, chunks and vectors stay.
        /// Same content hash with another fingerprint (a chunker or analyzer version bump that read the same text): a chunk whose own text
        /// is still exactly one an old chunk had keeps that chunk's vectors; only a chunk with new text is left to be embedded again.
        /// Otherwise every chunk is new and none of the old vectors carries over. Returns the document id.
        /// </summary>
        public async Task<long> WriteAsync(IndexDocument document, IReadOnlyList<DocumentChunk> chunks, CancellationToken cancellationToken)
        {
            var (id, keepChunks, carryable) = await PrepareAsync(document, chunks.Count, cancellationToken);
            if (!keepChunks)
            {
                foreach (var chunk in chunks)
                {
                    List<CarriedVector>? carried = null;
                    if (carryable is not null && carryable.TryGetValue(chunk.TextHash, out var available))
                    {
                        available.TryDequeue(out carried);
                    }
                    await InsertChunkAsync(id, chunk, carried, cancellationToken);
                }
            }
            await WriteFactsAsync(id, document, cancellationToken);
            return id;
        }

        /// <summary>Streams the chunks of one document into the transaction; returns a rejection reason or null.</summary>
        public async Task<EngineMessage?> WriteStreamedAsync(
            IndexDocument document, IAsyncEnumerable<DocumentChunk> chunks, CancellationToken cancellationToken)
        {
            var (id, _, _) = await PrepareAsync(document, chunkCount: 0, cancellationToken, forceReplace: true);
            int? previous = null;
            var count = 0;
            await foreach (var chunk in chunks.WithCancellation(cancellationToken))
            {
                if (ValidateNextChunk(previous, chunk) is { } reason)
                {
                    return reason;
                }
                previous = chunk.Ordinal;
                await InsertChunkAsync(id, chunk, carried: null, cancellationToken);
                count++;
            }
            cancellationToken.ThrowIfCancellationRequested();
            await _connection.ExecuteAsync(
                "UPDATE documents SET chunk_count = @count WHERE id = @id;", new { count, id }, _transaction);
            await WriteFactsAsync(id, document, cancellationToken);
            return null;
        }

        public async ValueTask DisposeAsync()
        {
            await _find.DisposeAsync();
            await _insertChunk.DisposeAsync();
            if (_insertFts is not null)
            {
                await _insertFts.DisposeAsync();
            }
        }

        private async Task WriteFactsAsync(long documentId, IndexDocument document, CancellationToken cancellationToken)
        {
            foreach (var set in document.FactSets ?? [])
            {
                await _facts.ReplaceAsync(documentId, set, cancellationToken);
            }
        }

        private async Task<(long Id, bool KeepChunks, Dictionary<string, Queue<List<CarriedVector>>>? Carryable)> PrepareAsync(
            IndexDocument document, int chunkCount, CancellationToken cancellationToken, bool forceReplace = false)
        {
            var source = SourceText(document.SourceId);
            _find.Parameters["@c"].Value = document.CollectionId;
            _find.Parameters["@s"].Value = source;
            _find.Parameters["@k"].Value = document.Key;
            long? existingId = null;
            var sameContent = false;
            var sameText = false;
            await using (var reader = await _find.ExecuteReaderAsync(cancellationToken))
            {
                if (await reader.ReadAsync(cancellationToken))
                {
                    var (storedId, storedHash, storedFingerprint) = SqliteFailures.Stored(
                        reader, static reader => (reader.GetInt64(0), reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2)));
                    existingId = storedId;
                    sameText = string.Equals(storedHash, document.ContentHash, StringComparison.Ordinal);
                    sameContent = sameText && string.Equals(storedFingerprint, document.AnalyzerFingerprint, StringComparison.Ordinal);
                }
            }
            var run = await CurrentRunAsync(document.CollectionId, source);
            var fields = new
            {
                c = document.CollectionId,
                s = source,
                k = document.Key,
                kind = document.Kind,
                hash = document.ContentHash,
                token = document.ChangeToken,
                title = document.Title,
                language = document.Language,
                fingerprint = document.AnalyzerFingerprint,
                attributes = document.Attributes is { Count: > 0 } attributes ? JsonSerializer.Serialize(attributes, Json) : null,
                count = chunkCount,
                run,
                id = existingId ?? 0,
            };
            if (existingId is { } id)
            {
                if (!sameContent)
                {
                    await _facts.DeleteDocumentAsync(id);
                }
                if (sameContent && !forceReplace)
                {
                    // Identical content: the chunks and their vectors stay; the other fields may change.
                    await _connection.ExecuteAsync(
                        "UPDATE documents SET kind = @kind, change_token = @token, title = @title, language = @language, " +
                        "attributes = @attributes, seen_run = MAX(seen_run, @run) WHERE id = @id;", fields, _transaction);
                    return (id, true, null);
                }
                // Same document text, only the chunker or analyzer version changed: a chunk with text an old chunk also had keeps that
                // chunk's vectors (of every model), read into memory here because the old chunk and its embeddings are gone once the
                // deletes below run. Matched one by one, oldest first, so text that repeats in the document does not share one vector.
                Dictionary<string, Queue<List<CarriedVector>>>? carryable = null;
                if (sameText && !forceReplace)
                {
                    carryable = new Dictionary<string, Queue<List<CarriedVector>>>(StringComparer.Ordinal);
                    await using var old = Command(
                        _connection, "SELECT c.id, c.text_hash, e.model, e.dimensions, e.vector FROM chunks c " +
                        "LEFT JOIN embeddings e ON e.chunk_id = c.id WHERE c.document_id = @id ORDER BY c.id;", _transaction);
                    old.Parameters.AddWithValue("@id", id);
                    await using var reader = await old.ExecuteReaderAsync(cancellationToken);
                    long? chunkId = null;
                    List<CarriedVector> bundle = [];
                    string textHash = "";
                    while (await reader.ReadAsync(cancellationToken))
                    {
                        if (reader.GetInt64(0) != chunkId)
                        {
                            Keep();
                            chunkId = reader.GetInt64(0);
                            textHash = reader.GetString(1);
                            bundle = [];
                        }
                        if (!reader.IsDBNull(2))
                        {
                            bundle.Add(new CarriedVector(reader.GetString(2), reader.GetInt32(3), (byte[])reader[4]));
                        }
                    }
                    Keep();

                    void Keep()
                    {
                        if (chunkId is not null)
                        {
                            (carryable.TryGetValue(textHash, out var bundles) ? bundles : carryable[textHash] = []).Enqueue(bundle);
                        }
                    }
                }
                const string oldChunks = "SELECT id FROM chunks WHERE document_id = @id";
                await _connection.ExecuteAsync($"DELETE FROM embeddings WHERE chunk_id IN ({oldChunks});", fields, _transaction);
                if (_insertFts is not null)
                {
                    await _connection.ExecuteAsync($"DELETE FROM chunks_fts WHERE rowid IN ({oldChunks});", fields, _transaction);
                }
                await _connection.ExecuteAsync("DELETE FROM chunks WHERE document_id = @id;", fields, _transaction);
                await _connection.ExecuteAsync(
                    "UPDATE documents SET kind = @kind, content_hash = @hash, change_token = @token, title = @title, " +
                    "language = @language, analyzer_fingerprint = @fingerprint, attributes = @attributes, chunk_count = @count, " +
                    "seen_run = MAX(seen_run, @run) WHERE id = @id;", fields, _transaction);
                return (id, false, carryable);
            }
            var newId = await _connection.ExecuteScalarAsync<long>(
                "INSERT INTO documents(collection_id, source_id, doc_key, kind, content_hash, change_token, title, language, " +
                "analyzer_fingerprint, attributes, chunk_count, seen_run) " +
                "VALUES(@c, @s, @k, @kind, @hash, @token, @title, @language, @fingerprint, @attributes, @count, @run); " +
                "SELECT last_insert_rowid();", fields, _transaction);
            // SQLite can give the id of a deleted document again. An engine that does not know facts left those of the old one behind.
            await _facts.DeleteDocumentAsync(newId);
            return (newId, false, null);
        }

        private async Task<long> CurrentRunAsync(string collectionId, string source)
        {
            if (!_runs.TryGetValue((collectionId, source), out var run))
            {
                run = await _connection.ExecuteScalarAsync<long?>(
                    "SELECT last_run FROM sweep_runs WHERE collection_id = @c AND source_id = @s;",
                    new { c = collectionId, s = source }, _transaction) ?? 0;
                _runs[(collectionId, source)] = run;
            }
            return run;
        }

        private async Task InsertChunkAsync(long documentId, DocumentChunk chunk, List<CarriedVector>? carried, CancellationToken cancellationToken)
        {
            var p = _insertChunk.Parameters;
            p["@d"].Value = documentId;
            p["@o"].Value = chunk.Ordinal;
            p["@t"].Value = chunk.Text;
            p["@st"].Value = (object?)chunk.SearchText ?? DBNull.Value;
            p["@h"].Value = chunk.TextHash;
            p["@ls"].Value = chunk.Lines is { } lines ? lines.Start : DBNull.Value;
            p["@le"].Value = chunk.Lines is { } range ? range.End : DBNull.Value;
            p["@hp"].Value = chunk.HeadingPath is { } path ? JsonSerializer.Serialize(path, Json) : DBNull.Value;
            p["@p"].Value = chunk.Page is { } page ? page : DBNull.Value;
            var chunkId = Convert.ToInt64(await _insertChunk.ExecuteScalarAsync(cancellationToken), CultureInfo.InvariantCulture);
            foreach (var carriedVector in carried ?? [])
            {
                await _connection.ExecuteAsync(
                    "INSERT INTO embeddings(chunk_id, model, dimensions, vector) VALUES(@id, @model, @dim, @vector);",
                    new { id = chunkId, model = carriedVector.Model, dim = carriedVector.Dimensions, vector = carriedVector.Vector }, _transaction);
            }
            if (_insertFts is null)
            {
                return;
            }
            _insertFts.Parameters["@id"].Value = chunkId;
            _insertFts.Parameters["@st"].Value = chunk.SearchText ?? chunk.Text;
            await _insertFts.ExecuteNonQueryAsync(cancellationToken);
        }
    }
}
