// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Text;
using System.Text.Json;
using ContextIndex.Engine.Events;
using ContextIndex.Engine.Facts;
using ContextIndex.Engine.Storage;
using Npgsql;

namespace ContextIndex.Engine.Store.PostgreSql;

/// <summary>What documents state. <see cref="PostgreSqlFactSchema"/> has the tables.</summary>
public sealed partial class PostgreSqlIndexStore
{
    // The texts of facts have no U+0000 (FactRules), so they are stored as they are, without Sql.Encode.
    private const string FactColumns =
        "f.kind, f.fact_key, f.target, f.name, f.parent, f.certainty, f.ordinal, f.line_start, f.line_end, f.page, f.attributes, " +
        "f.link_collection, f.link_key, f.link_state";

    /// <summary>The indexed beginning of a name, in characters.</summary>
    private const int IndexedNameLength = 200;

    private readonly PostgreSqlFactSchema _f;

    // Set by OpenCoreAsync: whether this store may create the tables of the facts.
    private bool _mayUpgrade;

    /// <summary>Receives <see cref="FactSetsDiscarded"/>; null: no events.</summary>
    public IEngineEventSink? Events { get; init; }

    // ---------------------------------------------------------------- write

    /// <inheritdoc/>
    protected override async ValueTask<FactWriteResult> ReplaceFactSetsCoreAsync(
        string collectionId, IReadOnlyList<FactSetWrite> writes, CancellationToken cancellationToken)
    {
        await using var write = await BeginFactWriteAsync([collectionId], cancellationToken);
        await write.Facts.SynchronizeAsync(collectionId, cancellationToken);
        var written = 0;
        var rejected = new List<DocumentRejection>();
        foreach (var set in writes)
        {
            var documentId = await write.Connection.ScalarAsync<long>(
                $"SELECT id FROM {_t.Documents} WHERE collection_id = $1 AND source_id = $2 AND key_hash = $3 AND content_hash = $4",
                [collectionId, set.SourceId, Sql.KeyHash(set.Key), Sql.Encode(set.ContentHash)], cancellationToken);
            if (documentId == 0)
            {
                rejected.Add(new DocumentRejection(collectionId, set.SourceId, set.Key, new EngineMessage(EngineMessageCodes.FactsOutdated)));
                continue;
            }
            await write.Facts.ReplaceAsync(documentId, set.Set, cancellationToken);
            written++;
        }
        if (written > 0)
        {
            await write.Facts.BumpGenerationAsync(collectionId, cancellationToken);
            await write.CommitAsync(cancellationToken);
        }
        return new FactWriteResult(written, rejected);
    }

    /// <inheritdoc/>
    protected override async ValueTask<int> DeleteFactSetsCoreAsync(string collectionId, string producer, CancellationToken cancellationToken)
    {
        await using var write = await BeginWriteAsync(collectionId, cancellationToken);
        if (!await write.Facts.PrepareChangeAsync(collectionId, cancellationToken))
        {
            return 0;
        }
        var deleted = await write.Facts.DeleteSetsAsync(
            $"s.producer = $1 AND s.document_id IN (SELECT id FROM {_t.Documents} WHERE collection_id = $2)", [producer, collectionId],
            cancellationToken);
        if (deleted > 0)
        {
            await write.Facts.BumpGenerationAsync(collectionId, cancellationToken);
            await write.CommitAsync(cancellationToken);
        }
        return deleted;
    }

    /// <inheritdoc/>
    protected override async ValueTask<int> SetFactLinksCoreAsync(
        string collectionId, IReadOnlyList<FactLinkUpdate> updates, CancellationToken cancellationToken)
    {
        await using var write = await BeginWriteAsync(collectionId, cancellationToken);
        if (!await write.Facts.PrepareChangeAsync(collectionId, cancellationToken))
        {
            return 0;
        }
        var updated = await write.Connection.ExecuteAsync(
            $"UPDATE {_f.Facts} f SET link_collection = n.c, link_key = n.k, link_state = n.s FROM unnest($2, $3, $4, $5) AS n(id, c, k, s) " +
            $"WHERE f.id = n.id AND f.target IS NOT NULL AND EXISTS (SELECT FROM {_t.Documents} d WHERE d.id = f.document_id AND d.collection_id = $1)",
            [
                collectionId, updates.Select(u => u.FactId).ToArray(), updates.Select(u => u.Link?.CollectionId).ToArray(),
                updates.Select(u => u.Link?.Key).ToArray(), updates.Select(u => u.Link?.State).ToArray(),
            ],
            cancellationToken);
        if (updated > 0)
        {
            await write.Facts.BumpGenerationAsync(collectionId, cancellationToken);
            await write.CommitAsync(cancellationToken);
        }
        return updated;
    }

    /// <summary>
    /// Opens a write transaction for facts. Missing or outdated tables are created first when this store may do so, in a transaction of
    /// its own: they concern all collections, and a transaction that holds one collection must not ask for the whole index.
    /// </summary>
    private async ValueTask<WriteTransaction> BeginFactWriteAsync(IReadOnlyList<string> collectionIds, CancellationToken cancellationToken)
    {
        var write = await OpenWriteAsync(collectionIds, cancellationToken);
        try
        {
            if (_mayUpgrade && await write.Facts.NeedsTablesAsync(cancellationToken))
            {
                await write.DisposeAsync();
                await using (var create = await BeginIndexWriteAsync(cancellationToken))
                {
                    await create.Facts.CreateTablesAsync(cancellationToken);
                    await create.CommitAsync(cancellationToken);
                }
                write = await OpenWriteAsync(collectionIds, cancellationToken);
            }
            await write.Facts.CheckTablesAsync(cancellationToken);
            return write;
        }
        catch
        {
            await write.DisposeAsync();
            throw;
        }
    }

    // ---------------------------------------------------------------- read

    /// <inheritdoc/>
    protected override async ValueTask<IReadOnlyList<FactSetState>> GetFactSetStatesCoreAsync(
        string collectionId, Guid sourceId, CancellationToken cancellationToken)
    {
        await using var read = await OpenReadAsync(cancellationToken);
        if (!await HasFactsAsync(read.Connection, cancellationToken))
        {
            return [];
        }
        await using var command = read.Connection.Command(
            $"SELECT d.doc_key, s.producer, s.version, s.problem FROM {_t.Documents} d JOIN {_f.Sets} s ON s.document_id = d.id " +
            $"WHERE d.collection_id = $1 AND d.source_id = $2 AND d.collection_id IN ({_f.CurrentCollections}) ORDER BY d.id, s.producer",
            collectionId, sourceId);
        return await ReadListAsync(command, static reader => PostgreSqlFailures.Stored(reader, static reader => new FactSetState(
            reader.GetString(0), reader.GetString(1), reader.GetString(2), ReadProblem(reader, 3)?.Code)), cancellationToken);
    }

    /// <inheritdoc/>
    protected override async ValueTask<PendingFactPage> GetPendingFactsPageCoreAsync(
        string collectionId, string producer, string version, long? afterDocumentId, int limit, CancellationToken cancellationToken)
    {
        await using var read = await OpenReadAsync(cancellationToken);
        await using var command = read.Connection.Command(string.Empty, collectionId, afterDocumentId ?? 0, limit + 1);
        var condition = "";
        if (await HasFactsAsync(read.Connection, cancellationToken))
        {
            command.Parameters.Add([producer, version]);
            condition = $"AND ($1 NOT IN ({_f.CurrentCollections}) OR NOT EXISTS (" +
                $"SELECT FROM {_f.Sets} s WHERE s.document_id = d.id AND s.producer = $4 AND s.version = $5)) ";
        }
        command.CommandText =
            $"SELECT d.id, d.source_id, d.doc_key, d.kind, d.content_hash FROM {_t.Documents} d WHERE d.collection_id = $1 AND d.id > $2 " +
            condition + "ORDER BY d.id LIMIT $3";
        var items = await ReadListAsync(command, static reader => new PendingFactDocument(
            reader.GetInt64(0), reader.GetGuid(1), reader.GetString(2), reader.GetString(3), reader.GetText(4)!), cancellationToken);
        return TakePage(items, limit) ? new PendingFactPage(items, items[^1].DocumentId) : new PendingFactPage(items, null);
    }

    /// <inheritdoc/>
    protected override async ValueTask<FactPage> FindFactsCoreAsync(FactQuery query, CancellationToken cancellationToken)
    {
        await using var read = await OpenReadAsync(cancellationToken);
        if (!await HasFactsAsync(read.Connection, cancellationToken))
        {
            return new FactPage([], null);
        }
        await using var command = FactQueryCommand(read.Connection, query);
        var scope = (query.LinkScope ?? query.Filter.CollectionIds).ToHashSet(StringComparer.Ordinal);
        var items = await ReadListAsync(command, reader => PostgreSqlFailures.Stored(reader, reader =>
        {
            var fact = ReadFact(reader, 5);
            var isHidden = fact.Link?.CollectionId is { } linked && !scope.Contains(linked);
            return new StoredFact(
                reader.GetInt64(0), reader.GetString(1), reader.GetGuid(2), reader.GetString(3), reader.GetString(4),
                isHidden ? fact with { Link = null } : fact)
            {
                IsLinkHidden = isHidden,
            };
        }), cancellationToken);
        return TakePage(items, query.Limit) ? new FactPage(items, items[^1].Id) : new FactPage(items, null);
    }

    /// <summary>The statement of a query. Facts and the check of their collections come from one state: it is one statement.</summary>
    internal NpgsqlCommand FactQueryCommand(NpgsqlConnection connection, FactQuery query)
    {
        var command = connection.Command(string.Empty);
        string Parameter(object value)
        {
            command.Parameters.Add([value]);
            return FormattableString.Invariant($"${command.Parameters.Count}");
        }

        var sql = new StringBuilder(
            $"SELECT f.id, d.collection_id, d.source_id, d.doc_key, s.producer, {FactColumns} " +
            $"FROM {_f.Facts} f JOIN {_f.Sets} s ON s.id = f.set_id JOIN {_t.Documents} d ON d.id = f.document_id " +
            $"WHERE {Filter(command, query.Filter)} AND d.collection_id IN ({_f.CurrentCollections})");
        void And(string condition) => sql.Append(" AND ").Append(condition);

        And($"f.id > {Parameter(query.AfterId ?? 0)}");
        if (query.Kinds is { } kinds)
        {
            And($"f.kind = ANY({Parameter(kinds.ToArray())})");
        }
        if (query.Producers is { } producers)
        {
            And($"s.producer = ANY({Parameter(producers.ToArray())})");
        }
        if (query.Shape != FactShape.All)
        {
            And(query.Shape == FactShape.Relations ? "f.target IS NOT NULL" : "f.target IS NULL");
        }
        if (query.Keys is { } keys)
        {
            And($"f.fact_key = ANY({Parameter(keys.ToArray())})");
        }
        // A link that leads out of the scope matches nothing, or the answer would tell where it leads.
        string IsVisible() =>
            $"(f.link_collection IS NULL OR f.link_collection = ANY({Parameter((query.LinkScope ?? query.Filter.CollectionIds).ToArray())}))";
        if (query.Targets is { } targets)
        {
            var values = Parameter(targets.ToArray());
            And($"(f.target = ANY({values}) OR (f.link_key = ANY({values}) AND {IsVisible()}))");
        }
        if (query.LinkedCollectionIds is { } linked)
        {
            And($"(f.link_key IS NOT NULL OR f.link_collection IS NOT NULL) AND {IsVisible()} " +
                $"AND coalesce(f.link_collection, d.collection_id) = ANY({Parameter(linked.ToArray())})");
        }
        if (query.Unlinked)
        {
            And("f.target IS NOT NULL AND f.link_state IS NULL");
        }
        if (query.Parent is not null)
        {
            And($"f.parent = {Parameter(query.Parent)}");
        }
        if (FoldedName(query) is { } name)
        {
            // The first condition uses the index, the second one is exact.
            var start = string.Concat(name.EnumerateRunes().Take(IndexedNameLength));
            And(query.NameMatch switch
            {
                FactNameMatch.Contains => $"strpos(f.name_folded, {Parameter(name)}) > 0",
                FactNameMatch.Prefix =>
                    $"left(f.name_folded, {IndexedNameLength}) LIKE {Parameter(LikePrefix(start))} AND starts_with(f.name_folded, {Parameter(name)})",
                _ => $"left(f.name_folded, {IndexedNameLength}) = {Parameter(start)} AND f.name_folded = {Parameter(name)}",
            });
        }
        if (query.Document is { } document)
        {
            And($"f.set_id IN (SELECT s1.id FROM {_f.Sets} s1 JOIN {_t.Documents} d1 ON d1.id = s1.document_id " +
                $"WHERE d1.collection_id = {Parameter(document.CollectionId)} AND d1.source_id = {Parameter(document.SourceId)} " +
                $"AND d1.key_hash = {Parameter(Sql.KeyHash(document.Key))})");
        }
        if (query.MinCertainty > 0)
        {
            And($"f.certainty >= {Parameter(query.MinCertainty)}");
        }
        command.CommandText = sql.Append(" ORDER BY f.id LIMIT ").Append(Parameter(query.Limit + 1)).ToString();
        return command;
    }

    private static string LikePrefix(string prefix) => prefix
        .Replace(@"\", @"\\", StringComparison.Ordinal)
        .Replace("%", @"\%", StringComparison.Ordinal)
        .Replace("_", @"\_", StringComparison.Ordinal) + "%";

    /// <summary>The sets of one document with their links, for an export; null: none.</summary>
    private async Task<IReadOnlyList<FactSet>?> ReadDocumentFactSetsAsync(long documentId, CancellationToken cancellationToken)
    {
        await using var read = await OpenReadAsync(cancellationToken);
        if (await _f.ReadLayoutAsync(read.Connection, cancellationToken) != FactLayout.Current)
        {
            return null;
        }
        // One statement: the sets and their facts are of one state. A set without facts gives one row with a null fact.
        await using var command = read.Connection.Command(
            $"SELECT s.id, s.producer, s.version, s.problem, f.id, {FactColumns} " +
            $"FROM {_t.Documents} d JOIN {_f.Sets} s ON s.document_id = d.id LEFT JOIN {_f.Facts} f ON f.set_id = s.id " +
            $"WHERE d.id = $1 AND d.collection_id IN ({_f.CurrentCollections}) ORDER BY s.producer, f.id",
            documentId);
        var sets = new List<FactSet>();
        long? current = null;
        List<DocumentFact> facts = [];
        await ReadListAsync(command, reader => PostgreSqlFailures.Stored(reader, reader =>
        {
            if (reader.GetInt64(0) != current)
            {
                current = reader.GetInt64(0);
                facts = [];
                sets.Add(new FactSet(reader.GetString(1), reader.GetString(2), facts) { Problem = ReadProblem(reader, 3) });
            }
            if (!reader.IsDBNull(4))
            {
                facts.Add(ReadFact(reader, 5));
            }
            return true;
        }), cancellationToken);
        return sets.Count == 0 ? null : sets;
    }

    /// <summary>The number of facts of a collection; null when a newer engine keeps them.</summary>
    private async Task<long?> CountFactsAsync(NpgsqlConnection connection, string collectionId, CancellationToken cancellationToken) =>
        await _f.ReadLayoutAsync(connection, cancellationToken) switch
        {
            FactLayout.Newer => null,
            FactLayout.Current => await connection.ScalarAsync<long>(
                $"SELECT coalesce(sum(s.fact_count), 0)::bigint FROM {_t.Documents} d JOIN {_f.Sets} s ON s.document_id = d.id " +
                $"WHERE d.collection_id = $1 AND d.collection_id IN ({_f.CurrentCollections})", [collectionId], cancellationToken),
            _ => 0,
        };

    /// <summary>Whether there are facts to read. Those of a newer engine are an error: "no facts" would be a wrong answer.</summary>
    private async Task<bool> HasFactsAsync(NpgsqlConnection connection, CancellationToken cancellationToken) =>
        await _f.ReadLayoutAsync(connection, cancellationToken) switch
        {
            FactLayout.Newer => throw new StoreUnavailableException(new EngineMessage(EngineMessageCodes.StoreSchemaNewer)),
            var layout => layout == FactLayout.Current,
        };

    // ---------------------------------------------------------------- row readers

    private static DocumentFact ReadFact(NpgsqlDataReader reader, int first) => new(reader.GetString(first), reader.GetString(first + 1))
    {
        Target = StringAt(reader, first + 2),
        Name = StringAt(reader, first + 3),
        Parent = StringAt(reader, first + 4),
        Certainty = reader.GetInt32(first + 5),
        PassageOrdinal = NumberAt(reader, first + 6),
        Lines = NumberAt(reader, first + 7) is { } start && NumberAt(reader, first + 8) is { } end ? new LineRange(start, end) : null,
        Page = NumberAt(reader, first + 9),
        Attributes = StringAt(reader, first + 10) is { } attributes
            ? new Dictionary<string, string>(
                JsonSerializer.Deserialize<Dictionary<string, string>>(attributes, Json) ?? throw PostgreSqlFailures.Damaged(), StringComparer.Ordinal)
            : null,
        Link = StringAt(reader, first + 13) is { } state
            ? new FactLink(state) { CollectionId = StringAt(reader, first + 11), Key = StringAt(reader, first + 12) }
            : null,
    };

    private static EngineMessage? ReadProblem(NpgsqlDataReader reader, int column) =>
        StringAt(reader, column) is { } json
            ? JsonSerializer.Deserialize<StoredProblem>(json, Json) is { Code: { } code } problem
                ? new EngineMessage(code, problem.Args)
                : throw PostgreSqlFailures.Damaged()
            : null;

    private static string? StringAt(NpgsqlDataReader reader, int column) => reader.IsDBNull(column) ? null : reader.GetString(column);

    private static int? NumberAt(NpgsqlDataReader reader, int column) => reader.IsDBNull(column) ? null : reader.GetInt32(column);

    /// <summary>The form of <see cref="FactSet.Problem"/> in the table. JSON escapes U+0000, which PostgreSQL refuses.</summary>
    private sealed record StoredProblem(string? Code, Dictionary<string, string>? Args);

    /// <summary>
    /// The facts in one write transaction. Every write that raises a generation goes through it, also one without facts: it keeps the state of
    /// the facts in step, and discards the facts of a collection that another engine wrote to.
    /// </summary>
    private sealed class FactWriter(PostgreSqlIndexStore store, NpgsqlConnection connection)
    {
        // Facts are sent in groups, so a large set is not in memory a second time.
        private const int MaxGroupFacts = 1_000;
        private const int MaxGroupCharacters = 1_000_000;

        private readonly PostgreSqlSchema _t = store._t;
        private readonly PostgreSqlFactSchema _f = store._f;
        private readonly HashSet<string> _synchronized = new(StringComparer.Ordinal);
        private readonly HashSet<FactDiscardReason> _discarded = [];
        private FactLayout? _layout;

        /// <summary>Before facts are written: throws when there are no tables of this engine.</summary>
        public async Task CheckTablesAsync(CancellationToken cancellationToken)
        {
            var layout = await LayoutAsync(cancellationToken);
            if (layout != FactLayout.Current)
            {
                throw new StoreUnavailableException(new EngineMessage(layout switch
                {
                    FactLayout.Newer => EngineMessageCodes.StoreSchemaNewer,
                    FactLayout.None => EngineMessageCodes.StoreSchemaMissing,
                    _ => EngineMessageCodes.StoreSchemaOutdated,
                }));
            }
        }

        /// <summary>Whether the tables are missing or outdated.</summary>
        public async Task<bool> NeedsTablesAsync(CancellationToken cancellationToken) =>
            await LayoutAsync(cancellationToken) is FactLayout.None or FactLayout.Outdated;

        /// <summary>Creates the tables, unless another store did it first. The transaction holds the whole index.</summary>
        public async Task CreateTablesAsync(CancellationToken cancellationToken)
        {
            if (!await NeedsTablesAsync(cancellationToken))
            {
                return;
            }
            var layout = _layout;
            await _f.RecreateAsync(connection, cancellationToken);
            if (layout == FactLayout.Outdated)
            {
                _discarded.Add(FactDiscardReason.LayoutOutdated);
            }
            _layout = FactLayout.Current;
        }

        /// <summary>Before a change of stored facts: false when there are none.</summary>
        public async Task<bool> PrepareChangeAsync(string collectionId, CancellationToken cancellationToken)
        {
            if (await LayoutAsync(cancellationToken) == FactLayout.Newer)
            {
                throw new StoreUnavailableException(new EngineMessage(EngineMessageCodes.StoreSchemaNewer));
            }
            await SynchronizeAsync(collectionId, cancellationToken);
            return await HasTablesAsync(cancellationToken);
        }

        /// <summary>
        /// Discards the facts of the collection when an engine without facts wrote to it since the last write that recorded its generation.
        /// Before any fact is written, or it would go too.
        /// </summary>
        public async Task SynchronizeAsync(string collectionId, CancellationToken cancellationToken)
        {
            if (!await HasTablesAsync(cancellationToken) || !_synchronized.Add(collectionId))
            {
                return;
            }
            var generation = await connection.ScalarAsync<long>(
                $"SELECT generation FROM {_t.Generations} WHERE collection_id = $1", [collectionId], cancellationToken);
            var state = await connection.ScalarAsync<long?>(
                $"SELECT generation FROM {_f.State} WHERE collection_id = $1", [collectionId], cancellationToken);
            if (state == generation)
            {
                return;
            }
            var discarded = await DeleteSetsAsync(
                $"s.document_id IN (SELECT id FROM {_t.Documents} WHERE collection_id = $1)", [collectionId], cancellationToken);
            if (state is not null)
            {
                // Documents the other engine deleted. Without a recorded generation there were no facts, so there is nothing to look for.
                await connection.ExecuteAsync("SELECT pg_advisory_xact_lock($1)", [_t.FactCleanupLock], cancellationToken);
                discarded += await DeleteSetsAsync(
                    $"NOT EXISTS (SELECT FROM {_t.Documents} d WHERE d.id = s.document_id)", [], cancellationToken);
            }
            if (discarded > 0)
            {
                _discarded.Add(FactDiscardReason.WrittenByOtherEngine);
            }
            await WriteStateAsync(collectionId, generation, cancellationToken);
        }

        /// <summary>Raises the generation of the collection. The last step of every write.</summary>
        public async Task BumpGenerationAsync(string collectionId, CancellationToken cancellationToken)
        {
            await SynchronizeAsync(collectionId, cancellationToken);
            var generation = await connection.ScalarAsync<long>(
                $"INSERT INTO {_t.Generations} AS g (collection_id, generation) VALUES ($1, 1) " +
                "ON CONFLICT (collection_id) DO UPDATE SET generation = g.generation + 1 RETURNING generation",
                [collectionId], cancellationToken);
            if (await HasTablesAsync(cancellationToken))
            {
                await WriteStateAsync(collectionId, generation, cancellationToken);
            }
        }

        /// <summary>Raises the generation of all collections. Facts that did not fit before still do not fit.</summary>
        public async Task BumpAllGenerationsAsync(CancellationToken cancellationToken)
        {
            if (await HasTablesAsync(cancellationToken))
            {
                await connection.ExecuteAsync(
                    $"UPDATE {_f.State} SET generation = generation + 1 WHERE collection_id IN ({_f.CurrentCollections})", [], cancellationToken);
            }
            await connection.ExecuteAsync($"UPDATE {_t.Generations} SET generation = generation + 1", [], cancellationToken);
        }

        /// <summary>
        /// Common table expressions that delete the facts of the documents in <c>doomed(id)</c>, with a comma before them; empty without tables.
        /// </summary>
        public async Task<string> DeleteOfDoomedAsync(CancellationToken cancellationToken) => await HasTablesAsync(cancellationToken)
            ? $", fact_sets AS (DELETE FROM {_f.Sets} s USING doomed WHERE s.document_id = doomed.id RETURNING s.id), " +
                $"facts AS (DELETE FROM {_f.Facts} f USING fact_sets WHERE f.set_id = fact_sets.id)"
            : "";

        /// <summary>Replaces the set of one producer. The caller called <see cref="CheckTablesAsync"/> and <see cref="SynchronizeAsync"/>.</summary>
        public async Task ReplaceAsync(long documentId, FactSet set, CancellationToken cancellationToken)
        {
            await DeleteSetsAsync("s.document_id = $1 AND s.producer = $2", [documentId, set.Producer], cancellationToken);
            var setId = await connection.ScalarAsync<long>(
                $"INSERT INTO {_f.Sets}(document_id, producer, version, problem, fact_count) VALUES ($1, $2, $3, $4, $5) RETURNING id",
                [
                    documentId, set.Producer, set.Version,
                    Sql.Text(set.Problem is { } problem
                        ? JsonSerializer.Serialize(new StoredProblem(problem.Code, new Dictionary<string, string>(problem.Args)), Json)
                        : null),
                    set.Facts.Count,
                ],
                cancellationToken);
            var group = new List<DocumentFact>();
            var characters = 0L;
            foreach (var fact in set.Facts)
            {
                group.Add(fact);
                characters += fact.Key.Length + (fact.Target?.Length ?? 0L) + (fact.Name?.Length ?? 0L) + (fact.Parent?.Length ?? 0L)
                    + (fact.Attributes?.Sum(pair => pair.Key.Length + (long)pair.Value.Length) ?? 0L);
                if (group.Count == MaxGroupFacts || characters >= MaxGroupCharacters)
                {
                    await InsertAsync(setId, documentId, group, cancellationToken);
                    group.Clear();
                    characters = 0;
                }
            }
            if (group.Count > 0)
            {
                await InsertAsync(setId, documentId, group, cancellationToken);
            }
        }

        /// <summary>Deletes the sets <c>s</c> that match <paramref name="where"/> with their facts. Returns the number of sets.</summary>
        public async Task<int> DeleteSetsAsync(string where, object[] values, CancellationToken cancellationToken) =>
            (int)await connection.ScalarAsync<long>(
                $"WITH gone AS (DELETE FROM {_f.Sets} s WHERE {where} RETURNING s.id), " +
                $"facts AS (DELETE FROM {_f.Facts} f USING gone WHERE f.set_id = gone.id) SELECT count(*) FROM gone",
                values, cancellationToken);

        /// <summary>After the commit: tells the host what was discarded.</summary>
        public void PublishDiscarded()
        {
            foreach (var reason in _discarded)
            {
                store.Events?.Publish(new FactSetsDiscarded(reason));
            }
        }

        // The ids follow the order of the rows.
        private Task InsertAsync(long setId, long documentId, List<DocumentFact> facts, CancellationToken cancellationToken) => connection.ExecuteAsync(
            $"INSERT INTO {_f.Facts}(set_id, document_id, kind, fact_key, target, name, name_folded, parent, certainty, ordinal, line_start, " +
            "line_end, page, attributes, link_collection, link_key, link_state) " +
            "SELECT $1, $2, kind, fact_key, target, name, name_folded, parent, certainty, ordinal, line_start, line_end, page, attributes, " +
            "link_collection, link_key, link_state " +
            "FROM unnest($3, $4, $5, $6, $7, $8, $9, $10, $11, $12, $13, $14, $15, $16, $17) WITH ORDINALITY " +
            "AS n(kind, fact_key, target, name, name_folded, parent, certainty, ordinal, line_start, line_end, page, attributes, " +
            "link_collection, link_key, link_state, no) ORDER BY no",
            [
                setId,
                documentId,
                facts.Select(f => f.Kind).ToArray(),
                facts.Select(f => f.Key).ToArray(),
                facts.Select(f => f.Target).ToArray(),
                facts.Select(f => f.Name).ToArray(),
                facts.Select(FoldedName).ToArray(),
                facts.Select(f => f.Parent).ToArray(),
                facts.Select(f => f.Certainty).ToArray(),
                facts.Select(f => f.PassageOrdinal).ToArray(),
                facts.Select(f => f.Lines?.Start).ToArray(),
                facts.Select(f => f.Lines?.End).ToArray(),
                facts.Select(f => f.Page).ToArray(),
                facts.Select(f => f.Attributes is { Count: > 0 } attributes ? JsonSerializer.Serialize(attributes, Json) : null).ToArray(),
                facts.Select(f => f.Link?.CollectionId).ToArray(),
                facts.Select(f => f.Link?.Key).ToArray(),
                facts.Select(f => f.Link?.State).ToArray(),
            ],
            cancellationToken);

        private Task WriteStateAsync(string collectionId, long generation, CancellationToken cancellationToken) => connection.ExecuteAsync(
            $"INSERT INTO {_f.State}(collection_id, generation) VALUES ($1, $2) " +
            "ON CONFLICT (collection_id) DO UPDATE SET generation = excluded.generation", [collectionId, generation], cancellationToken);

        private async Task<bool> HasTablesAsync(CancellationToken cancellationToken) =>
            await LayoutAsync(cancellationToken) == FactLayout.Current;

        private async Task<FactLayout> LayoutAsync(CancellationToken cancellationToken) =>
            _layout ??= await _f.ReadLayoutAsync(connection, cancellationToken);
    }
}
