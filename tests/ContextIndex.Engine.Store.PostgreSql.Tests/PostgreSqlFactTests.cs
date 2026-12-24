// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Globalization;
using ContextIndex.Engine.Events;
using ContextIndex.Engine.Facts;
using ContextIndex.Engine.Storage;
using ContextIndex.Engine.Testing;

namespace ContextIndex.Engine.Store.PostgreSql.Tests;

public sealed class PostgreSqlFactStoreContractTests : FactStoreContractTests<PostgreSqlStoreFactory>;

public sealed class DecoratedPostgreSqlFactStoreContractTests : FactStoreContractTests<DecoratedPostgreSqlStoreFactory>;

public sealed class ProtectedPostgreSqlFactStoreContractTests : FactStoreContractTests<ProtectedStoreFactory<PostgreSqlStoreFactory>>;

/// <summary>What the PostgreSQL store does with facts beyond the contract: tables on demand while others read, two engine versions at once.</summary>
public sealed class PostgreSqlFactTests : IAsyncDisposable
{
    private static readonly Guid Source = Guid.Parse("c5a0f7a2-1d3b-4f0e-8b6c-2e9d4a7b1c01");
    private readonly PostgreSqlStoreFactory _factory = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ValueTask DisposeAsync() => _factory.DisposeAsync();

    [Fact]
    public async Task The_first_facts_create_the_tables_and_leave_the_others_alone()
    {
        await using var store = await OpenAsync("tables");
        await store.UpsertDocumentsAsync([Document("a", "text")], Ct);
        await store.GetPendingFactsPageAsync("c", "reader", "1", null, 10, Ct);
        await store.DeleteFactSetsAsync("c", "reader", Ct);
        var before = await DefinitionsAsync("tables");
        Assert.DoesNotContain("fact", before, StringComparison.Ordinal);

        await WriteAsync(store, "a", "k");
        Assert.NotEqual(before, await DefinitionsAsync("tables"));
        Assert.Equal(before, await DefinitionsAsync("tables", "AND c.relname NOT LIKE 'fact%'"));
        Assert.Equal(
            PostgreSqlIndexStore.SchemaVersion.ToString(CultureInfo.InvariantCulture),
            await PostgreSqlStoreFactory.ScalarAsync<string>(
                $"SELECT value FROM {_factory.SchemaOf("tables")}.store_props WHERE name = 'schema_version'", Ct));
    }

    [Fact]
    public async Task Tables_are_created_while_others_read()
    {
        await using var store = await OpenAsync("readers");
        await store.UpsertDocumentsAsync([Document("a", "text")], Ct);
        // A held snapshot is an open transaction that has read from the tables.
        await using var snapshot = await store.BeginReadSnapshotAsync("c", Ct);
        await snapshot.Reader.FindDocumentAsync("c", Source, "a", Ct);
        await snapshot.Reader.KeywordSearchAsync(new KeywordQuery("text", ["text"], new SearchFilter(["c"])), Ct);

        await WriteAsync(store, "a", "k").WaitAsync(TimeSpan.FromSeconds(60), Ct);
        Assert.Equal(["k"], await KeysAsync(store));
        Assert.Empty(await KeysAsync(snapshot.Reader));

        // The same for tables of an older layout, which are emptied.
        await using var second = await store.BeginReadSnapshotAsync("c", Ct);
        Assert.Equal(["k"], await KeysAsync(second.Reader));
        await SetVersionAsync("readers", PostgreSqlFactSchema.Version - 1);
        await WriteAsync(store, "a", "new").WaitAsync(TimeSpan.FromSeconds(60), Ct);
        Assert.Equal(["new"], await KeysAsync(store));
        Assert.Equal(["k"], await KeysAsync(second.Reader));
    }

    [Fact]
    public async Task Stores_that_write_the_first_facts_together_create_the_tables_once()
    {
        const int count = 4;
        await using (var store = await OpenAsync("together"))
        {
            await store.UpsertDocumentsAsync([.. Enumerable.Range(0, count).Select(i => Document($"d{i}", "text"))], Ct);
        }
        await Task.WhenAll(Enumerable.Range(0, count).Select(i => Task.Run(async () =>
        {
            await using var store = await OpenAsync("together");
            await WriteAsync(store, $"d{i}", $"k{i}");
        }, Ct)));
        await using var reader = await OpenAsync("together");
        Assert.Equal(["k0", "k1", "k2", "k3"], await KeysAsync(reader));
    }

    [Fact]
    public async Task An_older_engine_cannot_leave_stale_facts()
    {
        var events = new RecordingEventSink();
        await using var store = await OpenAsync("shared", events);
        await store.UpsertDocumentsAsync(
        [
            WithFacts("same", "1", "f1"), WithFacts("changed", "2", "f2"), WithFacts("deleted", "3", "f3"),
            WithFacts("other", "4", "f4") with { CollectionId = "d" },
        ], Ct);
        await OldEngineAsync("shared",
            "DELETE FROM {0}.documents_1 WHERE doc_key = 'deleted'",
            "UPDATE {0}.documents_1 SET content_hash = repeat('0', 64) WHERE doc_key = 'changed'");

        Assert.Empty(await KeysAsync(store));
        Assert.Equal(["f4"], await KeysAsync(store, "d"));
        Assert.Empty(await store.GetFactSetStatesAsync("c", Source, Ct));
        Assert.Equal(0, (await store.GetStatisticsAsync("c", Ct)).Facts);
        Assert.Equal(["same", "changed"], (await store.GetPendingFactsPageAsync("c", "reader", "1", null, 10, Ct)).Items.Select(i => i.Key));
        await using (var snapshot = await store.BeginReadSnapshotAsync("c", Ct))
        {
            Assert.Empty(await KeysAsync(snapshot.Reader));
        }
        Assert.Empty(events.Events);

        await store.UpsertDocumentsAsync([WithFacts("same", "1", "again")], Ct);
        Assert.Equal(["again"], await KeysAsync(store));
        Assert.Equal(["f4"], await KeysAsync(store, "d"));
        Assert.Equal(new FactSetsDiscarded(FactDiscardReason.WrittenByOtherEngine), Assert.Single(events.Events));
        Assert.Equal(2, await PostgreSqlStoreFactory.ScalarAsync<long>($"SELECT count(*) FROM {_factory.SchemaOf("shared")}.facts_1", Ct));
    }

    [Fact]
    public async Task Two_engine_versions_at_once_never_show_a_fact_of_another_text()
    {
        await using var store = await OpenAsync("rolling");
        await using var reader = await OpenAsync("rolling");
        await store.UpsertDocumentsAsync([WithFacts("a", "text 0", "text 0")], Ct);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        // The older engine changes the text again and again and knows nothing of facts; the new one writes text and fact together.
        var old = Task.Run(async () =>
        {
            for (var i = 1; !stop.IsCancellationRequested; i++)
            {
                await OldEngineAsync("rolling", $"UPDATE {{0}}.documents_1 SET content_hash = '{ContentHash.Compute($"old {i}")}' WHERE doc_key = 'a'");
            }
        }, Ct);
        var current = Task.Run(async () =>
        {
            for (var i = 1; i <= 60; i++)
            {
                await store.UpsertDocumentsAsync([WithFacts("a", $"text {i}", $"text {i}")], Ct);
            }
        }, Ct);
        var seen = 0;
        try
        {
            while (!current.IsCompleted)
            {
                await using var snapshot = await reader.BeginReadSnapshotAsync("c", Ct);
                var hash = (await snapshot.Reader.FindDocumentAsync("c", Source, "a", Ct))!.ContentHash;
                foreach (var key in await KeysAsync(snapshot.Reader))
                {
                    seen++;
                    Assert.Equal(hash, ContentHash.Compute(key));
                }
            }
            await current;
        }
        finally
        {
            await stop.CancelAsync();
            await old;
        }
        TestContext.Current.TestOutputHelper?.WriteLine($"{seen} facts seen");
        await store.UpsertDocumentsAsync([WithFacts("a", "last", "last")], Ct);
        Assert.Equal(["last"], await KeysAsync(reader));
    }

    [Fact]
    public async Task Without_the_right_to_upgrade_a_write_of_facts_fails_and_everything_else_works()
    {
        await using (var store = await OpenAsync("fixed"))
        {
            await store.UpsertDocumentsAsync([Document("a", "text")], Ct);
        }
        await using var fixedStore = _factory.Create("fixed");
        await fixedStore.OpenAsync(StoreOpenMode.ReadWrite, StoreUpgradePolicy.NoUpgrades, Ct);
        var error = await Assert.ThrowsAsync<StoreUnavailableException>(() => WriteAsync(fixedStore, "a", "k"));
        Assert.Equal(EngineMessageCodes.StoreSchemaMissing, error.ErrorCode);
        await fixedStore.UpsertDocumentsAsync([Document("b", "text")], Ct);

        await using var admin = await OpenAsync("fixed");
        await WriteAsync(admin, "a", "k");
        await WriteAsync(fixedStore, "b", "l");
        Assert.Equal(["k", "l"], await KeysAsync(fixedStore));
    }

    [Fact]
    public async Task Facts_of_a_newer_engine_are_not_touched_and_those_of_an_older_layout_are_pending()
    {
        var events = new RecordingEventSink();
        await using var store = await OpenAsync("versions", events);
        await store.UpsertDocumentsAsync([WithFacts("a", "text", "k")], Ct);
        await SetVersionAsync("versions", PostgreSqlFactSchema.Version + 1);
        Func<Task>[] members =
        [
            () => KeysAsync(store),
            () => WriteAsync(store, "a", "x"),
            async () => await store.GetFactSetStatesAsync("c", Source, Ct),
            async () => await store.GetPendingFactsPageAsync("c", "reader", "1", null, 1, Ct),
            async () => await store.DeleteFactSetsAsync("c", "reader", Ct),
            async () => await store.SetFactLinksAsync("c", [new FactLinkUpdate(1, null)], Ct),
        ];
        foreach (var member in members)
        {
            var error = await Assert.ThrowsAsync<StoreUnavailableException>(member);
            Assert.Equal(EngineMessageCodes.StoreSchemaNewer, error.ErrorCode);
        }
        await store.UpsertDocumentsAsync([Document("b", "text")], Ct);
        Assert.Null((await store.GetStatisticsAsync("c", Ct)).Facts);

        await SetVersionAsync("versions", PostgreSqlFactSchema.Version - 1);
        Assert.Empty(await KeysAsync(store));
        Assert.Equal(2, (await store.GetPendingFactsPageAsync("c", "reader", "1", null, 10, Ct)).Items.Count);
        await WriteAsync(store, "b", "new");
        Assert.Equal(["new"], await KeysAsync(store));
        Assert.Equal(new FactSetsDiscarded(FactDiscardReason.LayoutOutdated), Assert.Single(events.Events));
    }

    [Fact]
    public async Task A_reset_of_the_index_takes_the_facts_with_it()
    {
        await using (var store = await OpenAsync("reset"))
        {
            await store.UpsertDocumentsAsync([WithFacts("a", "text", "k")], Ct);
        }
        await _factory.MarkSchemaOutdatedAsync("reset", Ct);
        await using var reset = _factory.Create("reset");
        Assert.True((await reset.OpenAsync(cancellationToken: Ct)).WasReset);
        Assert.Empty(await KeysAsync(reset));
        await reset.UpsertDocumentsAsync([WithFacts("a", "text", "new")], Ct);
        Assert.Equal(["new"], await KeysAsync(reset));
        Assert.Equal(1, await PostgreSqlStoreFactory.ScalarAsync<long>($"SELECT count(*) FROM {_factory.SchemaOf("reset")}.facts_1", Ct));
    }

    /// <summary>Four bytes for each of 1,024 letters: more than an entry of a B-tree holds.</summary>
    [Fact]
    public async Task The_longest_values_are_stored_and_found()
    {
        await using var store = await OpenAsync("long");
        var random = new Random(1);
        // Random letters: a repeated one would be compressed until it fits.
        string Long() => string.Concat(Enumerable.Range(0, FactRules.MaxKeyLength).Select(_ => (char)random.Next(0x4E00, 0x9F00)));
        var fact = new DocumentFact("uses", Long()) { Target = Long(), Name = Long(), Parent = Long(), Link = new FactLink("exact") { Key = Long() } };
        await store.UpsertDocumentsAsync([Document("a", "text") with { FactSets = [new FactSet("reader", "1", [fact])] }], Ct);
        FactQuery[] queries =
        [
            Query() with { Keys = [fact.Key] },
            Query() with { Targets = [fact.Target] },
            Query() with { Targets = [fact.Link.Key!] },
            Query() with { Parent = fact.Parent },
            Query() with { Name = fact.Name },
            Query() with { Name = fact.Name[..900], NameMatch = FactNameMatch.Prefix },
            Query() with { Name = fact.Name[1..1000], NameMatch = FactNameMatch.Contains },
        ];
        foreach (var query in queries)
        {
            Assert.Equal(fact, Assert.Single((await store.FindFactsAsync(query, Ct)).Items).Fact);
        }
        Assert.Empty((await store.FindFactsAsync(Query() with { Name = fact.Name[..900] + "x", NameMatch = FactNameMatch.Prefix }, Ct)).Items);
    }

    [Theory]
    [InlineData("key", "fact_key")]
    [InlineData("target", "target")]
    [InlineData("parent", "parent")]
    [InlineData("exact", "left")]
    [InlineData("prefix", "left")]
    public async Task A_query_by_a_value_can_use_its_index(string condition, string column)
    {
        await using var store = await OpenAsync("plan");
        await store.UpsertDocumentsAsync([Document("a", "text") with
        {
            FactSets = [new FactSet("reader", "1", [.. Enumerable.Range(0, 5_000).Select(i =>
                new DocumentFact("uses", $"k{i}") { Target = $"t{i}", Name = $"n{i}", Parent = $"p{i}" })])],
        }], Ct);
        var schema = _factory.SchemaOf("plan");
        await PostgreSqlStoreFactory.ExecuteAsync($"ANALYZE {schema}.facts_1; ANALYZE {schema}.fact_sets_1; ANALYZE {schema}.documents_1", Ct);
        var query = condition switch
        {
            "key" => Query() with { Keys = ["k4000"] },
            "target" => Query() with { Targets = ["t4000"] },
            "parent" => Query() with { Parent = "p4000" },
            "exact" => Query() with { Name = "n4000" },
            _ => Query() with { Name = "n4000", NameMatch = FactNameMatch.Prefix },
        };
        await using var connection = await PostgreSqlTestServer.DataSource.OpenConnectionAsync(Ct);
        await using var command = ((PostgreSqlIndexStore)store).FactQueryCommand(connection, query);
        command.CommandText = "EXPLAIN " + command.CommandText;
        var plan = new List<string>();
        await using (var reader = await command.ExecuteReaderAsync(Ct))
        {
            while (await reader.ReadAsync(Ct))
            {
                plan.Add(reader.GetString(0));
            }
        }
        var text = string.Join('\n', plan);
        Assert.Contains($"facts_1_{column}", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Seq Scan on facts_1", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("UPDATE {0}.facts_1 SET attributes = 'no json'")]
    [InlineData("UPDATE {0}.facts_1 SET attributes = '[1]'")]
    [InlineData("UPDATE {0}.fact_sets_1 SET problem = '{{}}'")]
    [InlineData("UPDATE {0}.store_props SET value = 'x' WHERE name = 'facts_version'")]
    [InlineData("DROP TABLE {0}.facts_1", EngineMessageCodes.StoreFailed)]
    public async Task Wrong_values_in_the_rows_fail_with_a_code(string sql, string code = EngineMessageCodes.StoreDamaged)
    {
        await using var store = await OpenAsync("damaged");
        await store.UpsertDocumentsAsync([WithFacts("a", "text", "k")], Ct);
        await PostgreSqlStoreFactory.ExecuteAsync(string.Format(CultureInfo.InvariantCulture, sql, _factory.SchemaOf("damaged")), Ct);
        var failure = await Assert.ThrowsAsync<StoreFailureException>(async () =>
        {
            await KeysAsync(store);
            await store.GetFactSetStatesAsync("c", Source, Ct);
        });
        Assert.Equal(code, failure.ErrorCode);
    }

    // ---------------------------------------------------------------- helpers

    private static FactQuery Query(params string[] collections) => new(new SearchFilter(collections.Length == 0 ? ["c"] : collections));

    private static async Task<List<string>> KeysAsync(IndexStoreBase store, params string[] collections) =>
        [.. (await store.FindFactsAsync(Query(collections), Ct)).Items.Select(fact => fact.Fact.Key).Order(StringComparer.Ordinal)];

    private static IndexDocument Document(string key, string text) => new()
    {
        CollectionId = "c", SourceId = Source, Key = key, Kind = DocumentKind.Text, ContentHash = ContentHash.Compute(text),
        Chunks = [new DocumentChunk(0, text)],
    };

    private static IndexDocument WithFacts(string key, string text, params string[] facts) => Document(key, text) with
    {
        FactSets = [Set(facts)],
    };

    private static FactSet Set(params string[] facts) => new("reader", "1", [.. facts.Select(fact => new DocumentFact("thing", fact))]);

    private static async Task WriteAsync(IndexStoreBase store, string key, params string[] facts)
    {
        var document = (await store.FindDocumentAsync("c", Source, key, Ct))!;
        var result = await store.ReplaceFactSetsAsync("c", [new FactSetWrite(Source, key, document.ContentHash, Set(facts))], Ct);
        Assert.Equal(1, result.Written);
    }

    private async Task<IndexStoreBase> OpenAsync(string storage, IEngineEventSink? events = null)
    {
        var store = new PostgreSqlIndexStore(PostgreSqlTestServer.DataSource, _factory.SchemaOf(storage)) { Events = events };
        await store.OpenAsync(cancellationToken: Ct);
        return store;
    }

    /// <summary>A write of an engine without facts: under the same lock, and with the generation as the last step.</summary>
    private async Task OldEngineAsync(string storage, params string[] statements)
    {
        var schema = _factory.SchemaOf(storage);
        await using var connection = await PostgreSqlTestServer.DataSource.OpenConnectionAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        foreach (var statement in (string[])
            [$"SELECT pg_advisory_xact_lock({new PostgreSqlSchema(schema).WriteLock.ToString(CultureInfo.InvariantCulture)})", .. statements,
             "UPDATE {0}.generations SET generation = generation + 1 WHERE collection_id = 'c'"])
        {
            await using var command = connection.CreateCommand();
            command.CommandText = string.Format(CultureInfo.InvariantCulture, statement, schema);
            await command.ExecuteNonQueryAsync(Ct);
        }
        await transaction.CommitAsync(Ct);
    }

    private Task SetVersionAsync(string storage, int version) => PostgreSqlStoreFactory.ExecuteAsync(
        $"UPDATE {_factory.SchemaOf(storage)}.store_props SET value = '{version.ToString(CultureInfo.InvariantCulture)}' WHERE name = 'facts_version'", Ct);

    /// <summary>Tables, columns and indexes of the schema as text.</summary>
    private async Task<string> DefinitionsAsync(string storage, string condition = "") => (await PostgreSqlStoreFactory.ScalarAsync<string>(
        $"""
        SELECT string_agg(c.relname || ' ' || c.relkind::text || ' ' || coalesce(pg_get_indexdef(i.indexrelid), '') || ' ' || coalesce(
            (SELECT string_agg(a.attname || ':' || a.atttypid::regtype::text, ',' ORDER BY a.attnum) FROM pg_attribute a WHERE a.attrelid = c.oid AND a.attnum > 0), ''),
            chr(10) ORDER BY c.relname)
        FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace LEFT JOIN pg_index i ON i.indexrelid = c.oid
        WHERE n.nspname = '{_factory.SchemaOf(storage)}' {condition}
        """, Ct))!;
}

/// <summary>Facts in the index run over PostgreSQL schemas.</summary>
public sealed class PostgreSqlFactRunTests : FactRunTests<PostgreSqlStoreFactory>;

/// <summary>Queries, walks and links over PostgreSQL schemas.</summary>
public sealed class PostgreSqlFactGraphTests : FactGraphTests<PostgreSqlStoreFactory>;

/// <summary>The facts of the application in a rebuild over PostgreSQL schemas.</summary>
public sealed class PostgreSqlFactRebuildTests : FactRebuildTests<PostgreSqlStoreFactory>;
