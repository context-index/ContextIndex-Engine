// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Globalization;
using System.Text;
using Npgsql;

namespace ContextIndex.Engine.Store.PostgreSql;

public sealed partial class PostgreSqlIndexStore
{
    /// <summary>Most dimensions pgvector can index (its type holds more).</summary>
    private const int MaxIndexedDimensions = 2_000;

    private int _approximateSearches;

    /// <summary>For tests: the number of vector searches that the approximate index answered.</summary>
    internal int ApproximateSearches => Volatile.Read(ref _approximateSearches);

    /// <inheritdoc/>
    protected override async ValueTask<IReadOnlyList<long>> FindDocumentIdsCoreAsync(
        string collectionId, string keyPrefix, bool recursive, CancellationToken cancellationToken)
    {
        await using var read = await OpenReadAsync(cancellationToken);
        await using var command = read.Connection.Command(string.Empty, collectionId, keyPrefix);
        command.CommandText = $"SELECT id FROM {_t.Documents} WHERE collection_id = $1 AND starts_with(doc_key, $2)" +
            (recursive ? "" : " AND strpos(substring(doc_key from (length($2) + 1)), '/') = 0") + " ORDER BY id";
        return await ReadListAsync(command, static reader => reader.GetInt64(0), cancellationToken);
    }

    // ---------------------------------------------------------------- keyword search

    /// <summary>
    /// Finds the chunks with at least one of the terms and ranks them by the BM25 of SQLite's FTS5. The passages of the searched collections
    /// (<see cref="SearchFilter.CollectionIds"/>) are the whole that counts, whatever else is in the index; for a search in all collections of
    /// an index both stores give the same order and scores. With a <see cref="KeywordQuery.Language"/> the server can stem, chunks of documents
    /// in that language are also found by other forms of a word; such an occurrence counts half as much as the exact word. The beginning of
    /// a word (<see cref="KeywordQuery.PrefixTerms"/>) finds exact words only, whatever the language.
    /// </summary>
    protected override async ValueTask<IReadOnlyList<KeywordHit>> KeywordSearchCoreAsync(
        KeywordQuery query, CancellationToken cancellationToken)
    {
        var terms = query.Terms.Where(term => !string.IsNullOrWhiteSpace(term)).Distinct(StringComparer.Ordinal)
            .Select(FullText.Words).ToArray();
        var prefixes = query.PrefixTerms.Where(term => !string.IsNullOrWhiteSpace(term)).Distinct(StringComparer.Ordinal)
            .Select(FullText.Words).ToArray();
        if (terms.Concat(prefixes).All(words => words.Count == 0))
        {
            return [];
        }
        await using var read = await OpenReadAsync(cancellationToken);
        var stems = TextLanguage.Find(query.Language, _dictionaries) is { } language
            ? await language.StemsAsync(read.Connection, terms.SelectMany(words => words), cancellationToken)
            : null;
        var exact = new List<string>();
        var stemmed = new List<string?>();
        var either = new List<string>();
        var withoutStems = new List<bool>();
        foreach (var words in terms)
        {
            if (FullText.Phrase(words, stems: null) is { } phrase)
            {
                var stem = stems is null ? null : FullText.Phrase(words, stems);
                exact.Add(phrase);
                stemmed.Add(stem);
                either.Add(stem is null ? phrase : $"({phrase}) | ({stem})");
                withoutStems.Add(false);
            }
        }
        foreach (var words in prefixes)
        {
            if (FullText.Phrase(words, stems: null, prefix: true) is { } phrase)
            {
                exact.Add(phrase);
                stemmed.Add(null);
                either.Add(phrase);
                withoutStems.Add(TextLanguage.BeginsStems(words[^1]));
            }
        }
        if (exact.Count == 0)
        {
            return [];
        }
        await using var command = read.Connection.Command(string.Empty, exact.ToArray(), stemmed.ToArray(), either.ToArray(), query.Limit,
            query.Filter.CollectionIds.ToArray());
        var hidesStems = withoutStems.Contains(true);
        if (hidesStems)
        {
            command.Parameters.Add([withoutStems.ToArray()]);
        }
        command.CommandText = KeywordSql(_t.Chunks, _t.Corpus, _t.Documents, query.LeaveOutCommonTerms, hidesStems, Filter(command, query.Filter));
        return await ReadListAsync(command, static reader => new KeywordHit(
            reader.GetInt64(0), reader.GetInt64(1), reader.GetGuid(2), reader.GetString(3), reader.GetString(4), reader.GetDouble(5)),
            cancellationToken);
    }

    /// <summary>
    /// The statement of a keyword search. It holds no text of the query: <c>$1</c> to <c>$3</c> are the tsquery literals of the terms (exact,
    /// stem, either), <c>$4</c> is the limit, <c>$5</c> the searched collections: only their passages are counted. With
    /// <paramref name="hidesStems"/>, <c>$6</c> marks the terms that must not see the stems: the
    /// beginning "de" is also that of the index term <c>de/haus</c>, so these terms read the words of a chunk without its stems.
    /// </summary>
    internal static string KeywordSql(string chunks, string corpus, string documents, bool leaveOutCommon, bool hidesStems, string filter)
    {
        // The rule of KeywordQuery.CommonTermLimit; a term in no chunk is not common. Neither subquery depends on the row, so each runs once.
        var (common, notCommon) = leaveOutCommon
            ? ($", common AS (SELECT DISTINCT c.no FROM counted c CROSS JOIN totals t WHERE c.n > greatest(10, t.chunks / 10))",
                "(f.no NOT IN (SELECT no FROM common) OR (SELECT count(*) FROM common) = cardinality($1)) AND ")
            : (string.Empty, string.Empty);
        // The join finds the chunks with the index; OFFSET 0 keeps the server from computing the shorter vector once per use.
        var (terms, vector, exactWords) = hidesStems
            ? ("unnest($1, $2, $3, $6) WITH ORDINALITY AS t(exact, stem, either, bare, no)", "v.words",
                $"""

                CROSS JOIN LATERAL (
                    SELECT CASE WHEN t.bare
                        THEN ts_delete(c.words, ARRAY(SELECT w.lexeme FROM unnest(c.words) AS w WHERE strpos(w.lexeme, '{TextLanguage.Separator}') > 0))
                        ELSE c.words END AS words OFFSET 0) v
                WHERE v.words @@ t.either::tsquery
                """)
            : ("unnest($1, $2, $3) WITH ORDINALITY AS t(exact, stem, either, no)", "c.words", string.Empty);
        // ts_rank_cd with every weight 1 counts the occurrences of a word or phrase. The stem's occurrences include the exact ones.
        // The sum is ordered, so equal chunks get exactly equal scores.
        return $$"""
            WITH totals AS (
                SELECT coalesce(sum(chunks), 0)::bigint AS chunks, coalesce(sum(words), 0)::bigint AS words
                FROM {{corpus}} WHERE collection_id = ANY($5)),
            found AS (
                SELECT t.no, c.id, c.document_id, c.word_count,
                    ts_rank_cd('{1,1,1,1}', {{vector}}, t.exact::tsquery, 0)::float8 AS exact,
                    coalesce(ts_rank_cd('{1,1,1,1}', {{vector}}, t.stem::tsquery, 0)::float8, 0) AS stem
                FROM {{terms}}
                JOIN {{chunks}} c ON c.words @@ t.either::tsquery
                JOIN {{documents}} d ON d.id = c.document_id AND d.collection_id = ANY($5){{exactWords}}),
            counted AS (
                SELECT no, id, document_id, word_count, exact + greatest(stem - exact, 0) / 2 AS frequency, count(*) OVER (PARTITION BY no) AS n
                FROM found){{common}}
            SELECT f.id, f.document_id, d.source_id, d.doc_key, d.kind, sum(
                CASE WHEN t.chunks - f.n > f.n THEN ln((t.chunks - f.n + 0.5::float8) / (f.n + 0.5::float8)) ELSE 1e-6::float8 END
                * f.frequency * 2.2::float8
                / (f.frequency + 1.2::float8 * (0.25::float8 + 0.75::float8 * f.word_count * t.chunks / greatest(t.words, 1)))
                ORDER BY f.no) AS score
            FROM counted f CROSS JOIN totals t JOIN {{documents}} d ON d.id = f.document_id
            WHERE {{notCommon}}{{filter}}
            GROUP BY f.id, f.document_id, d.source_id, d.doc_key, d.kind
            ORDER BY score DESC, f.id LIMIT $4
            """;
    }

    /// <summary>The conditions of a filter on the documents <c>d</c>; adds the parameters.</summary>
    private static string Filter(NpgsqlCommand command, SearchFilter filter)
    {
        var conditions = new StringBuilder();
        void Any(string column, Array? values)
        {
            if (values is not null)
            {
                command.Parameters.Add([values]);
                conditions.Append(CultureInfo.InvariantCulture,
                    $"{(conditions.Length > 0 ? " AND " : "")}{column} = ANY(${command.Parameters.Count})");
            }
        }
        Any("d.collection_id", filter.CollectionIds.ToArray());
        Any("d.source_id", filter.SourceIds?.ToArray());
        Any("d.kind", filter.Kinds?.ToArray());
        Any("d.language", filter.Languages?.Select(Sql.Encode).ToArray());
        if (filter.KeyPrefix is not null)
        {
            // Not LIKE: the prefix is text, not a pattern.
            command.Parameters.Add([filter.KeyPrefix]);
            var parameter = command.Parameters.Count;
            conditions.Append(CultureInfo.InvariantCulture,
                $"{(conditions.Length > 0 ? " AND " : "")}starts_with(d.doc_key, ${parameter})");
            if (!filter.KeyPrefixRecursive)
            {
                conditions.Append(CultureInfo.InvariantCulture,
                    $" AND strpos(substring(d.doc_key from (length(${parameter}) + 1)), '/') = 0");
            }
        }
        return conditions.ToString();
    }

    // ---------------------------------------------------------------- vector search

    /// <summary>
    /// Native: the server compares the query with every vector of the model, or asks the approximate index
    /// (<see cref="ApproximateVectorSearchThreshold"/>). Vectors without a direction (all zero) are never found.
    /// </summary>
    protected override async ValueTask<IReadOnlyList<VectorHit>> SearchVectorsCoreAsync(
        VectorQuery query, CancellationToken cancellationToken)
    {
        var vector = query.Vector.ToArray();
        if (!IsStorable(vector))
        {
            return [];
        }
        await using var read = await OpenReadAsync(cancellationToken);
        if (await FindVectorIndexAsync(read.Connection, query.Model, vector.Length, cancellationToken) is { } modelId
            && await SearchApproximatelyAsync(read.Connection, query, vector, modelId, cancellationToken) is { } approximate)
        {
            Interlocked.Increment(ref _approximateSearches);
            return approximate;
        }
        await using var command = read.Connection.Command(string.Empty, Sql.Encode(query.Model), vector, vector.Length, query.Limit);
        // CASE: the operator fails for vectors with other dimensions, and the server may evaluate conditions in any order.
        command.CommandText = $"""
            SELECT * FROM (
                SELECT e.chunk_id, c.document_id, d.source_id, d.kind, d.collection_id,
                    CASE WHEN e.dimensions = $3 THEN e.embedding {_vector!.Distance} $2::{_vector.Type} END AS distance
                FROM {_t.Embeddings} e JOIN {_t.Chunks} c ON c.id = e.chunk_id JOIN {_t.Documents} d ON d.id = c.document_id
                WHERE e.model_id = (SELECT id FROM {_t.Models} WHERE name = $1) AND e.dimensions = $3 AND {Filter(command, query.Filter)}) AS v
            WHERE distance < 'NaN'::float8
            ORDER BY distance, chunk_id LIMIT $4
            """;
        var found = await ReadHitsAsync(command, cancellationToken);
        await ThrowIfDimensionsDifferAsync(
            read.Connection, query, query.Filter.CollectionIds.Except(found.Select(hit => hit.CollectionId), StringComparer.Ordinal).ToArray(),
            cancellationToken);
        return [.. found.Select(hit => hit.Hit)];
    }

    private static Task<List<(VectorHit Hit, string CollectionId)>> ReadHitsAsync(NpgsqlCommand command, CancellationToken cancellationToken) =>
        ReadListAsync(command, static reader => (
            new VectorHit(reader.GetInt64(0), reader.GetInt64(1), reader.GetGuid(2), reader.GetString(3), 1 - reader.GetDouble(5)),
            reader.GetString(4)), cancellationToken);

    /// <summary>
    /// A collection without a hit whose vectors of this model all have other dimensions: the query comes from another model. The
    /// engine's in-memory ranking refuses it in the same way.
    /// </summary>
    private async Task ThrowIfDimensionsDifferAsync(
        NpgsqlConnection connection, VectorQuery query, string[] collectionIds, CancellationToken cancellationToken)
    {
        if (collectionIds.Length == 0)
        {
            return;
        }
        var differs = await connection.ScalarAsync<bool>(
            $"""
            WITH stored AS MATERIALIZED (
                SELECT DISTINCT d.collection_id, e.dimensions
                FROM {_t.Embeddings} e JOIN {_t.Chunks} c ON c.id = e.chunk_id JOIN {_t.Documents} d ON d.id = c.document_id
                WHERE e.model_id = (SELECT id FROM {_t.Models} WHERE name = $1) AND d.collection_id = ANY($2))
            SELECT EXISTS (SELECT FROM stored s WHERE NOT EXISTS (
                SELECT FROM stored m WHERE m.collection_id = s.collection_id AND m.dimensions = $3))
            """,
            [Sql.Encode(query.Model), collectionIds, query.Vector.Length], cancellationToken);
        if (differs)
        {
            throw new ArgumentException("The query and the vectors of the index have different dimensions.", nameof(query));
        }
    }

    /// <summary>The model's id when the approximate search is on and its index is there.</summary>
    private async Task<int?> FindVectorIndexAsync(
        NpgsqlConnection connection, string model, int dimensions, CancellationToken cancellationToken)
    {
        if (ApproximateVectorSearchThreshold is null || dimensions > MaxIndexedDimensions || !_vector!.HasIterativeScan)
        {
            return null;
        }
        var id = await connection.ScalarAsync<int>($"SELECT id FROM {_t.Models} WHERE name = $1", [Sql.Encode(model)], cancellationToken);
        return id > 0 && await VectorIndexExistsAsync(connection, id, dimensions, cancellationToken) ? id : null;
    }

    private Task<bool> VectorIndexExistsAsync(NpgsqlConnection connection, int modelId, int dimensions, CancellationToken cancellationToken) =>
        _t.ExistsAsync(connection, PostgreSqlSchema.VectorIndexName(modelId, dimensions), cancellationToken);

    /// <summary>Null when the index found fewer hits than wanted (a rare filter): the exact search then finds the rest.</summary>
    private async Task<IReadOnlyList<VectorHit>?> SearchApproximatelyAsync(
        NpgsqlConnection connection, VectorQuery query, float[] vector, int modelId, CancellationToken cancellationToken)
    {
        // set_config(…, true) lasts until the end of the transaction; a snapshot's connection has one already.
        await using var transaction = _held is null ? await connection.BeginTransactionAsync(cancellationToken) : null;
        await connection.ExecuteAsync(
            "SELECT set_config('hnsw.ef_search', $1, true), set_config('hnsw.iterative_scan', 'relaxed_order', true), " +
            "set_config('enable_seqscan', 'off', true)",
            [Math.Clamp(query.Limit * 4, 200, 1_000).ToString(CultureInfo.InvariantCulture)], cancellationToken);
        // The numbers are literals, so the server can prove that the partial index covers the condition.
        var (type, limit) = ($"{_vector!.Type}({vector.Length.ToString(CultureInfo.InvariantCulture)})", query.Limit);
        await using var command = connection.Command(string.Empty, vector, limit);
        command.CommandText = string.Create(CultureInfo.InvariantCulture, $"""
            SELECT e.chunk_id, c.document_id, d.source_id, d.kind, d.collection_id, e.embedding::{type} {_vector.Distance} $1::{type} AS distance
            FROM {_t.Embeddings} e JOIN {_t.Chunks} c ON c.id = e.chunk_id JOIN {_t.Documents} d ON d.id = c.document_id
            WHERE e.model_id = {modelId} AND e.dimensions = {vector.Length} AND {Filter(command, query.Filter)}
            ORDER BY distance LIMIT $2
            """);
        var found = await ReadHitsAsync(command, cancellationToken);
        return found.Count < limit
            ? null
            : [.. found.Select(hit => hit.Hit).OrderByDescending(hit => hit.Score).ThenBy(hit => hit.ChunkId)];
    }

    /// <summary>pgvector takes only finite numbers.</summary>
    private static bool IsStorable(ReadOnlySpan<float> vector)
    {
        foreach (var value in vector)
        {
            if (!float.IsFinite(value))
            {
                return false;
            }
        }
        return true;
    }
}
