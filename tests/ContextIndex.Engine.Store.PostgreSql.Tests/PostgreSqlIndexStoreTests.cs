// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Events;
using ContextIndex.Engine.Searching;
using ContextIndex.Engine.Storage;
using ContextIndex.Engine.Testing;
using Npgsql;

namespace ContextIndex.Engine.Store.PostgreSql.Tests;

/// <summary>What the PostgreSQL store does beyond the contract: opening and resetting a schema, exact text, failures, vector indexes.</summary>
public sealed class PostgreSqlIndexStoreTests : IAsyncDisposable
{
    private static readonly Guid Source = Guid.Parse("c5a0f7a2-1d3b-4f0e-8b6c-2e9d4a7b1c01");
    private readonly PostgreSqlStoreFactory _factory = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void Every_virtual_member_of_the_store_contract_is_overridden_and_every_feature_is_native()
    {
        Assert.Empty(StoreCapabilityChecks.MissingOverrides(typeof(PostgreSqlIndexStore)));
        using var source = NpgsqlDataSource.Create("Host=unused.invalid");
        var store = new PostgreSqlIndexStore(source);
        Assert.Equal(StoreCapabilities.AllNative, store.Capabilities);
        Assert.Empty(StoreCapabilityChecks.FindInconsistencies(typeof(PostgreSqlIndexStore), store.Capabilities));
    }

    [Theory]
    [InlineData("")]
    [InlineData("Upper")]
    [InlineData("1st")]
    [InlineData("a b")]
    [InlineData("a\"; DROP SCHEMA public; --")]
    [InlineData("a\n")]
    [InlineData("pg_index")]
    [InlineData("information_schema")]
    [InlineData("a234567890123456789012345678901234567890123456789012345678901234")]
    public void Other_schema_names_are_rejected(string schema)
    {
        using var source = NpgsqlDataSource.Create("Host=unused.invalid");
        Assert.Throws<ArgumentException>(() => new PostgreSqlIndexStore(source, schema));
        Assert.Throws<ArgumentException>(() => new PostgreSqlRunJournal(source, schema));
    }

    [Fact]
    public async Task An_unreachable_server_fails_with_a_code_and_without_its_address_or_user()
    {
        await using var source = NpgsqlDataSource.Create("Host=127.0.0.1;Port=1;Username=secret-user;Password=secret-word;Timeout=2");
        await using var store = new PostgreSqlIndexStore(source);
        var error = await Assert.ThrowsAsync<StoreFailureException>(async () => await store.OpenAsync(cancellationToken: Ct));
        Assert.Equal(EngineMessageCodes.StoreAccessFailed, error.ErrorCode);
        Assert.DoesNotContain("secret", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("127.0.0.1", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("secret-word", error.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("secret", store.ToString()!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_outdated_schema_is_reset_and_reported_never_migrated()
    {
        var old = await CreateWithDocumentAsync("outdated");
        await _factory.MarkSchemaOutdatedAsync("outdated", Ct);
        await using (var noUpgrades = _factory.Create("outdated"))
        {
            var error = await Assert.ThrowsAsync<StoreUnavailableException>(async () =>
                await noUpgrades.OpenAsync(StoreOpenMode.ReadWrite, StoreUpgradePolicy.NoUpgrades, Ct));
            Assert.Equal(EngineMessageCodes.StoreSchemaOutdated, error.ErrorCode);
        }
        Assert.Equal(1, await CountDocumentsAsync("outdated"));

        var events = new RecordingEventSink();
        await using var store = _factory.Create("outdated");
        var info = (await EngineStoreOpener.OpenAsync(store, events: events, cancellationToken: Ct)).Info;
        Assert.True(info.WasReset);
        Assert.False(info.IsSealed);
        Assert.Equal(PostgreSqlIndexStore.SchemaVersion, info.SchemaVersion);
        var reset = Assert.IsType<IndexReset>(Assert.Single(events.Events));
        Assert.Equal((old.InstanceId, info.InstanceId), (reset.PreviousInstanceId, reset.InstanceId));
        Assert.NotEqual(old.InstanceId, info.InstanceId);
        Assert.Equal(0, await CountDocumentsAsync("outdated"));
    }

    [Fact]
    public async Task A_newer_schema_is_never_opened()
    {
        await CreateWithDocumentAsync("newer");
        await _factory.SetSchemaVersionAsync("newer", PostgreSqlIndexStore.SchemaVersion + 1, Ct);
        await using var store = _factory.Create("newer");
        var error = await Assert.ThrowsAsync<StoreUnavailableException>(async () => await store.OpenAsync(cancellationToken: Ct));
        Assert.Equal(EngineMessageCodes.StoreSchemaNewer, error.ErrorCode);
        Assert.Equal(1, await CountDocumentsAsync("newer"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Stores_opening_the_same_schema_together_create_or_reset_it_once(bool outdated)
    {
        if (outdated)
        {
            await CreateWithDocumentAsync("together");
            await _factory.MarkSchemaOutdatedAsync("together", Ct);
        }
        var schema = _factory.SchemaOf("together");
        // Every store has read the old version before any of them resets.
        var waiting = 0;
        var allRead = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        const int count = 4;
        var source = PostgreSqlTestServer.DataSource;
        var resets = await Task.WhenAll(Enumerable.Range(0, count).Select(i => Task.Run(async () =>
        {
            await using var store = new PostgreSqlIndexStore(source, schema)
            {
                BeforeSchemaReset = () =>
                {
                    if (Interlocked.Increment(ref waiting) == count)
                    {
                        allRead.SetResult();
                    }
                    return allRead.Task.WaitAsync(TimeSpan.FromMinutes(2), Ct);
                },
            };
            var info = await store.OpenAsync(cancellationToken: Ct);
            await store.UpsertDocumentsAsync([Document($"store {i}")], Ct);
            return info.WasReset;
        }, Ct)));
        Assert.Equal(outdated ? 1 : 0, resets.Count(wasReset => wasReset));
        Assert.Equal(count, await CountDocumentsAsync("together"));
    }

    [Fact]
    public async Task Creating_one_schema_does_not_hold_up_a_store_in_another_one()
    {
        await using var connection = await PostgreSqlTestServer.DataSource.OpenConnectionAsync(Ct);
        await using var creating = await connection.BeginTransactionAsync(Ct);
        await new PostgreSqlSchema(_factory.SchemaOf("creating")).CreateSchemaAsync(connection, Ct);

        await using var other = await OpenAsync("other");
        await other.UpsertDocumentsAsync([Document("a")], Ct);
        Assert.Equal(1, await CountDocumentsAsync("other"));
    }

    [Fact]
    public async Task Stores_opening_a_new_database_together_install_the_extension_once()
    {
        var name = "contextindex_engine_tests_" + Guid.NewGuid().ToString("N");
        await PostgreSqlStoreFactory.ExecuteAsync($"CREATE DATABASE \"{name}\" ENCODING 'UTF8' TEMPLATE template0", Ct);
        try
        {
            await using var source = PostgreSqlTestServer.CreateDataSource(settings => settings.Database = name);
            var waiting = 0;
            var allRead = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            const int count = 4;
            await Task.WhenAll(Enumerable.Range(0, count).Select(i => Task.Run(async () =>
            {
                await using var store = new PostgreSqlIndexStore(source, $"index_{i}")
                {
                    BeforeSchemaReset = () =>
                    {
                        if (Interlocked.Increment(ref waiting) == count)
                        {
                            allRead.SetResult();
                        }
                        return allRead.Task.WaitAsync(TimeSpan.FromMinutes(2), Ct);
                    },
                };
                await store.OpenAsync(cancellationToken: Ct);
                Assert.Equal(1, (await store.UpsertDocumentsAsync([Document("a")], Ct)).Written);
            }, Ct)));
        }
        finally
        {
            await PostgreSqlStoreFactory.ExecuteAsync($"DROP DATABASE \"{name}\" WITH (FORCE)", CancellationToken.None);
        }
    }

    [Fact]
    public async Task A_schema_with_tables_of_another_application_is_not_taken_over()
    {
        var schema = _factory.SchemaOf("foreign");
        await PostgreSqlStoreFactory.ExecuteAsync($"CREATE SCHEMA {schema}; CREATE TABLE {schema}.documents_2(x int); INSERT INTO {schema}.documents_2 VALUES (7)", Ct);
        await using var store = _factory.Create("foreign");
        await Assert.ThrowsAsync<StoreFailureException>(async () => await store.OpenAsync(cancellationToken: Ct));
        Assert.Equal(7, await PostgreSqlStoreFactory.ScalarAsync<int>($"SELECT x FROM {schema}.documents_2", Ct));
    }

    [Fact]
    public async Task Text_that_postgresql_cannot_store_comes_back_unchanged()
    {
        await using var store = await OpenAsync("exact");
        const string text = "nul \0 substitute \u001A and \u001A0 end";
        await store.UpsertDocumentsAsync(
            [Document("a") with { Title = text, Chunks = [new DocumentChunk(0, text, "word\0other") { HeadingPath = [text] }] }], Ct);
        await store.SetMetaAsync("key", text, Ct);
        var document = await store.FindDocumentAsync("c", Source, "a", Ct);
        Assert.Equal(text, document!.Title);
        var chunk = Assert.Single(await store.GetDocumentChunkPageAsync(document.Id, 0, 10, Ct));
        Assert.Equal(text, chunk.Text);
        Assert.Equal("word\0other", chunk.SearchText);
        Assert.Equal([text], chunk.HeadingPath);
        Assert.Equal(text, await store.GetMetaAsync("key", Ct));
        Assert.Equal(text, await store.GetDocumentContentAsync(document.Id, Ct));
        Assert.Single(await store.KeywordSearchAsync(new KeywordQuery("other", ["other"], new SearchFilter(["c"])), Ct));
    }

    [Fact]
    public async Task Keys_are_stored_as_exact_text()
    {
        await using var store = await OpenAsync("keys");
        await store.UpsertDocumentsAsync([.. KeyVectors.Valid.Values.Select(Document)], Ct);
        await using var command = PostgreSqlTestServer.DataSource.CreateCommand(
            $"SELECT doc_key FROM {_factory.SchemaOf("keys")}.documents_2 ORDER BY id");
        var keys = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct))
        {
            keys.Add(reader.GetString(0));
        }
        Assert.Equal(KeyVectors.Valid.Values, keys);
    }

    [Fact]
    public async Task A_write_waits_for_another_one_only_as_long_as_allowed()
    {
        await using var first = await OpenAsync("busy");
        await using var second = new PostgreSqlIndexStore(PostgreSqlTestServer.DataSource, _factory.SchemaOf("busy"))
        {
            WriteLockTimeout = TimeSpan.FromMilliseconds(200),
        };
        await second.OpenAsync(cancellationToken: Ct);
        var written = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async IAsyncEnumerable<DocumentChunk> Chunks()
        {
            yield return new DocumentChunk(0, "first");
            written.SetResult();
            await release.Task;
            yield return new DocumentChunk(1, "second");
        }
        var streaming = first.UpsertStreamedDocumentAsync(Document("long") with { Chunks = [] }, Chunks(), Ct).AsTask();
        await written.Task.WaitAsync(Ct);
        var error = await Assert.ThrowsAsync<StoreFailureException>(async () => await second.UpsertDocumentsAsync([Document("b")], Ct));
        Assert.Equal(EngineMessageCodes.StoreBusy, error.ErrorCode);
        Assert.Null(await second.FindDocumentAsync("c", Source, "long", Ct));
        release.SetResult();
        Assert.Equal(1, (await streaming).Written);
        await second.UpsertDocumentsAsync([Document("b")], Ct);
        Assert.Equal(2, await CountDocumentsAsync("busy"));
    }

    [Fact]
    public async Task Failures_after_the_open_have_a_code_in_reads_writes_streams_and_snapshots()
    {
        await using var store = new CallCountingIndexStore(_factory.Create("broken"));
        await store.OpenAsync(cancellationToken: Ct);
        await using var live = await store.BeginReadSnapshotAsync("c", Ct);
        var schema = _factory.SchemaOf("broken");
        await PostgreSqlStoreFactory.ExecuteAsync($"DROP TABLE {schema}.documents_2; DROP TABLE {schema}.generations", Ct);
        Func<Task>[] calls =
        [
            async () => await store.FindDocumentAsync("c", Guid.Empty, "a", Ct),
            async () => await store.DeleteCollectionAsync("c", Ct),
            async () =>
            {
                await foreach (var _ in store.LoadVectorsAsync("c", "m", Ct))
                {
                }
            },
            async () => await live.IsCurrentAsync(Ct),
        ];
        foreach (var call in calls)
        {
            var error = await Assert.ThrowsAsync<StoreFailureException>(call);
            Assert.Equal(EngineMessageCodes.StoreFailed, error.ErrorCode);
            Assert.Contains("42P01", error.Message, StringComparison.Ordinal);
            Assert.DoesNotContain(schema, error.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task A_vector_search_that_fails_in_the_store_leaves_the_keyword_results_with_a_warning()
    {
        await using var store = await OpenAsync("vectors");
        await store.UpsertDocumentsAsync([Document("alpha")], Ct);
        await PostgreSqlStoreFactory.ExecuteAsync($"DROP TABLE {_factory.SchemaOf("vectors")}.embeddings_2", Ct);
        using var searcher = new HybridSearcher(store, new HybridSearchOptions
        {
            EmbedderFor = _ => new QueryEmbedder("m", (_, _) => ValueTask.FromResult<ReadOnlyMemory<float>>(new float[] { 1 })),
        });
        var result = await searcher.SearchAsync(new SearchQuery("alpha", ["c"]), Ct);
        Assert.Single(result.Hits);
        Assert.Equal(EngineMessageCodes.SemanticSearchFailed, Assert.Single(result.Warnings).Code);
    }

    // ---------------------------------------------------------------- vectors

    [Fact]
    public async Task Vectors_without_direction_are_never_found_and_others_must_fit_the_query()
    {
        await using var store = await OpenAsync("zero");
        await store.UpsertDocumentsAsync([Document("a"), Document("b")], Ct);
        var ids = (await store.GetPendingEmbeddingsPageAsync("c", "m", null, 10, Ct)).Items.Select(p => p.ChunkId).ToArray();
        await store.StoreEmbeddingsAsync("c", "m", [new(ids[0], new float[] { 0, 0 }), new(ids[1], new float[] { 0, 2 })], Ct);
        var query = new VectorQuery("m", new float[] { 0, 1 }, 10, new SearchFilter(["c"]));
        var hit = Assert.Single(await store.SearchVectorsAsync(query, Ct));
        Assert.Equal((ids[1], 1.0), (hit.ChunkId, hit.Score));
        Assert.Empty(await store.SearchVectorsAsync(query with { Vector = new float[] { 0, 0 } }, Ct));
        Assert.Empty(await store.SearchVectorsAsync(query with { Model = "other" }, Ct));
        await Assert.ThrowsAsync<ArgumentException>(async () => await store.SearchVectorsAsync(query with { Vector = new float[] { 1, 0, 0 } }, Ct));
        await Assert.ThrowsAsync<ArgumentException>(async () =>
            await store.StoreEmbeddingsAsync("c", "m", [new(ids[0], new float[] { float.NaN, 0 })], Ct));
    }

    [Fact]
    public async Task The_approximate_index_is_used_only_above_the_threshold_and_finds_the_nearest_vectors()
    {
        await using var store = new PostgreSqlIndexStore(PostgreSqlTestServer.DataSource, _factory.SchemaOf("hnsw"))
        {
            ApproximateVectorSearchThreshold = 100,
        };
        await store.OpenAsync(cancellationToken: Ct);
        await using var exact = await OpenAsync("hnsw");
        var random = new Random(3);
        float[] Next() => [.. Enumerable.Range(0, 16).Select(_ => (float)(random.NextDouble() * 2 - 1))];
        async Task AddAsync(string prefix, int count)
        {
            await store.UpsertDocumentsAsync([.. Enumerable.Range(0, count).Select(i => Document(prefix + i) with { Kind = i % 10 == 0 ? "rare" : "text" })], Ct);
            var pending = (await store.GetPendingEmbeddingsPageAsync("c", "m", null, 10_000, Ct)).Items;
            await store.StoreEmbeddingsAsync("c", "m", [.. pending.Select(p => new ChunkEmbedding(p.ChunkId, Next()))], Ct);
        }
        await AddAsync("few", 50);
        await store.MaintainVectorIndexAsync("c", "m", Ct);
        Assert.Equal(0L, await CountVectorIndexesAsync("hnsw"));
        await AddAsync("many", 2_000);
        await exact.MaintainVectorIndexAsync("c", "m", Ct);
        Assert.Equal(0L, await CountVectorIndexesAsync("hnsw"));
        await store.MaintainVectorIndexAsync("c", "m", Ct);
        await store.MaintainVectorIndexAsync("c", "m", Ct);
        Assert.Equal(1L, await CountVectorIndexesAsync("hnsw"));

        var found = 0;
        for (var i = 0; i < 20; i++)
        {
            var query = new VectorQuery("m", Next(), 10, new SearchFilter(["c"]) { Kinds = i % 2 == 0 ? null : ["rare"] });
            var expected = await exact.SearchVectorsAsync(query, Ct);
            var actual = await store.SearchVectorsAsync(query, Ct);
            Assert.Equal(10, actual.Count);
            Assert.Equal(actual.OrderByDescending(h => h.Score).ThenBy(h => h.ChunkId), actual);
            found += actual.Intersect(expected).Count();
        }
        Assert.InRange(found, 190, 200);
        Assert.Equal(20, store.ApproximateSearches);
        Assert.Equal(0, exact.ApproximateSearches);
        // More hits than the filter leaves: the exact search answers.
        var rare = new VectorQuery("m", Next(), 500, new SearchFilter(["c"]) { Kinds = ["rare"] });
        Assert.Equal(await exact.SearchVectorsAsync(rare, Ct), await store.SearchVectorsAsync(rare, Ct));
    }

    public ValueTask DisposeAsync() => _factory.DisposeAsync();

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Reusing_vectors_looks_chunks_up_by_their_text_hash(bool hasStatistics)
    {
        const int Passages = 2_000;
        await using var store = await OpenAsync("reuse");
        var documents = Enumerable.Range(0, Passages).Select(i => Document("doc " + i)).ToList();
        await store.UpsertDocumentsAsync([.. documents.Select(d => d with { CollectionId = "old" })], Ct);
        long? cursor = null;
        do
        {
            var page = await store.GetPendingEmbeddingsPageAsync("old", "m", cursor, 1_000, Ct);
            await store.StoreEmbeddingsAsync("old", "m", [.. page.Items.Select(p => new ChunkEmbedding(p.ChunkId, new float[] { 1, 0 }))], Ct);
            cursor = page.NextCursor;
        }
        while (cursor is not null);
        await store.UpsertDocumentsAsync([.. documents.Select(d => d with { CollectionId = "new" })], Ct);

        var tables = new PostgreSqlSchema(_factory.SchemaOf("reuse"));
        if (hasStatistics)
        {
            await PostgreSqlStoreFactory.ExecuteAsync($"ANALYZE {tables.Documents}, {tables.Chunks}, {tables.Embeddings}", Ct);
        }
        await using var command = PostgreSqlTestServer.DataSource.CreateCommand(
            "EXPLAIN (COSTS OFF) " + PostgreSqlIndexStore.ReuseEmbeddingsSql(tables));
        command.Parameters.Add(new NpgsqlParameter { Value = "new" });
        command.Parameters.Add(new NpgsqlParameter { Value = "m" });
        var plan = new List<string>();
        await using (var reader = await command.ExecuteReaderAsync(Ct))
        {
            while (await reader.ReadAsync(Ct))
            {
                plan.Add(reader.GetString(0).Trim());
            }
        }
        Assert.Contains("Index Cond: (text_hash = c.text_hash)", plan);
        Assert.Equal(Passages, await store.ReuseEmbeddingsAsync("new", "m", Ct));
    }

    private async Task<PostgreSqlIndexStore> OpenAsync(string storage)
    {
        var store = (PostgreSqlIndexStore)_factory.Create(storage);
        await store.OpenAsync(cancellationToken: Ct);
        return store;
    }

    private async Task<StoreInfo> CreateWithDocumentAsync(string storage)
    {
        await using var store = _factory.Create(storage);
        var info = await store.OpenAsync(cancellationToken: Ct);
        await store.UpsertDocumentsAsync([Document("doc")], Ct);
        return info;
    }

    private Task<long> CountDocumentsAsync(string storage) =>
        PostgreSqlStoreFactory.ScalarAsync<long>($"SELECT count(*) FROM {_factory.SchemaOf(storage)}.documents_2", Ct);

    /// <summary>Not from the view pg_indexes: it also reads the indexes of other schemas and fails when another test drops one meanwhile.</summary>
    private Task<long> CountVectorIndexesAsync(string storage) => PostgreSqlStoreFactory.ScalarAsync<long>(
        "SELECT count(*) FROM pg_class c JOIN pg_am a ON a.oid = c.relam JOIN pg_namespace n ON n.oid = c.relnamespace " +
        $"WHERE n.nspname = '{_factory.SchemaOf(storage)}' AND c.relkind = 'i' AND a.amname = 'hnsw'", Ct);

    private static IndexDocument Document(string key) => new()
    {
        CollectionId = "c",
        SourceId = Source,
        Key = key,
        Kind = DocumentKind.Text,
        ContentHash = ContentHash.Compute(key),
        Chunks = [new DocumentChunk(0, "text of " + key)],
    };
}
