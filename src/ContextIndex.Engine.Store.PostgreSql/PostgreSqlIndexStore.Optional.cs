// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Data;
using System.Globalization;
using System.Runtime.CompilerServices;
using ContextIndex.Engine.Storage;
using Npgsql;

namespace ContextIndex.Engine.Store.PostgreSql;

public sealed partial class PostgreSqlIndexStore
{
    private const string VectorColumns = "e.chunk_id, c.document_id, d.source_id, d.kind, d.language, e.embedding::real[]";

    private string VectorJoin =>
        $"FROM {_t.Embeddings} e JOIN {_t.Chunks} c ON c.id = e.chunk_id JOIN {_t.Documents} d ON d.id = c.document_id " +
        $"WHERE d.collection_id = $1 AND e.model_id = (SELECT id FROM {_t.Models} WHERE name = $2)";

    // ---------------------------------------------------------------- vectors (required)

    /// <inheritdoc/>
    protected override async ValueTask<PendingChunkPage> GetPendingEmbeddingsPageCoreAsync(
        string collectionId, string model, long? afterChunkId, int limit, CancellationToken cancellationToken)
    {
        await using var read = await OpenReadAsync(cancellationToken);
        await using var command = read.Connection.Command(
            $"SELECT c.id, c.document_id, c.text, c.search_text, c.text_hash, d.title, c.heading_path " +
            $"FROM {_t.Chunks} c JOIN {_t.Documents} d ON d.id = c.document_id " +
            $"WHERE d.collection_id = $1 AND c.id > $3 AND NOT EXISTS (SELECT FROM {_t.Embeddings} e " +
            $"WHERE e.chunk_id = c.id AND e.model_id = (SELECT id FROM {_t.Models} WHERE name = $2)) ORDER BY c.id LIMIT $4",
            collectionId, Sql.Encode(model), afterChunkId ?? 0, limit + 1);
        var items = await ReadListAsync(command, static reader => new PendingChunk(
            reader.GetInt64(0), reader.GetInt64(1), reader.GetText(2)!, reader.GetText(3), reader.GetText(4)!)
        {
            Title = reader.GetText(5),
            HeadingPath = ReadHeadings(reader, 6),
        }, cancellationToken);
        return TakePage(items, limit) ? new PendingChunkPage(items, items[^1].ChunkId) : new PendingChunkPage(items, null);
    }

    /// <inheritdoc/>
    protected override async ValueTask StoreEmbeddingsCoreAsync(
        string collectionId, string model, IReadOnlyList<ChunkEmbedding> embeddings, CancellationToken cancellationToken)
    {
        if (embeddings.Any(embedding => !IsStorable(embedding.Vector.Span)))
        {
            throw new ArgumentException("An embedding vector has a value that is not a finite number.", nameof(embeddings));
        }
        await using var write = await BeginWriteAsync(collectionId, cancellationToken);
        // Before the model: the order of the locks (OpenWriteAsync).
        await write.Facts.SynchronizeAsync(collectionId, cancellationToken);
        var modelId = await ModelIdAsync(write.Connection, model, cancellationToken);
        await InsertVectorsAsync(
            write.Connection, collectionId, [.. embeddings.Select(e => (e.ChunkId, modelId, e.Vector.ToArray()))], cancellationToken);
        await write.Facts.BumpGenerationAsync(collectionId, cancellationToken);
        await write.CommitAsync(cancellationToken);
    }

    /// <inheritdoc/>
    protected override async ValueTask<VectorPage> ReadVectorsCoreAsync(
        string collectionId, string model, long? afterChunkId, int limit, CancellationToken cancellationToken)
    {
        await using var read = await OpenReadAsync(cancellationToken);
        await using var command = read.Connection.Command(
            $"SELECT {VectorColumns} {VectorJoin} AND e.chunk_id > $3 ORDER BY e.chunk_id LIMIT $4",
            collectionId, Sql.Encode(model), afterChunkId ?? 0, limit + 1);
        var items = await ReadListAsync(command, ReadVector, cancellationToken);
        return TakePage(items, limit) ? new VectorPage(items, items[^1].ChunkId) : new VectorPage(items, null);
    }

    // ---------------------------------------------------------------- vectors (optional, native)

    /// <summary>Native: one query by primary key for all chunk ids.</summary>
    protected override async ValueTask<IReadOnlyList<StoredVector>> GetVectorsCoreAsync(
        string collectionId, string model, IReadOnlyList<long> chunkIds, CancellationToken cancellationToken)
    {
        await using var read = await OpenReadAsync(cancellationToken);
        await using var command = read.Connection.Command(
            $"SELECT {VectorColumns} {VectorJoin} AND e.chunk_id = ANY($3)", collectionId, Sql.Encode(model), chunkIds.Distinct().ToArray());
        var byId = (await ReadListAsync(command, ReadVector, cancellationToken)).ToDictionary(vector => vector.ChunkId);
        return [.. chunkIds.Where(byId.ContainsKey).Select(id => byId[id])];
    }

    /// <summary>Native: one streaming query over the whole model, on a connection of its own.</summary>
    protected override async IAsyncEnumerable<StoredVector> LoadVectorsCoreAsync(
        string collectionId, string model, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await using var read = await OpenReadAsync(cancellationToken);
        await using var command = read.Connection.Command(
            $"SELECT {VectorColumns} {VectorJoin} ORDER BY e.chunk_id", collectionId, Sql.Encode(model));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            yield return ReadVector(reader);
        }
    }

    /// <summary>
    /// Native: refreshes the planner statistics, and builds the approximate index of the model when
    /// <see cref="ApproximateVectorSearchThreshold"/> is set and exceeded. Writes to this collection wait meanwhile, and those to all others only
    /// while an index is built; reads do not wait.
    /// </summary>
    protected override async ValueTask MaintainVectorIndexCoreAsync(string collectionId, string model, CancellationToken cancellationToken)
    {
        if (await HasMissingVectorIndexAsync(model, cancellationToken))
        {
            // The index covers the vectors of all collections. Another store may have built it since the look above.
            await using var build = await BeginIndexWriteAsync(cancellationToken);
            foreach (var (id, dimensions) in await FindMissingVectorIndexesAsync(build.Connection, model, cancellationToken))
            {
                await using var create = build.Connection.Command(string.Create(CultureInfo.InvariantCulture,
                    $"CREATE INDEX {PostgreSqlSchema.VectorIndexName(id, dimensions)} ON {_t.Embeddings} " +
                    $"USING hnsw ((embedding::{_vector!.Type}({dimensions})) {_vector.CosineOperators}) " +
                    $"WHERE model_id = {id} AND dimensions = {dimensions}"));
                // Takes minutes for millions of vectors.
                create.CommandTimeout = 0;
                await create.ExecuteNonQueryAsync(cancellationToken);
            }
            await build.CommitAsync(cancellationToken);
        }
        await using var write = await BeginWriteAsync(collectionId, cancellationToken);
        await write.Connection.ExecuteAsync($"ANALYZE {_t.Documents}, {_t.Chunks}, {_t.Embeddings}", [], cancellationToken);
        await write.CommitAsync(cancellationToken);
    }

    private async ValueTask<bool> HasMissingVectorIndexAsync(string model, CancellationToken cancellationToken)
    {
        if (ApproximateVectorSearchThreshold is null || !_vector!.HasIterativeScan)
        {
            return false;
        }
        await using var read = await OpenReadAsync(cancellationToken);
        return (await FindMissingVectorIndexesAsync(read.Connection, model, cancellationToken)).Count > 0;
    }

    /// <summary>The dimension counts of a model that have more vectors than the threshold and no approximate index.</summary>
    private async Task<List<(int ModelId, int Dimensions)>> FindMissingVectorIndexesAsync(
        NpgsqlConnection connection, string model, CancellationToken cancellationToken)
    {
        await using var count = connection.Command(
            $"SELECT m.id, e.dimensions FROM {_t.Models} m JOIN {_t.Embeddings} e ON e.model_id = m.id WHERE m.name = $1 " +
            "GROUP BY m.id, e.dimensions HAVING count(*) > $2 AND e.dimensions <= $3",
            Sql.Encode(model), (long)ApproximateVectorSearchThreshold!.Value, MaxIndexedDimensions);
        var missing = new List<(int, int)>();
        foreach (var (id, dimensions) in await ReadListAsync(count, static r => (r.GetInt32(0), r.GetInt32(1)), cancellationToken))
        {
            if (!await VectorIndexExistsAsync(connection, id, dimensions, cancellationToken))
            {
                missing.Add((id, dimensions));
            }
        }
        return missing;
    }

    /// <inheritdoc/>
    protected override async ValueTask<long> PruneEmbeddingsCoreAsync(
        IReadOnlyCollection<string> activeModels, CancellationToken cancellationToken)
    {
        await using var write = await BeginIndexWriteAsync(cancellationToken);
        long removed = await write.Connection.ExecuteAsync(
            $"DELETE FROM {_t.Embeddings} WHERE model_id IN (SELECT id FROM {_t.Models} WHERE name <> ALL($1))",
            [activeModels.Select(Sql.Encode).ToArray()], cancellationToken);
        if (removed > 0)
        {
            await write.Facts.BumpAllGenerationsAsync(cancellationToken);
        }
        await write.CommitAsync(cancellationToken);
        return removed;
    }

    /// <inheritdoc/>
    protected override async ValueTask<long> PruneModelEmbeddingsCoreAsync(
        string collectionId, string model, CancellationToken cancellationToken)
    {
        await using var write = await BeginWriteAsync(collectionId, cancellationToken);
        long removed = await write.Connection.ExecuteAsync(
            $"DELETE FROM {_t.Embeddings} e USING {_t.Chunks} c, {_t.Documents} d WHERE c.id = e.chunk_id AND d.id = c.document_id " +
            $"AND d.collection_id = $1 AND e.model_id = (SELECT id FROM {_t.Models} WHERE name = $2)",
            [collectionId, Sql.Encode(model)], cancellationToken);
        if (removed > 0)
        {
            await write.Facts.BumpGenerationAsync(collectionId, cancellationToken);
        }
        await write.CommitAsync(cancellationToken);
        return removed;
    }

    /// <inheritdoc/>
    protected override async ValueTask<IReadOnlyList<string>> ListCollectionsCoreAsync(CancellationToken cancellationToken)
    {
        await using var read = await OpenReadAsync(cancellationToken);
        await using var command = read.Connection.Command(
            $"SELECT collection_id FROM {_t.Documents} UNION SELECT collection_id FROM {_t.GraphNodes} " +
            $"UNION SELECT collection_id FROM {_t.GraphEdges}");
        return await ReadListAsync(command, static r => r.GetString(0), cancellationToken);
    }

    /// <summary>The statement of <see cref="ReuseEmbeddingsCoreAsync"/>; a test checks that its plan looks chunks up by their text hash.</summary>
    internal static string ReuseEmbeddingsSql(PostgreSqlSchema tables) =>
        $"""
        INSERT INTO {tables.Embeddings}(chunk_id, model_id, dimensions, embedding)
        SELECT c.id, v.model_id, v.dimensions, v.embedding
        FROM {tables.Chunks} c JOIN {tables.Documents} d ON d.id = c.document_id CROSS JOIN LATERAL (
            SELECT e.model_id, e.dimensions, e.embedding FROM {tables.Chunks} same JOIN {tables.Embeddings} e ON e.chunk_id = same.id
                JOIN {tables.Documents} o ON o.id = same.document_id
            WHERE same.text_hash = c.text_hash AND same.heading_path IS NOT DISTINCT FROM c.heading_path
                AND o.title IS NOT DISTINCT FROM d.title AND e.model_id = (SELECT id FROM {tables.Models} WHERE name = $2)
            ORDER BY same.id LIMIT 1) v
        WHERE d.collection_id = $1
            AND NOT EXISTS (SELECT FROM {tables.Embeddings} x WHERE x.chunk_id = c.id AND x.model_id = v.model_id)
        """;

    /// <summary>
    /// Native deduplication: a pending chunk gets a copy of the vector of any chunk with the same model, text hash, heading path and
    /// document title, so it needs no embedding run.
    /// </summary>
    protected override async ValueTask<long> ReuseEmbeddingsCoreAsync(string collectionId, string model, CancellationToken cancellationToken)
    {
        await using var write = await BeginWriteAsync(collectionId, cancellationToken);
        long reused = await write.Connection.ExecuteAsync(ReuseEmbeddingsSql(_t), [collectionId, Sql.Encode(model)], cancellationToken);
        if (reused > 0)
        {
            await write.Facts.BumpGenerationAsync(collectionId, cancellationToken);
        }
        await write.CommitAsync(cancellationToken);
        return reused;
    }

    // ---------------------------------------------------------------- generation, sweep, statistics

    /// <summary>Native: the counter in <c>generations</c>, raised inside every write transaction.</summary>
    protected override async ValueTask<long> GetGenerationCoreAsync(string collectionId, CancellationToken cancellationToken)
    {
        await using var read = await OpenReadAsync(cancellationToken);
        return await read.Connection.ScalarAsync<long>(
            $"SELECT generation FROM {_t.Generations} WHERE collection_id = $1", [collectionId], cancellationToken);
    }

    /// <summary>Native sweep by run number: documents written during the run carry its number in the same transaction.</summary>
    protected override async ValueTask<SweepRun> BeginRunCoreAsync(string collectionId, Guid sourceId, CancellationToken cancellationToken)
    {
        await using var write = await BeginWriteAsync(collectionId, cancellationToken);
        var run = await write.Connection.ScalarAsync<long>(
            $"INSERT INTO {_t.SweepRuns} AS s (collection_id, source_id, last_run) VALUES ($1, $2, 1) " +
            "ON CONFLICT (collection_id, source_id) DO UPDATE SET last_run = s.last_run + 1 RETURNING last_run",
            [collectionId, sourceId], cancellationToken);
        await write.CommitAsync(cancellationToken);
        return new SweepRun(collectionId, sourceId, run, this);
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
        await using (var read = await OpenReadAsync(cancellationToken))
        {
            last = await read.Connection.ScalarAsync<long?>(
                $"SELECT last_run FROM {_t.SweepRuns} WHERE collection_id = $1 AND source_id = $2", [collectionId, sourceId], cancellationToken);
        }
        return last == runId
            ? new SweepRun(collectionId, sourceId, runId, this)
            : await BeginRunCoreAsync(collectionId, sourceId, cancellationToken);
    }

    /// <inheritdoc/>
    protected override async ValueTask MarkSeenCoreAsync(SweepRun run, IReadOnlyCollection<string> keys, CancellationToken cancellationToken)
    {
        EnsureOwnRun(run);
        await using var write = await BeginWriteAsync(run.CollectionId, cancellationToken);
        await write.Connection.ExecuteAsync(
            $"UPDATE {_t.Documents} SET seen_run = $3 WHERE collection_id = $1 AND source_id = $2 AND seen_run < $3 " +
            "AND key_hash IN (SELECT unnest($4))",
            [run.CollectionId, run.SourceId, run.RunId, keys.Select(Sql.KeyHash).ToArray()], cancellationToken);
        await write.CommitAsync(cancellationToken);
    }

    /// <inheritdoc/>
    protected override async ValueTask<int> RemoveUnseenCoreAsync(SweepRun run, CancellationToken cancellationToken)
    {
        EnsureOwnRun(run);
        await using var write = await BeginWriteAsync(run.CollectionId, cancellationToken);
        var removed = await DeleteDocumentsWhereAsync(
            write, "collection_id = $1 AND source_id = $2 AND seen_run < $3", [run.CollectionId, run.SourceId, run.RunId],
            cancellationToken);
        if (removed > 0)
        {
            await write.Facts.BumpGenerationAsync(run.CollectionId, cancellationToken);
        }
        await write.CommitAsync(cancellationToken);
        return removed;
    }

    /// <inheritdoc/>
    protected override async ValueTask<StoreStatistics> GetStatisticsCoreAsync(string collectionId, CancellationToken cancellationToken)
    {
        await using var read = await OpenReadAsync(cancellationToken);
        await using var command = read.Connection.Command(
            $"""
            SELECT (SELECT count(*) FROM {_t.Documents} WHERE collection_id = $1), c.count, e.count, c.bytes + e.bytes
            FROM (
                SELECT count(*), coalesce(sum(octet_length(c.text) + coalesce(octet_length(c.search_text), 0)), 0)::bigint AS bytes
                FROM {_t.Chunks} c JOIN {_t.Documents} d ON d.id = c.document_id WHERE d.collection_id = $1) c,
            (
                SELECT count(*), coalesce(sum(e.dimensions::bigint * 4), 0)::bigint AS bytes
                FROM {_t.Embeddings} e JOIN {_t.Chunks} c ON c.id = e.chunk_id JOIN {_t.Documents} d ON d.id = c.document_id
                WHERE d.collection_id = $1) e
            """,
            collectionId);
        var statistics = (await ReadListAsync(
            command, static r => new StoreStatistics(r.GetInt64(0), r.GetInt64(1), r.GetInt64(2), r.GetInt64(3)), cancellationToken)).Single();
        return statistics with { Facts = await CountFactsAsync(read.Connection, collectionId, cancellationToken) };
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
            await using var write = await BeginDocumentWriteAsync([document], cancellationToken);
            var documentId = await new DocumentWriter(this, write).WriteAsync(document, cancellationToken);
            await using var ids = write.Connection.Command($"SELECT ordinal, id FROM {_t.Chunks} WHERE document_id = $1", documentId);
            var chunkIds = (await ReadListAsync(ids, static r => (Ordinal: r.GetInt32(0), Id: r.GetInt64(1)), cancellationToken))
                .ToDictionary(row => row.Ordinal, row => row.Id);
            var modelIds = new Dictionary<string, int>(StringComparer.Ordinal);
            bool IsUsable(ExportedVector vector) => chunkIds.ContainsKey(vector.ChunkOrdinal) && !vector.Vector.IsEmpty
                && !string.IsNullOrEmpty(vector.Model) && IsStorable(vector.Vector.Span);
            var usable = exported.Vectors.Where(IsUsable).ToArray();
            // By name: the order of the locks (OpenWriteAsync).
            foreach (var model in usable.Select(vector => vector.Model).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
            {
                modelIds[model] = await ModelIdAsync(write.Connection, model, cancellationToken);
            }
            var rows = usable.Select(v => (chunkIds[v.ChunkOrdinal], modelIds[v.Model], v.Vector.ToArray())).ToArray();
            await InsertVectorsAsync(write.Connection, document.CollectionId, rows, cancellationToken);
            await write.Facts.BumpGenerationAsync(document.CollectionId, cancellationToken);
            await write.CommitAsync(cancellationToken);
            vectors += rows.Length;
            documents++;
            collections.Add(document.CollectionId);
        }
        return new ImportResult(documents, vectors, [.. collections], rejected);
    }

    // ---------------------------------------------------------------- graph

    /// <inheritdoc/>
    protected override async ValueTask ReplaceGraphCoreAsync(string collectionId, GraphData graph, CancellationToken cancellationToken)
    {
        // Of several nodes with the same id the last one stays, as in the SQLite store.
        var nodes = graph.Nodes.Reverse().DistinctBy(node => node.Id, StringComparer.Ordinal).ToArray();
        await using var write = await BeginWriteAsync(collectionId, cancellationToken);
        await write.Connection.ExecuteAsync($"DELETE FROM {_t.GraphNodes} WHERE collection_id = $1", [collectionId], cancellationToken);
        await write.Connection.ExecuteAsync($"DELETE FROM {_t.GraphEdges} WHERE collection_id = $1", [collectionId], cancellationToken);
        await write.Connection.ExecuteAsync(
            $"INSERT INTO {_t.GraphNodes}(collection_id, node_id, kind, label, source_id, doc_key) " +
            "SELECT $1, n.* FROM unnest($2, $3, $4, $5, $6) AS n",
            [
                collectionId, nodes.Select(n => Sql.Encode(n.Id)).ToArray(), nodes.Select(n => Sql.Encode(n.Kind)).ToArray(),
                nodes.Select(n => Sql.Encode(n.Label)).ToArray(), nodes.Select(n => n.SourceId).ToArray(),
                nodes.Select(n => n.DocumentKey is null ? null : Sql.Encode(n.DocumentKey)).ToArray(),
            ],
            cancellationToken);
        await write.Connection.ExecuteAsync(
            $"INSERT INTO {_t.GraphEdges}(collection_id, from_id, to_id, kind) " +
            "SELECT $1, a, b, k FROM unnest($2, $3, $4) WITH ORDINALITY AS n(a, b, k, no) ORDER BY no",
            [
                collectionId, graph.Edges.Select(e => Sql.Encode(e.FromId)).ToArray(), graph.Edges.Select(e => Sql.Encode(e.ToId)).ToArray(),
                graph.Edges.Select(e => Sql.Encode(e.Kind)).ToArray(),
            ],
            cancellationToken);
        await write.Facts.BumpGenerationAsync(collectionId, cancellationToken);
        await write.CommitAsync(cancellationToken);
    }

    /// <inheritdoc/>
    protected override async ValueTask<GraphData> GetGraphCoreAsync(string collectionId, CancellationToken cancellationToken)
    {
        await using var read = await OpenReadAsync(cancellationToken);
        // Nodes and edges of one state; a snapshot's connection is in its transaction already.
        await using var transaction = _held is null
            ? await read.Connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, cancellationToken)
            : null;
        await using var nodes = read.Connection.Command(
            $"SELECT node_id, kind, label, source_id, doc_key FROM {_t.GraphNodes} WHERE collection_id = $1 ORDER BY node_id", collectionId);
        await using var edges = read.Connection.Command(
            $"SELECT from_id, to_id, kind FROM {_t.GraphEdges} WHERE collection_id = $1 ORDER BY id", collectionId);
        return new GraphData(
            await ReadListAsync(nodes, static r => new GraphNode(r.GetText(0)!, r.GetText(1)!, r.GetText(2)!)
            {
                SourceId = r.IsDBNull(3) ? null : r.GetGuid(3),
                DocumentKey = r.GetText(4),
            }, cancellationToken),
            await ReadListAsync(edges, static r => new GraphEdge(r.GetText(0)!, r.GetText(1)!, r.GetText(2)!), cancellationToken));
    }

    // ---------------------------------------------------------------- helpers

    /// <summary>
    /// The number of a model; a new one is added. Two collections can add the same one at once: the second waits for the transaction of the first.
    /// </summary>
    private async Task<int> ModelIdAsync(NpgsqlConnection connection, string model, CancellationToken cancellationToken)
    {
        object[] name = [Sql.Encode(model)];
        var id = await connection.ScalarAsync<int>($"SELECT id FROM {_t.Models} WHERE name = $1", name, cancellationToken);
        if (id == 0)
        {
            await connection.ExecuteAsync($"INSERT INTO {_t.Models}(name) VALUES ($1) ON CONFLICT (name) DO NOTHING", name, cancellationToken);
            id = await connection.ScalarAsync<int>($"SELECT id FROM {_t.Models} WHERE name = $1", name, cancellationToken);
        }
        return id;
    }

    /// <summary>Writes vectors. Chunks deleted in the meantime, or of another collection, are ignored.</summary>
    private async Task InsertVectorsAsync(
        NpgsqlConnection connection, string collectionId, IReadOnlyList<(long ChunkId, int ModelId, float[] Vector)> rows,
        CancellationToken cancellationToken)
    {
        foreach (var group in rows.Chunk(200))
        {
            await using var batch = new NpgsqlBatch(connection);
            foreach (var (chunkId, modelId, vector) in group)
            {
                var command = new NpgsqlBatchCommand(
                    $"INSERT INTO {_t.Embeddings}(chunk_id, model_id, dimensions, embedding) SELECT c.id, $2, $3, $4::{_vector!.Type} " +
                    $"FROM {_t.Chunks} c JOIN {_t.Documents} d ON d.id = c.document_id WHERE c.id = $1 AND d.collection_id = $5 " +
                    "ON CONFLICT (chunk_id, model_id) DO UPDATE SET dimensions = excluded.dimensions, embedding = excluded.embedding");
                command.Parameters.Add([chunkId, modelId, vector.Length, vector, collectionId]);
                batch.BatchCommands.Add(command);
            }
            await batch.ExecuteNonQueryAsync(cancellationToken);
        }
    }

    private async Task<IReadOnlyList<ExportedVector>> ReadDocumentVectorsAsync(long documentId, CancellationToken cancellationToken)
    {
        await using var read = await OpenReadAsync(cancellationToken);
        await using var command = read.Connection.Command(
            $"SELECT c.ordinal, m.name, e.embedding::real[] FROM {_t.Embeddings} e JOIN {_t.Chunks} c ON c.id = e.chunk_id " +
            $"JOIN {_t.Models} m ON m.id = e.model_id WHERE c.document_id = $1 ORDER BY c.ordinal, m.name",
            documentId);
        return await ReadListAsync(
            command, static r => new ExportedVector(r.GetInt32(0), r.GetText(1)!, r.GetFieldValue<float[]>(2)), cancellationToken);
    }

    private void EnsureOwnRun(SweepRun run)
    {
        if (!ReferenceEquals(run.StoreState, this))
        {
            throw new ArgumentException("The sweep run was not started by this store.", nameof(run));
        }
    }

    private static StoredVector ReadVector(NpgsqlDataReader reader) => new(
        reader.GetInt64(0), reader.GetInt64(1), reader.GetGuid(2), reader.GetString(3), reader.GetText(4), reader.GetFieldValue<float[]>(5));
}
