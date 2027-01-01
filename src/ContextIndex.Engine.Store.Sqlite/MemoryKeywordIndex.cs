// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Globalization;
using System.Text.Json;
using ContextIndex.Engine.Storage;
using Dapper;
using Microsoft.Data.Sqlite;

namespace ContextIndex.Engine.Store.Sqlite;

/// <summary>
/// The keyword index of a <see cref="SqliteIndexStore"/> in memory: a database without a file, with a full-text table of the same words and
/// tokenizer as an index file, so words, ranking and scores are the same. It follows the index file by itself. Before a search it compares the state of the file with its own;
/// passages are never changed and their ids never used again, so it adds those with a higher id and removes those that are gone.
/// One search or update runs at a time.
/// </summary>
internal sealed class MemoryKeywordIndex(Func<string, string?, string> readText) : IDisposable
{
    /// <summary>Rows looked up at once when a filter needs the kind or the language of a document.</summary>
    private const int BatchSize = 500;

    // "chunks" has the name of the table in the file: the count of passages is asked with the same statement.
    private const string Create =
        "PRAGMA temp_store = MEMORY; " +
        "CREATE TABLE scopes(id INTEGER PRIMARY KEY, collection_id TEXT NOT NULL, source_id TEXT NOT NULL); " +
        "CREATE TABLE chunks(id INTEGER PRIMARY KEY, scope INTEGER NOT NULL); " + SqliteSchema.CreateKeywordIndexWithText;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.General);

    private readonly SemaphoreSlim _gate = new(1, 1);
    private SqliteConnection? _memory;
    private State? _state;
    private bool _disposed;

    /// <summary>The state of the file: every write raises a generation, and the instance id changes when the content was discarded.</summary>
    private sealed record State(string? Instance, long Generations);

    /// <summary>Brings the index to the state of the file.</summary>
    public async Task LoadAsync(SqliteConnection source, CancellationToken cancellationToken) =>
        await RunAsync(source, isHeld: false, mustFollow: true, (_, _) => Task.FromResult(true), cancellationToken);

    /// <summary>
    /// The hits of a query, best first; null when the index is ahead of <paramref name="source"/> or belongs to other content, and
    /// <paramref name="mustFollow"/> is false.
    /// </summary>
    /// <param name="source">A connection to the index file.</param>
    /// <param name="isHeld">Whether the connection is inside the read transaction of a snapshot.</param>
    /// <param name="mustFollow">Whether the index may be built again for the state of the source.</param>
    /// <param name="query">The filter and the limit.</param>
    /// <param name="choosePhrases">Chooses the phrases to search, with a connection that has the tables <c>chunks</c> and <c>chunks_fts</c>.</param>
    /// <param name="cancellationToken">Cancels the search.</param>
    public Task<List<KeywordHit>?> SearchAsync(
        SqliteConnection source, bool isHeld, bool mustFollow, KeywordQuery query,
        Func<SqliteConnection, Task<IReadOnlyList<string>>> choosePhrases, CancellationToken cancellationToken) =>
        RunAsync(source, isHeld, mustFollow, async (memory, transaction) =>
        {
            var phrases = await choosePhrases(memory);
            return await RankAsync(memory, source, transaction, query, phrases, cancellationToken);
        }, cancellationToken);

    /// <summary>Releases the memory. The caller makes sure that no search runs or follows.</summary>
    public void Dispose()
    {
        _gate.Wait();
        try
        {
            _disposed = true;
            Forget();
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<T?> RunAsync<T>(
        SqliteConnection source, bool isHeld, bool mustFollow, Func<SqliteConnection, SqliteTransaction?, Task<T>> use,
        CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            // Behind the gate: the state read here is never older than the one the index already has.
            await using var transaction = isHeld ? null : source.BeginTransaction(deferred: true);
            var state = await ReadStateAsync(source, transaction, cancellationToken);
            if (state != _state)
            {
                if (!mustFollow && _state is not null && (_state.Instance != state.Instance || _state.Generations > state.Generations))
                {
                    return default;
                }
                // SQLite works on the calling thread, and a first build takes seconds.
                await Task.Run(() => FollowAsync(source, transaction, state, cancellationToken), cancellationToken);
            }
            return await use(_memory!, transaction);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static async Task<State> ReadStateAsync(SqliteConnection source, SqliteTransaction? transaction, CancellationToken cancellationToken)
    {
        var (instance, generations) = await SqliteFailures.StoredAsync(source.QuerySingleAsync<(string? Instance, long Generations)>(
            new CommandDefinition(
                "SELECT (SELECT value FROM store_props WHERE name = @name), IFNULL((SELECT SUM(generation) FROM generations), 0);",
                new { name = SqliteSchema.InstanceProperty }, transaction, cancellationToken: cancellationToken)));
        return new State(instance, generations);
    }

    private async Task FollowAsync(SqliteConnection source, SqliteTransaction? sourceTransaction, State state, CancellationToken cancellationToken)
    {
        if (_state is null || _state.Instance != state.Instance || _state.Generations > state.Generations)
        {
            Forget();
            _memory = new SqliteConnection("Data Source=:memory:;Pooling=False");
            await _memory.OpenAsync(cancellationToken);
            await _memory.ExecuteAsync(new CommandDefinition(Create, cancellationToken: cancellationToken));
        }
        // An error or a cancellation leaves the index at its older state.
        await using var transaction = (SqliteTransaction)await _memory!.BeginTransactionAsync(cancellationToken);
        await AddAsync(source, sourceTransaction, transaction, cancellationToken);
        await RemoveAsync(source, sourceTransaction, transaction, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        _state = state;
    }

    private async Task AddAsync(
        SqliteConnection source, SqliteTransaction? sourceTransaction, SqliteTransaction transaction, CancellationToken cancellationToken)
    {
        var scopes = (await _memory!.QueryAsync<(long Id, string Collection, string Source)>(
                "SELECT id, collection_id, source_id FROM scopes;", transaction: transaction))
            .ToDictionary(row => (row.Collection, row.Source), row => row.Id);
        await using var read = Command(source,
            "SELECT c.id, c.text, c.search_text, d.collection_id, d.source_id FROM chunks c JOIN documents d ON d.id = c.document_id " +
            "WHERE c.id > @last ORDER BY c.id;", sourceTransaction);
        read.Parameters.AddWithValue("@last", await LastIdAsync(transaction));
        await using var insert = Command(_memory!,
            "INSERT INTO chunks(id, scope) VALUES(@id, @scope); INSERT INTO chunks_fts(rowid, search_text) VALUES(@id, @text);", transaction);
        var id = insert.Parameters.Add("@id", SqliteType.Integer);
        var scope = insert.Parameters.Add("@scope", SqliteType.Integer);
        var text = insert.Parameters.Add("@text", SqliteType.Text);
        await using var reader = await read.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var row = SqliteFailures.Stored(reader, static reader => (
                Id: reader.GetInt64(0), Text: reader.GetString(1), SearchText: reader.IsDBNull(2) ? null : reader.GetString(2),
                Collection: reader.GetString(3), Source: reader.GetString(4)));
            if (!scopes.TryGetValue((row.Collection, row.Source), out var scopeId))
            {
                scopeId = await _memory!.ExecuteScalarAsync<long>(
                    "INSERT INTO scopes(collection_id, source_id) VALUES(@Collection, @Source); SELECT last_insert_rowid();",
                    new { row.Collection, row.Source }, transaction);
                scopes[(row.Collection, row.Source)] = scopeId;
            }
            id.Value = row.Id;
            scope.Value = scopeId;
            text.Value = readText(row.Text, row.SearchText);
            await insert.ExecuteNonQueryAsync(cancellationToken);
        }
    }

    private async Task<long> LastIdAsync(SqliteTransaction transaction) =>
        await _memory!.ExecuteScalarAsync<long>("SELECT IFNULL(MAX(id), 0) FROM chunks;", transaction: transaction);

    /// <summary>After <see cref="AddAsync"/> the index has every passage of the file; it has more only when passages were deleted.</summary>
    private async Task RemoveAsync(
        SqliteConnection source, SqliteTransaction? sourceTransaction, SqliteTransaction transaction, CancellationToken cancellationToken)
    {
        // The join, as above: a passage without its document (a damaged file) is not in the index.
        const string stored = "FROM chunks c JOIN documents d ON d.id = c.document_id";
        var expected = await source.ExecuteScalarAsync<long>(new CommandDefinition(
            $"SELECT count(*) {stored};", transaction: sourceTransaction, cancellationToken: cancellationToken));
        if (expected == await _memory!.ExecuteScalarAsync<long>("SELECT count(*) FROM chunks;", transaction: transaction))
        {
            return;
        }
        var kept = new HashSet<long>();
        await using (var ids = Command(source, $"SELECT c.id {stored};", sourceTransaction))
        await using (var reader = await ids.ExecuteReaderAsync(cancellationToken))
        {
            while (await reader.ReadAsync(cancellationToken))
            {
                kept.Add(reader.GetInt64(0));
            }
        }
        var gone = (await _memory!.QueryAsync<long>("SELECT id FROM chunks;", transaction: transaction)).Where(id => !kept.Contains(id)).ToList();
        await using var delete = Command(_memory!, "DELETE FROM chunks_fts WHERE rowid = @id; DELETE FROM chunks WHERE id = @id;", transaction);
        var parameter = delete.Parameters.Add("@id", SqliteType.Integer);
        foreach (var id in gone)
        {
            cancellationToken.ThrowIfCancellationRequested();
            parameter.Value = id;
            await delete.ExecuteNonQueryAsync(cancellationToken);
        }
    }

    /// <summary>
    /// Ranks in memory and reads the documents of the best passages from the file. Collection and source of a passage never change; kind and
    /// language can, so a filter on them is checked in the file.
    /// </summary>
    private static async Task<List<KeywordHit>> RankAsync(
        SqliteConnection memory, SqliteConnection source, SqliteTransaction? transaction, KeywordQuery query, IReadOnlyList<string> phrases,
        CancellationToken cancellationToken)
    {
        var isFiltered = query.Filter.Kinds is not null || query.Filter.Languages is not null || query.Filter.KeyPrefix is not null;
        await using var rank = Command(memory,
            "SELECT c.id, bm25(chunks_fts) AS score FROM chunks_fts JOIN chunks c ON c.id = chunks_fts.rowid JOIN scopes s ON s.id = c.scope " +
            "WHERE chunks_fts MATCH @q AND s.collection_id IN (SELECT value FROM json_each(@collections)) " +
            (query.Filter.SourceIds is null ? "" : "AND s.source_id IN (SELECT value FROM json_each(@sources)) ") +
            "ORDER BY score, c.id" + (isFiltered ? ";" : " LIMIT @n;"));
        rank.Parameters.AddWithValue("@q", string.Join(" OR ", phrases));
        rank.Parameters.AddWithValue("@collections", JsonSerializer.Serialize(query.Filter.CollectionIds, Json));
        rank.Parameters.AddWithValue("@sources", JsonSerializer.Serialize(
            query.Filter.SourceIds?.Select(id => id.ToString("D", CultureInfo.InvariantCulture)) ?? [], Json));
        rank.Parameters.AddWithValue("@n", query.Limit);

        var hits = new List<KeywordHit>();
        var batch = new List<(long Id, double Score)>();
        await using var ranked = await rank.ExecuteReaderAsync(cancellationToken);
        var hasMore = true;
        while (hasMore && hits.Count < query.Limit)
        {
            batch.Clear();
            while (batch.Count < BatchSize && (hasMore = await ranked.ReadAsync(cancellationToken)))
            {
                batch.Add((ranked.GetInt64(0), ranked.GetDouble(1)));
            }
            var found = await ReadDocumentsAsync(source, transaction, query.Filter, batch.Select(row => row.Id), cancellationToken);
            foreach (var (id, score) in batch)
            {
                if (hits.Count < query.Limit && found.TryGetValue(id, out var hit))
                {
                    hits.Add(hit with { Score = -score });
                }
            }
        }
        return hits;
    }

    private static async Task<Dictionary<long, KeywordHit>> ReadDocumentsAsync(
        SqliteConnection source, SqliteTransaction? transaction, SearchFilter filter, IEnumerable<long> chunkIds, CancellationToken cancellationToken)
    {
        await using var command = Command(source,
            "SELECT c.id, c.document_id, d.source_id, d.doc_key, d.kind FROM chunks c JOIN documents d ON d.id = c.document_id " +
            "WHERE c.id IN (SELECT value FROM json_each(@ids))" +
            (filter.Kinds is null ? "" : " AND d.kind IN (SELECT value FROM json_each(@kinds))") +
            (filter.Languages is null ? "" : " AND d.language IN (SELECT value FROM json_each(@languages))") +
            (filter.KeyPrefix is null ? "" : " AND substr(d.doc_key, 1, length(@keyPrefix)) = @keyPrefix" +
                (filter.KeyPrefixRecursive ? "" : " AND instr(substr(d.doc_key, length(@keyPrefix) + 1), '/') = 0")) + ";", transaction);
        command.Parameters.AddWithValue("@keyPrefix", filter.KeyPrefix ?? "");
        command.Parameters.AddWithValue("@ids", JsonSerializer.Serialize(chunkIds, Json));
        command.Parameters.AddWithValue("@kinds", JsonSerializer.Serialize(filter.Kinds ?? [], Json));
        command.Parameters.AddWithValue("@languages", JsonSerializer.Serialize(filter.Languages ?? [], Json));
        var found = new Dictionary<long, KeywordHit>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var hit = SqliteFailures.Stored(reader, static reader => new KeywordHit(
                reader.GetInt64(0), reader.GetInt64(1), Guid.ParseExact(reader.GetString(2), "D"), reader.GetString(3), reader.GetString(4), 0));
            found[hit.ChunkId] = hit;
        }
        return found;
    }

    private void Forget()
    {
        _memory?.Dispose();
        _memory = null;
        _state = null;
    }

    private static SqliteCommand Command(SqliteConnection connection, string sql, SqliteTransaction? transaction = null)
    {
        var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Transaction = transaction;
        return command;
    }
}
