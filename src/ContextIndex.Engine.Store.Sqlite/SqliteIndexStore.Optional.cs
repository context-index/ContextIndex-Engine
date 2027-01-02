// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Text.Json;
using ContextIndex.Engine.Storage;
using ContextIndex.Engine.Vectors;
using Dapper;
using Microsoft.Data.Sqlite;

namespace ContextIndex.Engine.Store.Sqlite;

public sealed partial class SqliteIndexStore
{
    private const string VectorColumns = "e.chunk_id, c.document_id, d.source_id, d.kind, d.language, e.vector";

    private const string VectorJoin =
        "FROM embeddings e JOIN chunks c ON c.id = e.chunk_id JOIN documents d ON d.id = c.document_id " +
        "WHERE d.collection_id = @c AND e.model = @m";

    // ---------------------------------------------------------------- vectors (required)

    /// <inheritdoc/>
    protected override async ValueTask<PendingChunkPage> GetPendingEmbeddingsPageCoreAsync(
        string collectionId, string model, long? afterChunkId, int limit, CancellationToken cancellationToken)
    {
        await using var lease = await OpenReadAsync(cancellationToken);
        var connection = lease.Connection;
        await using var command = Command(connection,
            "SELECT c.id, c.document_id, c.text, c.search_text, c.text_hash, d.title, c.heading_path FROM chunks c JOIN documents d ON d.id = c.document_id " +
            "WHERE d.collection_id = @c AND c.id > @after " +
            "AND NOT EXISTS (SELECT 1 FROM embeddings e WHERE e.chunk_id = c.id AND e.model = @m) ORDER BY c.id LIMIT @n;");
        command.Parameters.AddWithValue("@c", collectionId);
        command.Parameters.AddWithValue("@m", model);
        command.Parameters.AddWithValue("@after", afterChunkId ?? 0);
        command.Parameters.AddWithValue("@n", limit + 1);
        var items = new List<PendingChunk>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            items.Add(SqliteFailures.Stored(reader, static reader => new PendingChunk(
                reader.GetInt64(0), reader.GetInt64(1), reader.GetString(2), reader.IsDBNull(3) ? null : reader.GetString(3),
                reader.GetString(4))
            {
                Title = reader.IsDBNull(5) ? null : reader.GetString(5),
                HeadingPath = reader.IsDBNull(6)
                    ? null
                    : JsonSerializer.Deserialize<string[]>(reader.GetString(6), Json),
            }));
        }
        if (items.Count > limit)
        {
            items.RemoveAt(items.Count - 1);
            return new PendingChunkPage(items, items[^1].ChunkId);
        }
        return new PendingChunkPage(items, null);
    }

    /// <inheritdoc/>
    protected override async ValueTask StoreEmbeddingsCoreAsync(
        string collectionId, string model, IReadOnlyList<ChunkEmbedding> embeddings, CancellationToken cancellationToken)
    {
        var (connection, transaction, facts) = await BeginWriteAsync(cancellationToken);
        await using (connection)
        await using (transaction)
        await using (facts)
        {
            // Chunks deleted in the meantime, or of another collection, are ignored.
            await using var command = Command(connection,
                "INSERT OR REPLACE INTO embeddings(chunk_id, model, dimensions, vector) SELECT @id, @m, @dim, @v " +
                "WHERE EXISTS (SELECT 1 FROM chunks c JOIN documents d ON d.id = c.document_id WHERE c.id = @id AND d.collection_id = @c);",
                transaction);
            command.Parameters.AddWithValue("@c", collectionId);
            command.Parameters.AddWithValue("@m", model);
            var id = command.Parameters.Add("@id", SqliteType.Integer);
            var dimensions = command.Parameters.Add("@dim", SqliteType.Integer);
            var vector = command.Parameters.Add("@v", SqliteType.Blob);
            foreach (var embedding in embeddings)
            {
                cancellationToken.ThrowIfCancellationRequested();
                id.Value = embedding.ChunkId;
                dimensions.Value = embedding.Vector.Length;
                vector.Value = ToBlob(embedding.Vector.Span);
                await command.ExecuteNonQueryAsync(cancellationToken);
            }
            await facts.BumpGenerationAsync(collectionId);
            await facts.CommitAsync(cancellationToken);
        }
    }

    /// <inheritdoc/>
    protected override async ValueTask<VectorPage> ReadVectorsCoreAsync(
        string collectionId, string model, long? afterChunkId, int limit, CancellationToken cancellationToken)
    {
        await using var lease = await OpenReadAsync(cancellationToken);
        var connection = lease.Connection;
        await using var command = Command(connection,
            $"SELECT {VectorColumns} {VectorJoin} AND e.chunk_id > @after ORDER BY e.chunk_id LIMIT @n;");
        command.Parameters.AddWithValue("@c", collectionId);
        command.Parameters.AddWithValue("@m", model);
        command.Parameters.AddWithValue("@after", afterChunkId ?? 0);
        command.Parameters.AddWithValue("@n", limit + 1);
        var items = new List<StoredVector>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            items.Add(ReadVector(reader));
        }
        if (items.Count > limit)
        {
            items.RemoveAt(items.Count - 1);
            return new VectorPage(items, items[^1].ChunkId);
        }
        return new VectorPage(items, null);
    }

    // ---------------------------------------------------------------- vectors (optional, native)

    /// <summary>Native: one query by primary key for all chunk ids.</summary>
    protected override async ValueTask<IReadOnlyList<StoredVector>> GetVectorsCoreAsync(
        string collectionId, string model, IReadOnlyList<long> chunkIds, CancellationToken cancellationToken)
    {
        await using var lease = await OpenReadAsync(cancellationToken);
        var connection = lease.Connection;
        await using var command = Command(connection, string.Empty);
        command.Parameters.AddWithValue("@c", collectionId);
        command.Parameters.AddWithValue("@m", model);
        var byId = new Dictionary<long, StoredVector>(chunkIds.Count);
        foreach (var batch in chunkIds.Distinct().Chunk(500))
        {
            command.CommandText = $"SELECT {VectorColumns} {VectorJoin} AND e.chunk_id IN " + AddList(command, "id", batch, id => id) + ";";
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                var vector = ReadVector(reader);
                byId[vector.ChunkId] = vector;
            }
            foreach (var name in command.Parameters.Cast<SqliteParameter>().Where(p => p.ParameterName.StartsWith("@id", StringComparison.Ordinal)).ToArray())
            {
                command.Parameters.Remove(name);
            }
        }
        var vectors = new List<StoredVector>(byId.Count);
        foreach (var chunkId in chunkIds)
        {
            if (byId.TryGetValue(chunkId, out var vector))
            {
                vectors.Add(vector);
            }
        }
        return vectors;
    }

    /// <summary>
    /// Native: one streaming query over the whole model. A snapshot's reader pages instead: the pages are consistent inside its
    /// transaction, and the one connection stays free for other reads between them.
    /// </summary>
    protected override async IAsyncEnumerable<StoredVector> LoadVectorsCoreAsync(
        string collectionId, string model, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        if (_held is not null)
        {
            await foreach (var vector in base.LoadVectorsCoreAsync(collectionId, model, cancellationToken))
            {
                yield return vector;
            }
            yield break;
        }
        await using var lease = await OpenReadAsync(cancellationToken);
        var connection = lease.Connection;
        await using var command = Command(connection, $"SELECT {VectorColumns} {VectorJoin} ORDER BY e.chunk_id;");
        command.Parameters.AddWithValue("@c", collectionId);
        command.Parameters.AddWithValue("@m", model);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            yield return ReadVector(reader);
        }
    }

    /// <summary>
    /// Native: one <see cref="InMemoryVectorIndex"/> per collection and model, reloaded when the collection's generation moves (so it
    /// also sees other processes' writes).
    /// </summary>
    protected override async ValueTask<IReadOnlyList<VectorHit>> SearchVectorsCoreAsync(
        VectorQuery query, CancellationToken cancellationToken)
    {
        var hits = new List<VectorHit>();
        foreach (var collectionId in query.Filter.CollectionIds.Distinct(StringComparer.Ordinal))
        {
            hits.AddRange(_held is null
                ? await SearchIndexAsync(query, collectionId, cancellationToken)
                : await SearchSnapshotAsync(query, collectionId, cancellationToken));
        }
        return [.. hits.OrderByDescending(hit => hit.Score).ThenBy(hit => hit.ChunkId).Take(query.Limit)];
    }

    private ValueTask<IReadOnlyList<VectorHit>> SearchIndexAsync(
        VectorQuery query, string collectionId, CancellationToken cancellationToken)
    {
        var index = _vectorIndexes.GetOrAdd((collectionId, query.Model), key => new InMemoryVectorIndex(this, key.Collection, key.Model, VectorIndexOptions));
        return index.SearchAsync(query.Vector, query.Limit, query.Filter, cancellationToken);
    }

    /// <summary>Native: drops the in-memory vectors of the model, optimises the keyword index and the query planner statistics.</summary>
    protected override async ValueTask MaintainVectorIndexCoreAsync(string collectionId, string model, CancellationToken cancellationToken)
    {
        if (_vectorIndexes.TryRemove((collectionId, model), out var index))
        {
            index.Dispose();
        }
        await using var connection = await OpenConnectionAsync(cancellationToken);
        await connection.ExecuteAsync(new CommandDefinition(
            (HasKeywordsInFile ? "INSERT INTO chunks_fts(chunks_fts) VALUES('optimize'); " : "") + "PRAGMA optimize;", cancellationToken: cancellationToken));
    }

    /// <inheritdoc/>
    protected override async ValueTask<long> PruneEmbeddingsCoreAsync(
        IReadOnlyCollection<string> activeModels, CancellationToken cancellationToken)
    {
        var (connection, transaction, facts) = await BeginWriteAsync(cancellationToken);
        await using (connection)
        await using (transaction)
        await using (facts)
        {
            await using var command = Command(connection, string.Empty, transaction);
            command.CommandText = activeModels.Count == 0
                ? "DELETE FROM embeddings;"
                : "DELETE FROM embeddings WHERE model NOT IN " + AddList(command, "m", activeModels, v => v) + ";";
            long removed = await command.ExecuteNonQueryAsync(cancellationToken);
            if (removed > 0)
            {
                await facts.BumpAllGenerationsAsync();
            }
            await facts.CommitAsync(cancellationToken);
            return removed;
        }
    }

    /// <inheritdoc/>
    protected override async ValueTask<long> PruneModelEmbeddingsCoreAsync(
        string collectionId, string model, CancellationToken cancellationToken)
    {
        long removed;
        var (connection, transaction, facts) = await BeginWriteAsync(cancellationToken);
        await using (connection)
        await using (transaction)
        await using (facts)
        {
            removed = await connection.ExecuteAsync(
                "DELETE FROM embeddings WHERE model = @m AND chunk_id IN " +
                "(SELECT c.id FROM chunks c JOIN documents d ON d.id = c.document_id WHERE d.collection_id = @c);",
                new { c = collectionId, m = model }, transaction);
            if (removed > 0)
            {
                await facts.BumpGenerationAsync(collectionId);
            }
            await facts.CommitAsync(cancellationToken);
        }
        // The vectors held in memory for searching are of no use any more.
        if (removed > 0 && _vectorIndexes.TryRemove((collectionId, model), out var index))
        {
            index.Dispose();
        }
        return removed;
    }

    /// <inheritdoc/>
    protected override async ValueTask<IReadOnlyList<string>> ListCollectionsCoreAsync(CancellationToken cancellationToken)
    {
        await using var lease = await OpenReadAsync(cancellationToken);
        var ids = await SqliteFailures.StoredAsync(lease.Connection.QueryAsync<string>(new CommandDefinition(
            "SELECT collection_id FROM documents UNION SELECT collection_id FROM graph_nodes " +
            "UNION SELECT collection_id FROM graph_edges;",
            cancellationToken: cancellationToken)));
        return [.. ids];
    }

    /// <summary>
    /// The statement of <see cref="ReuseEmbeddingsCoreAsync"/>. CROSS JOIN fixes the join order of the lookup (SQLite never reorders it): the
    /// text hash comes first. With a plain JOIN and no statistics in the file, SQLite walked every stored vector of the model for every
    /// pending chunk, so a rebuild was quadratic. The index on the text hash is ordered by id, so ORDER BY sorts nothing.
    /// </summary>
    internal const string ReuseEmbeddingsSql =
        "INSERT INTO embeddings(chunk_id, model, dimensions, vector) " +
        "SELECT c.id, @m, e.dimensions, e.vector FROM chunks c JOIN documents d ON d.id = c.document_id " +
        "JOIN embeddings e ON e.model = @m AND e.chunk_id = (" +
        "  SELECT c2.id FROM chunks c2 CROSS JOIN embeddings e2 ON e2.chunk_id = c2.id AND e2.model = @m " +
        "  CROSS JOIN documents d2 ON d2.id = c2.document_id " +
        "  WHERE c2.text_hash = c.text_hash AND c2.heading_path IS c.heading_path AND d2.title IS d.title ORDER BY c2.id LIMIT 1) " +
        "WHERE d.collection_id = @c AND NOT EXISTS (SELECT 1 FROM embeddings x WHERE x.chunk_id = c.id AND x.model = @m);";

    /// <summary>
    /// Native deduplication: a pending chunk gets a copy of the vector of any chunk with the same model, text hash, heading path and
    /// document title, so it needs no embedding run. (Vectors are copied per chunk, not shared by reference.)
    /// </summary>
    protected override async ValueTask<long> ReuseEmbeddingsCoreAsync(string collectionId, string model, CancellationToken cancellationToken)
    {
        var (connection, transaction, facts) = await BeginWriteAsync(cancellationToken);
        await using (connection)
        await using (transaction)
        await using (facts)
        {
            long reused = await connection.ExecuteAsync(ReuseEmbeddingsSql, new { c = collectionId, m = model }, transaction);
            if (reused > 0)
            {
                await facts.BumpGenerationAsync(collectionId);
            }
            await facts.CommitAsync(cancellationToken);
            return reused;
        }
    }

    // ---------------------------------------------------------------- generation, sweep, statistics

    /// <summary>Native: the counter in <c>generations</c>, raised inside every write transaction.</summary>
    protected override async ValueTask<long> GetGenerationCoreAsync(string collectionId, CancellationToken cancellationToken)
    {
        await using var lease = await OpenReadAsync(cancellationToken);
        var connection = lease.Connection;
        return await SqliteFailures.StoredAsync(connection.ExecuteScalarAsync<long?>(new CommandDefinition(
            "SELECT generation FROM generations WHERE collection_id = @collectionId;", new { collectionId },
            cancellationToken: cancellationToken))) ?? 0;
    }

    /// <summary>Native sweep by run number: documents written during the run carry its number in the same transaction.</summary>
    protected override async ValueTask<SweepRun> BeginRunCoreAsync(string collectionId, Guid sourceId, CancellationToken cancellationToken)
    {
        var (connection, transaction, facts) = await BeginWriteAsync(cancellationToken);
        await using (connection)
        await using (transaction)
        await using (facts)
        {
            var run = await connection.ExecuteScalarAsync<long>(
                "INSERT INTO sweep_runs(collection_id, source_id, last_run) VALUES(@c, @s, 1) " +
                "ON CONFLICT(collection_id, source_id) DO UPDATE SET last_run = last_run + 1; " +
                "SELECT last_run FROM sweep_runs WHERE collection_id = @c AND source_id = @s;",
                new { c = collectionId, s = SourceText(sourceId) }, transaction);
            await facts.CommitAsync(cancellationToken);
            return new SweepRun(collectionId, sourceId, run, this);
        }
    }

    /// <summary>
    /// Continues at <paramref name="runId"/> when it is still the latest run of the source: what was marked seen under it still is. When
    /// something else moved the run on since, continuing it could delete documents that run marked seen for no reason; begins a new run
    /// instead, exactly as <see cref="BeginRunCoreAsync"/> would.
    /// </summary>
    protected override async ValueTask<SweepRun> ContinueRunCoreAsync(
        string collectionId, Guid sourceId, long runId, CancellationToken cancellationToken)
    {
        long? last;
        await using (var lease = await OpenReadAsync(cancellationToken))
        {
            last = await lease.Connection.ExecuteScalarAsync<long?>(
                "SELECT last_run FROM sweep_runs WHERE collection_id = @c AND source_id = @s;",
                new { c = collectionId, s = SourceText(sourceId) });
        }
        return last == runId
            ? new SweepRun(collectionId, sourceId, runId, this)
            : await BeginRunCoreAsync(collectionId, sourceId, cancellationToken);
    }

    /// <inheritdoc/>
    protected override async ValueTask MarkSeenCoreAsync(SweepRun run, IReadOnlyCollection<string> keys, CancellationToken cancellationToken)
    {
        EnsureOwnRun(run);
        var (connection, transaction, facts) = await BeginWriteAsync(cancellationToken);
        await using (connection)
        await using (transaction)
        await using (facts)
        {
            await FillKeyTableAsync(connection, transaction, keys, cancellationToken);
            await connection.ExecuteAsync(
                "UPDATE documents SET seen_run = @run WHERE collection_id = @c AND source_id = @s AND seen_run < @run " +
                "AND doc_key IN (SELECT k FROM temp.work_keys);",
                new { run = run.RunId, c = run.CollectionId, s = SourceText(run.SourceId) }, transaction);
            await facts.CommitAsync(cancellationToken);
        }
    }

    /// <inheritdoc/>
    protected override async ValueTask<int> RemoveUnseenCoreAsync(SweepRun run, CancellationToken cancellationToken)
    {
        EnsureOwnRun(run);
        var (connection, transaction, facts) = await BeginWriteAsync(cancellationToken);
        await using (connection)
        await using (transaction)
        await using (facts)
        {
            var removed = await DeleteDocumentsWhereAsync(connection, transaction, facts,
                "collection_id = @c AND source_id = @s AND seen_run < @run",
                new { run = run.RunId, c = run.CollectionId, s = SourceText(run.SourceId) });
            if (removed > 0)
            {
                await facts.BumpGenerationAsync(run.CollectionId);
            }
            await facts.CommitAsync(cancellationToken);
            return removed;
        }
    }

    /// <inheritdoc/>
    protected override async ValueTask<StoreStatistics> GetStatisticsCoreAsync(string collectionId, CancellationToken cancellationToken)
    {
        await using var lease = await OpenReadAsync(cancellationToken);
        var connection = lease.Connection;
        var row = await connection.QuerySingleAsync<(long Documents, long Chunks, long Vectors, long TextBytes, long VectorBytes)>(
            new CommandDefinition(
                "SELECT " +
                "(SELECT COUNT(*) FROM documents WHERE collection_id = @c), " +
                "(SELECT COUNT(*) FROM chunks c JOIN documents d ON d.id = c.document_id WHERE d.collection_id = @c), " +
                "(SELECT COUNT(*) FROM embeddings e JOIN chunks c ON c.id = e.chunk_id JOIN documents d ON d.id = c.document_id " +
                "  WHERE d.collection_id = @c), " +
                "(SELECT IFNULL(SUM(LENGTH(CAST(c.text AS BLOB)) + IFNULL(LENGTH(CAST(c.search_text AS BLOB)), 0)), 0) " +
                "  FROM chunks c JOIN documents d ON d.id = c.document_id WHERE d.collection_id = @c), " +
                "(SELECT IFNULL(SUM(LENGTH(e.vector)), 0) FROM embeddings e JOIN chunks c ON c.id = e.chunk_id " +
                "  JOIN documents d ON d.id = c.document_id WHERE d.collection_id = @c);",
                new { c = collectionId }, cancellationToken: cancellationToken));
        return new StoreStatistics(row.Documents, row.Chunks, row.Vectors, row.TextBytes + row.VectorBytes)
        {
            Facts = await CountFactsAsync(connection, collectionId, cancellationToken),
        };
    }

    // ---------------------------------------------------------------- transfer

    /// <inheritdoc/>
    protected override async ValueTask ExportCoreAsync(string collectionId, IStoreExportWriter writer, CancellationToken cancellationToken)
    {
        long? cursor = null;
        do
        {
            var page = await ListDocumentsCoreAsync(new DocumentListQuery(collectionId) { AfterId = cursor, Limit = 200 }, cancellationToken);
            foreach (var document in page.Items)
            {
                var chunks = await GetDocumentChunkPageCoreAsync(document.Id, 0, int.MaxValue, cancellationToken);
                var vectors = await ReadDocumentVectorsAsync(document.Id, cancellationToken);
                await writer.WriteAsync(new ExportedDocument(
                    new IndexDocument
                    {
                        CollectionId = document.CollectionId,
                        SourceId = document.SourceId,
                        Key = document.Key,
                        Kind = document.Kind,
                        ContentHash = document.ContentHash,
                        ChangeToken = document.ChangeToken,
                        Title = document.Title,
                        Language = document.Language,
                        AnalyzerFingerprint = document.AnalyzerFingerprint,
                        Attributes = document.Attributes,
                        Chunks = [.. chunks.Select(chunk => new DocumentChunk(chunk.Ordinal, chunk.Text, chunk.SearchText, chunk.TextHash)
                        {
                            Lines = chunk.Lines,
                            HeadingPath = chunk.HeadingPath,
                            Page = chunk.Page,
                        })],
                        FactSets = await ReadDocumentFactSetsAsync(document.Id, cancellationToken),
                    },
                    vectors), cancellationToken);
            }
            cursor = page.NextCursor;
        }
        while (cursor is not null);
    }

    /// <inheritdoc/>
    protected override async ValueTask<ImportResult> ImportCoreAsync(IStoreImportReader reader, CancellationToken cancellationToken)
    {
        int documents = 0, vectors = 0;
        var collections = new HashSet<string>(StringComparer.Ordinal);
        var rejected = new List<DocumentRejection>();
        await foreach (var exported in reader.ReadAsync(cancellationToken).WithCancellation(cancellationToken))
        {
            var document = exported.Document;
            if (ValidateDocument(document, requireNoChunks: false) is { } reason)
            {
                rejected.Add(new DocumentRejection(document.CollectionId, document.SourceId, document.Key, reason));
                continue;
            }
            // One transaction per document: the document, its chunks, vectors and facts become visible together.
            var (connection, transaction, facts) = await BeginWriteAsync(cancellationToken);
            await using (connection)
            await using (transaction)
            await using (facts)
            {
                long documentId;
                await PrepareFactsAsync(facts, [document], cancellationToken);
                var writer = new DocumentWriter(connection, transaction, facts, HasKeywordsInFile);
                await using (writer)
                {
                    documentId = await writer.WriteAsync(document, document.Chunks, cancellationToken);
                }
                var chunkIds = (await connection.QueryAsync<(long Id, long Ordinal)>(
                        "SELECT id, ordinal FROM chunks WHERE document_id = @documentId;", new { documentId }, transaction))
                    .ToDictionary(row => (int)row.Ordinal, row => row.Id);
                await using var insert = Command(connection,
                    "INSERT OR REPLACE INTO embeddings(chunk_id, model, dimensions, vector) VALUES(@id, @m, @dim, @v);", transaction);
                var id = insert.Parameters.Add("@id", SqliteType.Integer);
                var model = insert.Parameters.Add("@m", SqliteType.Text);
                var dimensions = insert.Parameters.Add("@dim", SqliteType.Integer);
                var blob = insert.Parameters.Add("@v", SqliteType.Blob);
                foreach (var vector in exported.Vectors)
                {
                    if (!chunkIds.TryGetValue(vector.ChunkOrdinal, out var chunkId) || vector.Vector.IsEmpty || string.IsNullOrEmpty(vector.Model))
                    {
                        continue;
                    }
                    id.Value = chunkId;
                    model.Value = vector.Model;
                    dimensions.Value = vector.Vector.Length;
                    blob.Value = ToBlob(vector.Vector.Span);
                    await insert.ExecuteNonQueryAsync(cancellationToken);
                    vectors++;
                }
                await facts.BumpGenerationAsync(document.CollectionId);
                await facts.CommitAsync(cancellationToken);
            }
            documents++;
            collections.Add(document.CollectionId);
        }
        return new ImportResult(documents, vectors, [.. collections], rejected);
    }

    // ---------------------------------------------------------------- graph

    /// <inheritdoc/>
    protected override async ValueTask ReplaceGraphCoreAsync(string collectionId, GraphData graph, CancellationToken cancellationToken)
    {
        var (connection, transaction, facts) = await BeginWriteAsync(cancellationToken);
        await using (connection)
        await using (transaction)
        await using (facts)
        {
            await connection.ExecuteAsync("DELETE FROM graph_nodes WHERE collection_id = @c;", new { c = collectionId }, transaction);
            await connection.ExecuteAsync("DELETE FROM graph_edges WHERE collection_id = @c;", new { c = collectionId }, transaction);
            foreach (var node in graph.Nodes)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await connection.ExecuteAsync(
                    "INSERT OR REPLACE INTO graph_nodes(collection_id, node_id, kind, label, source_id, doc_key) " +
                    "VALUES(@c, @id, @kind, @label, @source, @key);",
                    new
                    {
                        c = collectionId, id = node.Id, kind = node.Kind, label = node.Label,
                        source = node.SourceId is { } s ? SourceText(s) : null, key = node.DocumentKey,
                    },
                    transaction);
            }
            foreach (var edge in graph.Edges)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await connection.ExecuteAsync(
                    "INSERT INTO graph_edges(collection_id, from_id, to_id, kind) VALUES(@c, @from, @to, @kind);",
                    new { c = collectionId, from = edge.FromId, to = edge.ToId, kind = edge.Kind }, transaction);
            }
            await facts.BumpGenerationAsync(collectionId);
            await facts.CommitAsync(cancellationToken);
        }
    }

    /// <inheritdoc/>
    protected override async ValueTask<GraphData> GetGraphCoreAsync(string collectionId, CancellationToken cancellationToken)
    {
        await using var lease = await OpenReadAsync(cancellationToken);
        var connection = lease.Connection;
        var nodes = new List<GraphNode>();
        await using (var command = Command(connection,
            "SELECT node_id, kind, label, source_id, doc_key FROM graph_nodes WHERE collection_id = @c ORDER BY node_id;"))
        {
            command.Parameters.AddWithValue("@c", collectionId);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                nodes.Add(SqliteFailures.Stored(reader, static reader => new GraphNode(reader.GetString(0), reader.GetString(1), reader.GetString(2))
                {
                    SourceId = reader.IsDBNull(3) ? null : ParseSource(reader.GetString(3)),
                    DocumentKey = reader.IsDBNull(4) ? null : reader.GetString(4),
                }));
            }
        }
        var edges = (await SqliteFailures.StoredAsync(connection.QueryAsync<(string From, string To, string Kind)>(new CommandDefinition(
                "SELECT from_id, to_id, kind FROM graph_edges WHERE collection_id = @c ORDER BY id;", new { c = collectionId },
                cancellationToken: cancellationToken))))
            .Select(row => new GraphEdge(row.From, row.To, row.Kind))
            .ToList();
        return new GraphData(nodes, edges);
    }

    // ---------------------------------------------------------------- helpers

    private async Task<IReadOnlyList<ExportedVector>> ReadDocumentVectorsAsync(long documentId, CancellationToken cancellationToken)
    {
        await using var lease = await OpenReadAsync(cancellationToken);
        var connection = lease.Connection;
        await using var command = Command(connection,
            "SELECT c.ordinal, e.model, e.vector FROM embeddings e JOIN chunks c ON c.id = e.chunk_id " +
            "WHERE c.document_id = @d ORDER BY c.ordinal, e.model;");
        command.Parameters.AddWithValue("@d", documentId);
        var vectors = new List<ExportedVector>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            vectors.Add(SqliteFailures.Stored(reader, static reader =>
                new ExportedVector(reader.GetInt32(0), reader.GetString(1), FromBlob((byte[])reader.GetValue(2)))));
        }
        return vectors;
    }

    private void EnsureOwnRun(SweepRun run)
    {
        if (!ReferenceEquals(run.StoreState, this))
        {
            throw new ArgumentException("The sweep run was not started by this store.", nameof(run));
        }
    }

    private static StoredVector ReadVector(SqliteDataReader reader) => SqliteFailures.Stored(reader, static reader => new StoredVector(
        reader.GetInt64(0),
        reader.GetInt64(1),
        ParseSource(reader.GetString(2)),
        reader.GetString(3),
        reader.IsDBNull(4) ? null : reader.GetString(4),
        FromBlob((byte[])reader.GetValue(5))));

    /// <summary>float32 little-endian, independent of the machine's byte order.</summary>
    private static byte[] ToBlob(ReadOnlySpan<float> vector)
    {
        var bytes = new byte[vector.Length * sizeof(float)];
        for (var i = 0; i < vector.Length; i++)
        {
            BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(i * sizeof(float)), vector[i]);
        }
        return bytes;
    }

    private static float[] FromBlob(byte[] bytes)
    {
        var vector = new float[bytes.Length / sizeof(float)];
        for (var i = 0; i < vector.Length; i++)
        {
            vector[i] = BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(i * sizeof(float)));
        }
        return vector;
    }
}
