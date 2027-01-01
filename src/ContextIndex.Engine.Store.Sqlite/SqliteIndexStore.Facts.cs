// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Globalization;
using System.Text;
using System.Text.Json;
using ContextIndex.Engine.Events;
using ContextIndex.Engine.Facts;
using ContextIndex.Engine.Storage;
using Dapper;
using Microsoft.Data.Sqlite;

namespace ContextIndex.Engine.Store.Sqlite;

/// <summary>What documents state. <see cref="SqliteFactSchema"/> has the tables.</summary>
public sealed partial class SqliteIndexStore
{
    private const string FactColumns =
        "f.kind, f.fact_key, f.target, f.name, f.parent, f.certainty, f.ordinal, f.line_start, f.line_end, f.page, f.attributes, " +
        "f.link_collection, f.link_key, f.link_state";

    // Set by OpenCoreAsync: whether this store may create the tables of the facts.
    private bool _mayUpgrade;

    /// <summary>Receives <see cref="FactSetsDiscarded"/>; null: no events.</summary>
    public IEngineEventSink? Events { get; init; }

    // ---------------------------------------------------------------- write

    /// <inheritdoc/>
    protected override async ValueTask<FactWriteResult> ReplaceFactSetsCoreAsync(
        string collectionId, IReadOnlyList<FactSetWrite> writes, CancellationToken cancellationToken)
    {
        var (connection, transaction, facts) = await BeginWriteAsync(cancellationToken);
        await using (connection)
        await using (transaction)
        await using (facts)
        {
            await facts.RequireAsync(cancellationToken);
            await facts.SynchronizeAsync(collectionId);
            await using var find = Command(connection,
                "SELECT id, content_hash FROM documents WHERE collection_id = @c AND source_id = @s AND doc_key = @k;", transaction);
            find.Parameters.AddWithValue("@c", collectionId);
            var source = find.Parameters.Add("@s", SqliteType.Text);
            var key = find.Parameters.Add("@k", SqliteType.Text);
            var written = 0;
            var rejected = new List<DocumentRejection>();
            foreach (var write in writes)
            {
                cancellationToken.ThrowIfCancellationRequested();
                source.Value = SourceText(write.SourceId);
                key.Value = write.Key;
                long? documentId = null;
                await using (var reader = await find.ExecuteReaderAsync(cancellationToken))
                {
                    if (await reader.ReadAsync(cancellationToken) && reader.GetString(1) == write.ContentHash)
                    {
                        documentId = reader.GetInt64(0);
                    }
                }
                if (documentId is null)
                {
                    rejected.Add(new DocumentRejection(
                        collectionId, write.SourceId, write.Key, new EngineMessage(EngineMessageCodes.FactsOutdated)));
                    continue;
                }
                await facts.ReplaceAsync(documentId.Value, write.Set, cancellationToken);
                written++;
            }
            if (written > 0)
            {
                await facts.BumpGenerationAsync(collectionId);
                await facts.CommitAsync(cancellationToken);
            }
            return new FactWriteResult(written, rejected);
        }
    }

    /// <inheritdoc/>
    protected override async ValueTask<int> DeleteFactSetsCoreAsync(string collectionId, string producer, CancellationToken cancellationToken)
    {
        var (connection, transaction, facts) = await BeginWriteAsync(cancellationToken);
        await using (connection)
        await using (transaction)
        await using (facts)
        {
            if (!await facts.PrepareChangeAsync(collectionId))
            {
                return 0;
            }
            var deleted = await FactWriter.DeleteSetsAsync(connection, transaction,
                "producer = @p AND document_id IN (SELECT id FROM documents WHERE collection_id = @c)", new { p = producer, c = collectionId });
            if (deleted > 0)
            {
                await facts.BumpGenerationAsync(collectionId);
                await facts.CommitAsync(cancellationToken);
            }
            return deleted;
        }
    }

    /// <inheritdoc/>
    protected override async ValueTask<int> SetFactLinksCoreAsync(
        string collectionId, IReadOnlyList<FactLinkUpdate> updates, CancellationToken cancellationToken)
    {
        var (connection, transaction, facts) = await BeginWriteAsync(cancellationToken);
        await using (connection)
        await using (transaction)
        await using (facts)
        {
            if (!await facts.PrepareChangeAsync(collectionId))
            {
                return 0;
            }
            await using var command = Command(connection,
                "UPDATE facts SET link_collection = @lc, link_key = @lk, link_state = @ls WHERE id = @id AND target IS NOT NULL " +
                "AND EXISTS (SELECT 1 FROM documents d WHERE d.id = facts.document_id AND d.collection_id = @c);", transaction);
            command.Parameters.AddWithValue("@c", collectionId);
            var id = command.Parameters.Add("@id", SqliteType.Integer);
            var linkCollection = command.Parameters.Add("@lc", SqliteType.Text);
            var linkKey = command.Parameters.Add("@lk", SqliteType.Text);
            var linkState = command.Parameters.Add("@ls", SqliteType.Text);
            var updated = 0;
            foreach (var update in updates)
            {
                cancellationToken.ThrowIfCancellationRequested();
                id.Value = update.FactId;
                linkCollection.Value = (object?)update.Link?.CollectionId ?? DBNull.Value;
                linkKey.Value = (object?)update.Link?.Key ?? DBNull.Value;
                linkState.Value = (object?)update.Link?.State ?? DBNull.Value;
                updated += await command.ExecuteNonQueryAsync(cancellationToken);
            }
            if (updated > 0)
            {
                await facts.BumpGenerationAsync(collectionId);
                await facts.CommitAsync(cancellationToken);
            }
            return updated;
        }
    }

    // ---------------------------------------------------------------- read

    /// <inheritdoc/>
    protected override async ValueTask<IReadOnlyList<FactSetState>> GetFactSetStatesCoreAsync(
        string collectionId, Guid sourceId, CancellationToken cancellationToken)
    {
        await using var lease = await OpenReadAsync(cancellationToken);
        var connection = lease.Connection;
        if (!await HasFactsAsync(connection, cancellationToken))
        {
            return [];
        }
        await using var command = Command(connection,
            "SELECT d.doc_key, s.producer, s.version, s.problem FROM documents d CROSS JOIN fact_sets s ON s.document_id = d.id " +
            $"WHERE d.collection_id = @c AND d.source_id = @s AND d.collection_id IN ({SqliteFactSchema.CurrentCollections}) " +
            "ORDER BY d.id, s.producer;");
        command.Parameters.AddWithValue("@c", collectionId);
        command.Parameters.AddWithValue("@s", SourceText(sourceId));
        var states = new List<FactSetState>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            states.Add(SqliteFailures.Stored(reader, static reader => new FactSetState(
                TextAt(reader, 0), TextAt(reader, 1), TextAt(reader, 2), ReadProblem(reader, 3)?.Code)));
        }
        return states;
    }

    /// <inheritdoc/>
    protected override async ValueTask<PendingFactPage> GetPendingFactsPageCoreAsync(
        string collectionId, string producer, string version, long? afterDocumentId, int limit, CancellationToken cancellationToken)
    {
        await using var lease = await OpenReadAsync(cancellationToken);
        var connection = lease.Connection;
        var condition = await HasFactsAsync(connection, cancellationToken)
            ? $"AND (@c NOT IN ({SqliteFactSchema.CurrentCollections}) OR NOT EXISTS (" +
                "SELECT 1 FROM fact_sets s WHERE s.document_id = d.id AND s.producer = @p AND s.version = @v)) "
            : "";
        await using var command = Command(connection,
            "SELECT d.id, d.source_id, d.doc_key, d.kind, d.content_hash FROM documents d WHERE d.collection_id = @c AND d.id > @after " +
            condition + "ORDER BY d.id LIMIT @n;");
        command.Parameters.AddWithValue("@c", collectionId);
        command.Parameters.AddWithValue("@p", producer);
        command.Parameters.AddWithValue("@v", version);
        command.Parameters.AddWithValue("@after", afterDocumentId ?? 0);
        command.Parameters.AddWithValue("@n", limit + 1);
        var items = new List<PendingFactDocument>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            items.Add(SqliteFailures.Stored(reader, static reader => new PendingFactDocument(
                reader.GetInt64(0), ParseSource(reader.GetString(1)), reader.GetString(2), reader.GetString(3), reader.GetString(4))));
        }
        if (items.Count > limit)
        {
            items.RemoveAt(items.Count - 1);
            return new PendingFactPage(items, items[^1].DocumentId);
        }
        return new PendingFactPage(items, null);
    }

    /// <inheritdoc/>
    protected override async ValueTask<FactPage> FindFactsCoreAsync(FactQuery query, CancellationToken cancellationToken)
    {
        await using var lease = await OpenReadAsync(cancellationToken);
        var connection = lease.Connection;
        if (!await HasFactsAsync(connection, cancellationToken))
        {
            return new FactPage([], null);
        }
        await using var command = FactQueryCommand(connection, query);
        var scope = (query.LinkScope ?? query.Filter.CollectionIds).ToHashSet(StringComparer.Ordinal);
        var items = new List<StoredFact>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            items.Add(SqliteFailures.Stored(reader, reader =>
            {
                var fact = ReadFact(reader, 5);
                var isHidden = fact.Link?.CollectionId is { } linked && !scope.Contains(linked);
                return new StoredFact(
                    reader.GetInt64(0), TextAt(reader, 1), ParseSource(TextAt(reader, 2)), TextAt(reader, 3), TextAt(reader, 4),
                    isHidden ? fact with { Link = null } : fact)
                {
                    IsLinkHidden = isHidden,
                };
            }));
        }
        if (items.Count > query.Limit)
        {
            items.RemoveAt(items.Count - 1);
            return new FactPage(items, items[^1].Id);
        }
        return new FactPage(items, null);
    }

    /// <summary>
    /// The statement of a query. CROSS JOIN keeps the facts first: SQLite then finds them by an index on the key, target, name or parent, or reads
    /// them in the order of their ids until the page is full. Facts and the check of their collections come from one state of the file.
    /// </summary>
    internal static SqliteCommand FactQueryCommand(SqliteConnection connection, FactQuery query)
    {
        var command = Command(connection, string.Empty);
        // A single value as "=": the rows of one key then come in the order of their ids, without sorting all of them for every page.
        string In(string column, string name, IReadOnlyCollection<string> values)
        {
            command.Parameters.AddWithValue(name, values.Count == 1 ? values.First() : JsonSerializer.Serialize(values, Json));
            return values.Count == 1 ? $"{column} = {name}" : $"{column} IN (SELECT value FROM json_each({name}))";
        }

        var sql = new StringBuilder(
            $"SELECT f.id, d.collection_id, d.source_id, d.doc_key, s.producer, {FactColumns} " +
            "FROM facts f CROSS JOIN fact_sets s ON s.id = f.set_id CROSS JOIN documents d ON d.id = f.document_id " +
            $"WHERE f.id > @after AND d.collection_id IN ({SqliteFactSchema.CurrentCollections})");
        command.Parameters.AddWithValue("@after", query.AfterId ?? 0);
        void And(string condition) => sql.Append(" AND ").Append(condition);

        And(In("d.collection_id", "@collections", query.Filter.CollectionIds));
        if (query.Filter.SourceIds is { } sources)
        {
            And(In("d.source_id", "@sources", [.. sources.Select(SourceText)]));
        }
        if (query.Filter.Kinds is { } documentKinds)
        {
            And(In("d.kind", "@documentKinds", [.. documentKinds]));
        }
        if (query.Filter.KeyPrefix is { } keyPrefix)
        {
            And("substr(d.doc_key, 1, length(@keyPrefix)) = @keyPrefix");
            if (!query.Filter.KeyPrefixRecursive)
            {
                And("instr(substr(d.doc_key, length(@keyPrefix) + 1), '/') = 0");
            }
            command.Parameters.AddWithValue("@keyPrefix", keyPrefix);
        }
        if (query.Filter.Languages is { } languages)
        {
            And(In("d.language", "@languages", [.. languages]));
        }
        if (query.Kinds is { } kinds)
        {
            And(In("f.kind", "@kinds", [.. kinds]));
        }
        if (query.Producers is { } producers)
        {
            And(In("s.producer", "@producers", [.. producers]));
        }
        if (query.Shape != FactShape.All)
        {
            And(query.Shape == FactShape.Relations ? "f.target IS NOT NULL" : "f.target IS NULL");
        }
        if (query.Keys is { } keys)
        {
            And(In("f.fact_key", "@keys", [.. keys]));
        }
        // A link that leads out of the scope matches nothing, or the answer would tell where it leads.
        var isVisible = $"(f.link_collection IS NULL OR {In("f.link_collection", "@scope", [.. query.LinkScope ?? query.Filter.CollectionIds])})";
        if (query.Targets is { } targets)
        {
            And($"({In("f.target", "@targets", [.. targets])} OR ({In("f.link_key", "@linkKeys", [.. targets])} AND {isVisible}))");
        }
        if (query.LinkedCollectionIds is { } linked)
        {
            And($"(f.link_key IS NOT NULL OR f.link_collection IS NOT NULL) AND {isVisible}");
            And(In("IFNULL(f.link_collection, d.collection_id)", "@linked", [.. linked]));
        }
        if (query.Unlinked)
        {
            And("f.target IS NOT NULL AND f.link_state IS NULL");
        }
        if (query.Parent is not null)
        {
            And("f.parent = @parent");
            command.Parameters.AddWithValue("@parent", query.Parent);
        }
        if (FoldedName(query) is { } name)
        {
            command.Parameters.AddWithValue("@name", name);
            switch (query.NameMatch)
            {
                case FactNameMatch.Contains:
                    And("instr(f.name_folded, @name) > 0");
                    break;
                case FactNameMatch.Prefix:
                    And("f.name_folded >= @name");
                    if (AfterPrefix(name) is { } end)
                    {
                        And("f.name_folded < @nameEnd");
                        command.Parameters.AddWithValue("@nameEnd", end);
                    }
                    break;
                default:
                    And("f.name_folded = @name");
                    break;
            }
        }
        if (query.Document is { } document)
        {
            And("f.set_id IN (SELECT s1.id FROM documents d1 CROSS JOIN fact_sets s1 ON s1.document_id = d1.id " +
                "WHERE d1.collection_id = @dc AND d1.source_id = @ds AND d1.doc_key = @dk)");
            command.Parameters.AddWithValue("@dc", document.CollectionId);
            command.Parameters.AddWithValue("@ds", SourceText(document.SourceId));
            command.Parameters.AddWithValue("@dk", document.Key);
        }
        if (query.MinCertainty > 0)
        {
            And("f.certainty >= @certainty");
            command.Parameters.AddWithValue("@certainty", query.MinCertainty);
        }
        command.Parameters.AddWithValue("@n", query.Limit + 1);
        command.CommandText = sql.Append(" ORDER BY f.id LIMIT @n;").ToString();
        return command;
    }

    /// <summary>
    /// The first text after all texts with this beginning, in the order of code points (that of BINARY); null when there is none.
    /// </summary>
    private static string? AfterPrefix(string prefix)
    {
        var runes = prefix.EnumerateRunes().ToList();
        while (runes.Count > 0 && runes[^1].Value == 0x10FFFF)
        {
            runes.RemoveAt(runes.Count - 1);
        }
        if (runes.Count == 0)
        {
            return null;
        }
        var last = runes[^1].Value;
        runes[^1] = new Rune(last == 0xD7FF ? 0xE000 : last + 1);
        return string.Concat(runes);
    }

    /// <summary>The sets of one document with their links, for an export; null: none.</summary>
    private async Task<IReadOnlyList<FactSet>?> ReadDocumentFactSetsAsync(long documentId, CancellationToken cancellationToken)
    {
        await using var lease = await OpenReadAsync(cancellationToken);
        var connection = lease.Connection;
        if (await SqliteFactSchema.ReadLayoutAsync(connection, null, cancellationToken) != FactLayout.Current)
        {
            return null;
        }
        // One statement: the sets and their facts are of one state. A set without facts gives one row with a null fact.
        await using var command = Command(connection,
            $"SELECT s.id, s.producer, s.version, s.problem, f.id, {FactColumns} " +
            "FROM documents d CROSS JOIN fact_sets s ON s.document_id = d.id LEFT JOIN facts f ON f.set_id = s.id " +
            $"WHERE d.id = @d AND d.collection_id IN ({SqliteFactSchema.CurrentCollections}) ORDER BY s.producer, f.id;");
        command.Parameters.AddWithValue("@d", documentId);
        var sets = new List<FactSet>();
        long? current = null;
        List<DocumentFact> facts = [];
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            SqliteFailures.Stored(reader, reader =>
            {
                if (reader.GetInt64(0) != current)
                {
                    current = reader.GetInt64(0);
                    facts = [];
                    sets.Add(new FactSet(TextAt(reader, 1), TextAt(reader, 2), facts) { Problem = ReadProblem(reader, 3) });
                }
                if (!reader.IsDBNull(4))
                {
                    facts.Add(ReadFact(reader, 5));
                }
                return true;
            });
        }
        return sets.Count == 0 ? null : sets;
    }

    /// <summary>The number of facts of a collection; null when a newer engine keeps them.</summary>
    private static async Task<long?> CountFactsAsync(SqliteConnection connection, string collectionId, CancellationToken cancellationToken) =>
        await SqliteFactSchema.ReadLayoutAsync(connection, null, cancellationToken) switch
        {
            FactLayout.Newer => null,
            FactLayout.Current => await connection.ExecuteScalarAsync<long>(new CommandDefinition(
                "SELECT IFNULL(SUM(s.fact_count), 0) FROM documents d CROSS JOIN fact_sets s ON s.document_id = d.id " +
                $"WHERE d.collection_id = @collectionId AND d.collection_id IN ({SqliteFactSchema.CurrentCollections});",
                new { collectionId }, cancellationToken: cancellationToken)),
            _ => 0,
        };

    /// <summary>Whether there are facts to read. Those of a newer engine are an error: "no facts" would be a wrong answer.</summary>
    private static async Task<bool> HasFactsAsync(SqliteConnection connection, CancellationToken cancellationToken) =>
        await SqliteFactSchema.ReadLayoutAsync(connection, null, cancellationToken) switch
        {
            FactLayout.Newer => throw new StoreUnavailableException(new EngineMessage(EngineMessageCodes.StoreSchemaNewer)),
            var layout => layout == FactLayout.Current,
        };

    // ---------------------------------------------------------------- row readers

    private static DocumentFact ReadFact(SqliteDataReader reader, int first) => new(TextAt(reader, first), TextAt(reader, first + 1))
    {
        Target = OptionalTextAt(reader, first + 2),
        Name = OptionalTextAt(reader, first + 3),
        Parent = OptionalTextAt(reader, first + 4),
        Certainty = NumberAt(reader, first + 5) ?? throw SqliteFailures.Damaged(),
        PassageOrdinal = NumberAt(reader, first + 6),
        Lines = NumberAt(reader, first + 7) is { } start && NumberAt(reader, first + 8) is { } end ? new LineRange(start, end) : null,
        Page = NumberAt(reader, first + 9),
        Attributes = OptionalTextAt(reader, first + 10) is { } attributes
            ? new Dictionary<string, string>(
                JsonSerializer.Deserialize<Dictionary<string, string>>(attributes, Json) ?? throw SqliteFailures.Damaged(), StringComparer.Ordinal)
            : null,
        Link = OptionalTextAt(reader, first + 13) is { } state
            ? new FactLink(state) { CollectionId = OptionalTextAt(reader, first + 11), Key = OptionalTextAt(reader, first + 12) }
            : null,
    };

    private static EngineMessage? ReadProblem(SqliteDataReader reader, int column) =>
        OptionalTextAt(reader, column) is { } json
            ? JsonSerializer.Deserialize<StoredProblem>(json, Json) is { Code: { } code } problem
                ? new EngineMessage(code, problem.Args)
                : throw SqliteFailures.Damaged()
            : null;

    // SQLite converts a value of another type without an error, for example a text to the number 0. Here it is a damaged row.
    private static string TextAt(SqliteDataReader reader, int column) =>
        OptionalTextAt(reader, column) ?? throw SqliteFailures.Damaged();

    private static string? OptionalTextAt(SqliteDataReader reader, int column) =>
        reader.IsDBNull(column) ? null : reader.GetFieldType(column) == typeof(string) ? reader.GetString(column) : throw SqliteFailures.Damaged();

    private static int? NumberAt(SqliteDataReader reader, int column) =>
        reader.IsDBNull(column)
            ? null
            : reader.GetFieldType(column) == typeof(long) ? checked((int)reader.GetInt64(column)) : throw SqliteFailures.Damaged();

    /// <summary>The form of <see cref="FactSet.Problem"/> in the file.</summary>
    private sealed record StoredProblem(string? Code, Dictionary<string, string>? Args);

    /// <summary>
    /// The facts in one write transaction. Every write goes through it, also one without facts: it keeps <c>fact_state</c> in step with the
    /// generation, and discards the facts of a collection that another engine wrote to.
    /// </summary>
    private sealed class FactWriter : IAsyncDisposable
    {
        private readonly SqliteIndexStore _store;
        private readonly SqliteConnection _connection;
        private readonly SqliteTransaction _transaction;
        private readonly HashSet<string> _synchronized = new(StringComparer.Ordinal);
        private readonly HashSet<FactDiscardReason> _discarded = [];
        private FactLayout _layout;
        private SqliteCommand? _insert;

        private FactWriter(SqliteIndexStore store, SqliteConnection connection, SqliteTransaction transaction, FactLayout layout)
        {
            _store = store;
            _connection = connection;
            _transaction = transaction;
            _layout = layout;
        }

        /// <summary>Whether the file has tables this engine can write to.</summary>
        private bool HasTables => _layout == FactLayout.Current;

        public static async Task<FactWriter> BeginAsync(
            SqliteIndexStore store, SqliteConnection connection, SqliteTransaction transaction, CancellationToken cancellationToken) =>
            new(store, connection, transaction, await SqliteFactSchema.ReadLayoutAsync(connection, transaction, cancellationToken));

        /// <summary>Creates the tables when they are missing or outdated and this store may do so.</summary>
        public async Task RequireAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_layout == FactLayout.Current)
            {
                return;
            }
            if (_layout == FactLayout.Newer)
            {
                throw new StoreUnavailableException(new EngineMessage(EngineMessageCodes.StoreSchemaNewer));
            }
            if (!_store._mayUpgrade)
            {
                throw new StoreUnavailableException(new EngineMessage(
                    _layout == FactLayout.None ? EngineMessageCodes.StoreSchemaMissing : EngineMessageCodes.StoreSchemaOutdated));
            }
            await SqliteFactSchema.RecreateAsync(_connection, _transaction);
            if (_layout == FactLayout.Outdated)
            {
                _discarded.Add(FactDiscardReason.LayoutOutdated);
            }
            _layout = FactLayout.Current;
        }

        /// <summary>Before a change of stored facts: false when there are none.</summary>
        public async Task<bool> PrepareChangeAsync(string collectionId)
        {
            if (_layout == FactLayout.Newer)
            {
                throw new StoreUnavailableException(new EngineMessage(EngineMessageCodes.StoreSchemaNewer));
            }
            await SynchronizeAsync(collectionId);
            return HasTables;
        }

        /// <summary>
        /// Discards the facts of the collection when an engine without facts wrote to it since the last write that recorded its generation.
        /// Before any fact is written, or it would go too.
        /// </summary>
        public async Task SynchronizeAsync(string collectionId)
        {
            if (!HasTables || !_synchronized.Add(collectionId))
            {
                return;
            }
            var (state, generation) = await _connection.QuerySingleAsync<(long? State, long Generation)>(
                "SELECT (SELECT generation FROM fact_state WHERE collection_id = @collectionId), " +
                "IFNULL((SELECT generation FROM generations WHERE collection_id = @collectionId), 0);", new { collectionId }, _transaction);
            if (state == generation)
            {
                return;
            }
            var discarded = await DeleteSetsAsync(
                _connection, _transaction, "document_id IN (SELECT id FROM documents WHERE collection_id = @collectionId)", new { collectionId });
            if (state is not null)
            {
                // Documents the other engine deleted. Without a recorded generation there were no facts, so there is nothing to look for.
                discarded += await DeleteSetsAsync(
                    _connection, _transaction, "NOT EXISTS (SELECT 1 FROM documents d WHERE d.id = fact_sets.document_id)", new { });
            }
            if (discarded > 0)
            {
                _discarded.Add(FactDiscardReason.WrittenByOtherEngine);
            }
            await WriteStateAsync(collectionId, generation);
        }

        /// <summary>Raises the generation of the collection. The last step of every write.</summary>
        public async Task BumpGenerationAsync(string collectionId)
        {
            await SynchronizeAsync(collectionId);
            var generation = await _connection.ExecuteScalarAsync<long>(
                "INSERT INTO generations(collection_id, generation) VALUES(@collectionId, 1) " +
                "ON CONFLICT(collection_id) DO UPDATE SET generation = generation + 1; " +
                "SELECT generation FROM generations WHERE collection_id = @collectionId;",
                new { collectionId }, _transaction);
            if (HasTables)
            {
                await WriteStateAsync(collectionId, generation);
            }
        }

        /// <summary>Raises the generation of all collections. Facts that did not fit before still do not fit.</summary>
        public async Task BumpAllGenerationsAsync()
        {
            if (HasTables)
            {
                await _connection.ExecuteAsync(
                    $"UPDATE fact_state SET generation = generation + 1 WHERE collection_id IN ({SqliteFactSchema.CurrentCollections});",
                    transaction: _transaction);
            }
            await _connection.ExecuteAsync("UPDATE generations SET generation = generation + 1;", transaction: _transaction);
        }

        /// <summary>Deletes all sets of a document.</summary>
        public Task DeleteDocumentAsync(long documentId) => HasTables
            ? DeleteSetsAsync(_connection, _transaction, "document_id = @documentId", new { documentId })
            : Task.CompletedTask;

        /// <summary>Deletes all sets of the documents in <c>temp.doomed</c>.</summary>
        public Task DeleteDoomedAsync() => HasTables
            ? DeleteSetsAsync(_connection, _transaction, "document_id IN (SELECT id FROM temp.doomed)", new { })
            : Task.CompletedTask;

        /// <summary>Replaces the set of one producer. The caller called <see cref="RequireAsync"/> and <see cref="SynchronizeAsync"/>.</summary>
        public async Task ReplaceAsync(long documentId, FactSet set, CancellationToken cancellationToken)
        {
            await DeleteSetsAsync(
                _connection, _transaction, "document_id = @documentId AND producer = @producer", new { documentId, producer = set.Producer });
            var setId = await _connection.ExecuteScalarAsync<long>(
                "INSERT INTO fact_sets(document_id, producer, version, problem, fact_count) VALUES(@documentId, @producer, @version, @problem, @count); " +
                "SELECT last_insert_rowid();",
                new
                {
                    documentId, producer = set.Producer, version = set.Version, count = set.Facts.Count,
                    problem = set.Problem is { } problem
                        ? JsonSerializer.Serialize(new StoredProblem(problem.Code, new Dictionary<string, string>(problem.Args)), Json)
                        : null,
                },
                _transaction);
            var insert = _insert ??= CreateInsert();
            var p = insert.Parameters;
            p["@set"].Value = setId;
            p["@d"].Value = documentId;
            foreach (var fact in set.Facts)
            {
                cancellationToken.ThrowIfCancellationRequested();
                p["@kind"].Value = fact.Kind;
                p["@key"].Value = fact.Key;
                p["@target"].Value = OrNull(fact.Target);
                p["@name"].Value = OrNull(fact.Name);
                p["@folded"].Value = OrNull(FoldedName(fact));
                p["@parent"].Value = OrNull(fact.Parent);
                p["@certainty"].Value = fact.Certainty;
                p["@o"].Value = OrNull(fact.PassageOrdinal);
                p["@ls"].Value = OrNull(fact.Lines?.Start);
                p["@le"].Value = OrNull(fact.Lines?.End);
                p["@p"].Value = OrNull(fact.Page);
                p["@a"].Value = OrNull(fact.Attributes is { Count: > 0 } attributes ? JsonSerializer.Serialize(attributes, Json) : null);
                p["@lc"].Value = OrNull(fact.Link?.CollectionId);
                p["@lk"].Value = OrNull(fact.Link?.Key);
                p["@lst"].Value = OrNull(fact.Link?.State);
                await insert.ExecuteNonQueryAsync(cancellationToken);
            }
        }

        /// <summary>Deletes the sets that match <paramref name="where"/> with their facts. Returns the number of sets.</summary>
        public static async Task<int> DeleteSetsAsync(
            SqliteConnection connection, SqliteTransaction transaction, string where, object parameters)
        {
            await connection.ExecuteAsync(
                $"DELETE FROM facts WHERE set_id IN (SELECT id FROM fact_sets WHERE {where});", parameters, transaction);
            return await connection.ExecuteAsync($"DELETE FROM fact_sets WHERE {where};", parameters, transaction);
        }

        /// <summary>Commits the transaction, then tells the host what was discarded.</summary>
        public async Task CommitAsync(CancellationToken cancellationToken)
        {
            await _transaction.CommitAsync(cancellationToken);
            foreach (var reason in _discarded)
            {
                _store.Events?.Publish(new FactSetsDiscarded(reason));
            }
        }

        public async ValueTask DisposeAsync()
        {
            if (_insert is not null)
            {
                await _insert.DisposeAsync();
            }
        }

        private Task WriteStateAsync(string collectionId, long generation) => _connection.ExecuteAsync(
            "INSERT INTO fact_state(collection_id, generation) VALUES(@collectionId, @generation) " +
            "ON CONFLICT(collection_id) DO UPDATE SET generation = excluded.generation;", new { collectionId, generation }, _transaction);

        private SqliteCommand CreateInsert()
        {
            var insert = Command(_connection,
                "INSERT INTO facts(set_id, document_id, kind, fact_key, target, name, name_folded, parent, certainty, ordinal, line_start, line_end, " +
                "page, attributes, link_collection, link_key, link_state) " +
                "VALUES(@set, @d, @kind, @key, @target, @name, @folded, @parent, @certainty, @o, @ls, @le, @p, @a, @lc, @lk, @lst);", _transaction);
            foreach (var name in new[]
            {
                "@set", "@d", "@kind", "@key", "@target", "@name", "@folded", "@parent", "@certainty", "@o", "@ls", "@le", "@p", "@a", "@lc", "@lk",
                "@lst",
            })
            {
                insert.Parameters.Add(new SqliteParameter { ParameterName = name });
            }
            return insert;
        }

        private static object OrNull(object? value) => value ?? DBNull.Value;
    }
}
