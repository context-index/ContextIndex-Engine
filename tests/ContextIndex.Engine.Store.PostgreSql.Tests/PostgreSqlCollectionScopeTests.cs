// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Facts;
using ContextIndex.Engine.Storage;
using ContextIndex.Engine.Store.Sqlite;

namespace ContextIndex.Engine.Store.PostgreSql.Tests;

/// <summary>Many collections in one schema: they do not wait for each other, and do not change each other's ranking.</summary>
public sealed class PostgreSqlCollectionScopeTests : IAsyncDisposable
{
    private static readonly Guid Source = Guid.Parse("7f0c2f0e-54a3-4a57-9d0b-6a0f6d1b8e21");
    private readonly PostgreSqlStoreFactory _factory = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ValueTask DisposeAsync() => _factory.DisposeAsync();

    [Fact]
    public async Task A_write_waits_only_for_writes_to_the_same_collection_or_to_the_whole_index()
    {
        await using var first = await OpenAsync("scope");
        await using var second = await OpenAsync("scope", TimeSpan.FromMilliseconds(500));
        await first.UpsertDocumentsAsync([Document("a", "old", "text"), Document("b", "old", "text", "fact")], Ct);
        var written = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async IAsyncEnumerable<DocumentChunk> Chunks()
        {
            // More than one group, so the chunks and the totals of the collection are written before the wait.
            for (var i = 0; i < 150; i++)
            {
                yield return new DocumentChunk(i, "streamed");
            }
            written.SetResult();
            await release.Task;
        }
        var streaming = first.UpsertStreamedDocumentAsync(Document("a", "long", "") with { Chunks = [] }, Chunks(), Ct).AsTask();
        try
        {
            await written.Task.WaitAsync(Ct);

            await second.UpsertDocumentsAsync([Document("b", "new", "text", "fact")], Ct);
            await EmbedAsync(second, "b", "model");
            await second.ReuseEmbeddingsAsync("b", "model", Ct);
            await second.MaintainVectorIndexAsync("b", "model", Ct);
            await second.ReplaceFactSetsAsync("b", [new FactSetWrite(Source, "new", Document("b", "new", "text").ContentHash, Facts("x"))], Ct);
            var run = await second.BeginRunAsync("b", Source, Ct);
            await second.MarkSeenAsync(run, ["new"], Ct);
            Assert.Equal(1, await second.RemoveUnseenAsync(run, Ct));
            await second.SetMetaAsync("host.key", "value", Ct);
            await second.DeleteCollectionAsync("b", Ct);

            Func<Task>[] waiting =
            [
                async () => await second.UpsertDocumentsAsync([Document("a", "other", "text")], Ct),
                async () => await second.UpsertDocumentsAsync([Document("b", "other", "text"), Document("a", "other", "text")], Ct),
                async () => await second.DeleteCollectionAsync("a", Ct),
                async () => await second.PruneEmbeddingsAsync(["model"], Ct),
                async () => await second.SetFormatFingerprintAsync("format", Ct),
            ];
            foreach (var write in waiting)
            {
                var error = await Assert.ThrowsAsync<StoreFailureException>(write);
                Assert.Equal(EngineMessageCodes.StoreBusy, error.ErrorCode);
            }
        }
        finally
        {
            release.TrySetResult();
            await streaming;
        }
        await second.UpsertDocumentsAsync([Document("a", "other", "text")], Ct);
        await second.PruneEmbeddingsAsync(["model"], Ct);
        await AssertTotalsAsync("scope");
    }

    [Fact]
    public async Task Other_collections_do_not_change_hits_order_or_scores()
    {
        var random = new Random(5);
        string[] words = ["alpha", "beta", "gamma", "delta", "common"];
        // "seldom" is in every tenth passage of the one and in every second of the other: counted over both, it would weigh much less.
        IndexDocument[] Documents(string collectionId, int count, int range, int seldom) => [.. Enumerable.Range(0, count).Select(i => Document(
            collectionId, $"d{i}", (i % seldom == 0 ? "seldom " : "") + "common " + string.Join(' ', Enumerable.Range(0, 1 + random.Next(12)).Select(_ => words[random.Next(range)]))))];
        var (small, large) = (Documents("small", 40, 4, 10), Documents("large", 300, 2, 2));
        var folder = Directory.CreateTempSubdirectory("contextindex-engine-tests");
        try
        {
            await using var alone = new SqliteIndexStore(Path.Combine(folder.FullName, "alone.db"));
            await using var both = new SqliteIndexStore(Path.Combine(folder.FullName, "both.db"));
            await alone.OpenAsync(cancellationToken: Ct);
            await both.OpenAsync(cancellationToken: Ct);
            await using var store = await OpenAsync("ranking");
            await alone.UpsertDocumentsAsync(small, Ct);
            foreach (var target in new IndexStoreBase[] { both, store })
            {
                await target.UpsertDocumentsAsync(small, Ct);
                await target.UpsertDocumentsAsync(large, Ct);
            }
            async Task AssertEqualAsync(IndexStoreBase expected, string[] terms, string[] prefixes, bool leaveOut, params string[] collectionIds)
            {
                var query = new KeywordQuery(string.Join(' ', terms), terms, new SearchFilter(collectionIds)) { Limit = 500, LeaveOutCommonTerms = leaveOut, PrefixTerms = prefixes };
                static IEnumerable<(string, double)> Ranked(IEnumerable<KeywordHit> hits) => hits.Select(h => (h.DocumentKey, Math.Round(h.Score, 9)));
                var hits = await store.KeywordSearchAsync(query, Ct);
                Assert.NotEmpty(hits);
                Assert.Equal(Ranked(await expected.KeywordSearchAsync(query, Ct)), Ranked(hits));
            }
            // "a" is also the beginning of the stems of Arabic, so this search reads the words without the stems.
            foreach (var (terms, prefixes) in new (string[], string[])[]
                {
                    (["alpha"], []), (["gamma"], []), (["seldom"], []), (["seldom", "alpha"], []), (["alpha", "gamma", "delta"], []), (["common", "delta"], []),
                    ([], ["sel"]), (["gamma"], ["sel", "del"]), (["seldom"], ["a"]),
                })
            {
                foreach (var leaveOut in new[] { false, true })
                {
                    await AssertEqualAsync(alone, terms, prefixes, leaveOut, "small");
                    await AssertEqualAsync(both, terms, prefixes, leaveOut, "small", "large");
                }
            }
            // A collection that is not there counts nothing.
            await AssertEqualAsync(alone, ["alpha", "gamma"], [], false, "small", "missing");
            Assert.Empty(await store.KeywordSearchAsync(new KeywordQuery("alpha", ["alpha"], new SearchFilter(["missing"])), Ct));
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task Parallel_writers_of_many_collections_leave_the_right_totals_vectors_and_facts()
    {
        const int collections = 12;
        await using (await OpenAsync("parallel"))
        {
        }
        // The first facts and the first use of each model come from all of them at once.
        await Task.WhenAll(Enumerable.Range(0, collections).Select(number => Task.Run(async () =>
        {
            var id = $"c{number}";
            await using var store = await OpenAsync("parallel");
            await store.UpsertDocumentsAsync([.. Enumerable.Range(0, 6).Select(i => Document(id, $"d{i}", $"words of {id} number {i}", $"f{i}"))], Ct);
            await EmbedAsync(store, id, "shared");
            await store.UpsertDocumentsAsync([Document(id, "d0", "rewritten", "g0")], Ct);
            await store.DeleteDocumentsAsync(id, Source, ["d1", "d2"], Ct);
            await EmbedAsync(store, id, "second");
            Assert.Equal(number + 2, (await store.UpsertStreamedDocumentAsync(
                Document(id, "stream", "") with { Chunks = [] }, StreamAsync(number + 2), Ct)).Written * (number + 2));
        }, Ct)));
        await using var reader = await OpenAsync("parallel");
        for (var number = 0; number < collections; number++)
        {
            var id = $"c{number}";
            var statistics = await reader.GetStatisticsAsync(id, Ct);
            Assert.Equal((5L, 4L + number + 2, 4L), (statistics.Documents, statistics.Chunks, statistics.Facts));
            var facts = await reader.FindFactsAsync(new FactQuery(new SearchFilter([id])), Ct);
            Assert.Equal(["f3", "f4", "f5", "g0"], facts.Items.Select(f => f.Fact.Key).Order(StringComparer.Ordinal));
            Assert.Equal(4, (await reader.ReadVectorsAsync(id, "second", null, 100, Ct)).Items.Count);
        }
        Assert.Equal(2, await PostgreSqlStoreFactory.ScalarAsync<long>($"SELECT count(*) FROM {_factory.SchemaOf("parallel")}.models_2", Ct));
        await AssertTotalsAsync("parallel");
        await reader.DeleteCollectionAsync("c0", Ct);
        Assert.Equal(collections - 1, await PostgreSqlStoreFactory.ScalarAsync<long>($"SELECT count(*) FROM {_factory.SchemaOf("parallel")}.corpus_2", Ct));
        await AssertTotalsAsync("parallel");
    }

    [Fact]
    public async Task Writes_to_the_same_collections_in_another_order_never_block_each_other_for_ever()
    {
        await using var store = await OpenAsync("order");
        await Task.WhenAll(Enumerable.Range(0, 6).Select(writer => Task.Run(async () =>
        {
            for (var i = 0; i < 15; i++)
            {
                string[] ids = ["a", "b", "c"];
                IndexDocument[] documents = [.. ids.Select(id => Document(id, $"{writer}", $"text {i}"))];
                await store.UpsertDocumentsAsync(writer % 2 == 0 ? documents : [.. documents.Reverse()], Ct);
            }
        }, Ct)));
        await AssertTotalsAsync("order");
        Assert.Equal(18, await PostgreSqlStoreFactory.ScalarAsync<long>($"SELECT count(*) FROM {_factory.SchemaOf("order")}.documents_2", Ct));
    }

    [Fact]
    public async Task An_index_of_version_1_is_reset_its_text_removed_and_its_counters_continue()
    {
        var schema = _factory.SchemaOf("version1");
        await PostgreSqlStoreFactory.ExecuteAsync(
            $"""
            CREATE SCHEMA {schema};
            CREATE TABLE {schema}.store_props(name text COLLATE "C" PRIMARY KEY, value text COLLATE "C" NOT NULL);
            INSERT INTO {schema}.store_props VALUES ('schema_version', '1'), ('instance_id', 'before'), ('facts_version', '1');
            CREATE TABLE {schema}.generations(collection_id text COLLATE "C" PRIMARY KEY, generation bigint NOT NULL);
            INSERT INTO {schema}.generations VALUES ('c', 41);
            CREATE SEQUENCE {schema}.chunk_ids;
            SELECT setval('{schema}.chunk_ids', 700);
            CREATE TABLE {schema}.corpus_1(chunks bigint NOT NULL, words bigint NOT NULL);
            INSERT INTO {schema}.corpus_1 VALUES (1, 2);
            CREATE TABLE {schema}.chunks_1(id bigint, text text);
            INSERT INTO {schema}.chunks_1 VALUES (700, 'old text');
            CREATE TABLE {schema}.facts_1(id bigint, fact_key text);
            INSERT INTO {schema}.facts_1 VALUES (1, 'old fact');
            """, Ct);
        // A reader of the old tables does not hold up the reset.
        await using var connection = await PostgreSqlTestServer.DataSource.OpenConnectionAsync(Ct);
        await using var reading = await connection.BeginTransactionAsync(Ct);
        await using var read = connection.CreateCommand();
        read.CommandText = $"SELECT count(*) FROM {schema}.chunks_1";
        Assert.Equal(1L, await read.ExecuteScalarAsync(Ct));

        await using var store = _factory.Create("version1");
        var info = await store.OpenAsync(cancellationToken: Ct).AsTask().WaitAsync(TimeSpan.FromMinutes(1), Ct);
        Assert.Equal((true, 2, "before"), (info.WasReset, info.SchemaVersion, info.PreviousInstanceId));
        Assert.Equal(0, await PostgreSqlStoreFactory.ScalarAsync<long>($"SELECT (SELECT count(*) FROM {schema}.chunks_1) + (SELECT count(*) FROM {schema}.facts_1)", Ct));
        Assert.Equal(42, await store.GetGenerationAsync("c", Ct));
        await store.UpsertDocumentsAsync([Document("c", "new", "text", "fact")], Ct);
        Assert.True((await store.GetPendingEmbeddingsPageAsync("c", "m", null, 10, Ct)).Items.Single().ChunkId > 700);
        Assert.Single((await store.FindFactsAsync(new FactQuery(new SearchFilter(["c"])), Ct)).Items);
        await AssertTotalsAsync("version1");
    }

    /// <summary>The kept totals are those of the chunks, for every collection.</summary>
    private async Task AssertTotalsAsync(string storage)
    {
        var schema = _factory.SchemaOf(storage);
        var counted = await PostgreSqlStoreFactory.ScalarAsync<string>(
            $"SELECT string_agg(row(t.*)::text, ' ' ORDER BY collection_id) FROM (SELECT d.collection_id, count(*), sum(c.word_count) " +
            $"FROM {schema}.chunks_2 c JOIN {schema}.documents_2 d ON d.id = c.document_id GROUP BY d.collection_id) t", Ct);
        Assert.NotNull(counted);
        Assert.Equal(counted, await PostgreSqlStoreFactory.ScalarAsync<string>(
            $"SELECT string_agg(row(t.*)::text, ' ' ORDER BY collection_id) FROM {schema}.corpus_2 t WHERE chunks <> 0 OR words <> 0", Ct));
    }

    private async Task<PostgreSqlIndexStore> OpenAsync(string storage, TimeSpan? writeLockTimeout = null)
    {
        var store = new PostgreSqlIndexStore(PostgreSqlTestServer.DataSource, _factory.SchemaOf(storage))
        {
            WriteLockTimeout = writeLockTimeout ?? TimeSpan.FromMinutes(2),
        };
        await store.OpenAsync(cancellationToken: Ct);
        return store;
    }

    private static async Task EmbedAsync(IndexStoreBase store, string collectionId, string model)
    {
        var pending = (await store.GetPendingEmbeddingsPageAsync(collectionId, model, null, 1_000, Ct)).Items;
        await store.StoreEmbeddingsAsync(collectionId, model, [.. pending.Select(p => new ChunkEmbedding(p.ChunkId, new float[] { 1, 0 }))], Ct);
    }

    private static async IAsyncEnumerable<DocumentChunk> StreamAsync(int count)
    {
        for (var i = 0; i < count; i++)
        {
            await Task.Yield();
            yield return new DocumentChunk(i, $"streamed passage {i}");
        }
    }

    private static FactSet Facts(params string[] keys) => new("reader", "1", [.. keys.Select(key => new DocumentFact("thing", key))]);

    private static IndexDocument Document(string collectionId, string key, string text, string? fact = null) => new()
    {
        CollectionId = collectionId,
        SourceId = Source,
        Key = key,
        Kind = DocumentKind.Text,
        ContentHash = ContentHash.Compute(text),
        Chunks = [new DocumentChunk(0, text)],
        FactSets = fact is null ? null : [Facts(fact)],
    };
}
