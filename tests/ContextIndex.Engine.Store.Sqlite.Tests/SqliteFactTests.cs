// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Globalization;
using System.Text;
using ContextIndex.Engine.Events;
using ContextIndex.Engine.Facts;
using ContextIndex.Engine.Indexing;
using ContextIndex.Engine.Rebuilding;
using ContextIndex.Engine.Runs;
using ContextIndex.Engine.Sources;
using ContextIndex.Engine.Storage;
using ContextIndex.Engine.Testing;
using Microsoft.Data.Sqlite;

namespace ContextIndex.Engine.Store.Sqlite.Tests;

[RequiresNative("SQLite")]
public sealed class SqliteFactStoreContractTests : FactStoreContractTests<SqliteStoreFactory>;

[RequiresNative("SQLite")]
public sealed class DecoratedSqliteFactStoreContractTests : FactStoreContractTests<DecoratedSqliteStoreFactory>;

[RequiresNative("SQLite")]
public sealed class ProtectedSqliteFactStoreContractTests : FactStoreContractTests<ProtectedStoreFactory<SqliteStoreFactory>>;

/// <summary>What the SQLite store does with facts beyond the contract: tables on demand, other engines on the same file, editions.</summary>
[RequiresNative("SQLite")]
public sealed class SqliteFactTests : IAsyncDisposable
{
    private static readonly Guid Source = EditionFixture.Source;
    private readonly EditionFixture _fixture = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ValueTask DisposeAsync() => _fixture.DisposeAsync();

    // ---------------------------------------------------------------- the files of preview.3

    [Fact]
    public async Task Only_a_fact_creates_the_tables_of_the_facts()
    {
        await using var store = await _fixture.CreateStoreAsync("new");
        var expected = await SchemaAsync(store.DatabasePath);
        // Nothing about facts that writes no fact creates a table.
        await store.FindFactsAsync(Query(), Ct);
        await store.GetPendingFactsPageAsync("c", "reader", "1", null, 10, Ct);
        await store.DeleteFactSetsAsync("c", "reader", Ct);
        await store.UpsertDocumentsAsync([EditionFixture.Document("a", "changed") with { FactSets = [] }], Ct);
        await store.DeleteDocumentsAsync("c", Source, ["a"], Ct);
        Assert.Equal(expected, await SchemaAsync(store.DatabasePath));

        await WriteAsync(store, "ملف", "k");
        var withFacts = await SchemaAsync(store.DatabasePath);
        Assert.Equal(expected, withFacts.Where(line => !line.Contains("fact", StringComparison.Ordinal)));
        Assert.True(withFacts.Count > expected.Count);
    }

    [Fact]
    public async Task An_index_of_preview_3_keeps_its_rows_and_vectors_when_it_gets_facts()
    {
        var path = CopyOfPreview3("index.db");
        var before = await DumpAsync(path);
        var schema = await SchemaAsync(path);
        await using (var store = new SqliteIndexStore(path))
        {
            var info = await store.OpenAsync(cancellationToken: Ct);
            Assert.False(info.WasReset);
            Assert.Equal(SqliteIndexStore.SchemaVersion, info.UpgradedFromSchemaVersion);
            Assert.Equal(["a", "ملف"], (await store.GetPendingFactsPageAsync("c", "reader", "1", null, 10, Ct)).Items.Select(item => item.Key));
            Assert.Single(await store.KeywordSearchAsync(new KeywordQuery("alpha", ["alpha"], new SearchFilter(["c"])), Ct));
        }
        Assert.Equal(before, await DumpAsync(path));
        // Only the layout changed: the one of a new file.
        await using var fresh = await _fixture.CreateStoreAsync("fresh-layout");
        Assert.NotEqual(schema, await SchemaAsync(path));
        Assert.Equal(Sorted(await SchemaAsync(fresh.DatabasePath)), Sorted(await SchemaAsync(path)));

        await using (var store = await OpenAsync(path))
        {
            await WriteAsync(store, "a", "k1", "k2");
            Assert.Empty((await store.GetPendingEmbeddingsPageAsync("c", "m", null, 10, Ct)).Items);
            Assert.Equal(["k1", "k2"], await KeysAsync(store));
        }
        Assert.Equal(before, await DumpAsync(path));
    }

    [Fact]
    public async Task An_edition_of_preview_3_verifies_and_one_without_facts_still_has_its_hash()
    {
        var path = CopyOfPreview3("edition.db");
        // The private key was thrown away.
        var publicKey = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Preview3", "edition.pub.pem"), Ct);
        var trusted = new TrustedEditionKey(EditionPublicKey.FromPem(publicKey), EditionFixture.Press);
        var old = await EditionVerifier.VerifyAsync(path, [trusted], cancellationToken: Ct);
        Assert.True(old.IsValid, old.ToString());
        // Signed before the manifest named models and parts.
        Assert.Equal((null, null), (old.Manifest!.EmbeddingModels, old.Manifest.Parts));
        await using (var edition = new SqliteIndexStore(path))
        {
            await edition.OpenAsync(StoreOpenMode.ReadOnly, StoreUpgradePolicy.NoUpgrades, Ct);
            Assert.Empty(await KeysAsync(edition));
            Assert.Equal(0, (await edition.GetStatisticsAsync("c", Ct)).Facts);
            Assert.Equal(2, (await edition.GetPendingFactsPageAsync("c", "reader", "1", null, 10, Ct)).Items.Count);
        }

        // The same index sealed by this engine without converting it: schema and content are those of preview.3.
        var index = CopyOfPreview3("index.db");
        await using (var unchanged = new SqliteIndexStore(index))
        {
            await unchanged.OpenAsync(policy: StoreUpgradePolicy.NoUpgrades, cancellationToken: Ct);
            Assert.Equal((old.Manifest!.SchemaHash, old.Manifest.ContentHash), await SealAsync(unchanged, "same"));
        }
        // Converted: the same after its facts were deleted again.
        await using var store = await OpenAsync(index);
        var converted = await SealAsync(store, "converted");
        await store.SealAsync(_fixture.EditionPath("unsigned"), Ct);
        await WriteAsync(store, "a", "k");
        Assert.NotEqual(converted, await SealAsync(store, "with facts"));
        await store.DeleteFactSetsAsync("c", "reader", Ct);
        // The generation is a row of its own in the content, so only the schema can be compared here.
        Assert.Equal(converted.Schema, (await SealAsync(store, "deleted")).Schema);
        Assert.DoesNotContain(await SchemaAsync(_fixture.EditionPath("deleted")), line => line.Contains("fact", StringComparison.Ordinal));
    }

    // ---------------------------------------------------------------- other engines on the same file

    [Fact]
    public async Task An_older_engine_cannot_leave_stale_facts()
    {
        var events = new RecordingEventSink();
        await using var store = await OpenAsync(_fixture.PathOf("shared"), events);
        foreach (var key in new[] { "same", "changed", "deleted" })
        {
            await store.UpsertDocumentsAsync([WithFacts(key, "text of " + key, "fact of " + key)], Ct);
        }
        await store.UpsertDocumentsAsync([WithFacts("other", "text", "other collection") with { CollectionId = "d" }], Ct);
        var deletedId = (await store.FindDocumentAsync("c", Source, "deleted", Ct))!.Id;

        // The statements of preview.3: a changed document, a deleted one, and a new one.
        await EditionFixture.ExecuteAsync(store.DatabasePath,
            """
            BEGIN IMMEDIATE;
            DELETE FROM chunks WHERE document_id = (SELECT id FROM documents WHERE doc_key = 'changed');
            UPDATE documents SET kind = 'text', content_hash = @hash, change_token = NULL, title = NULL, language = NULL,
                analyzer_fingerprint = NULL, attributes = NULL, chunk_count = 0, seen_run = MAX(seen_run, 0) WHERE doc_key = 'changed';
            DELETE FROM chunks WHERE document_id = (SELECT id FROM documents WHERE collection_id = 'c' AND doc_key = 'deleted');
            DELETE FROM documents WHERE collection_id = 'c' AND doc_key = 'deleted';
            DELETE FROM documents WHERE collection_id = 'd';
            INSERT INTO documents(collection_id, source_id, doc_key, kind, content_hash, chunk_count, seen_run)
                VALUES('c', @source, 'new', 'text', @hash, 0, 0);
            INSERT INTO generations(collection_id, generation) VALUES('c', 1) ON CONFLICT(collection_id) DO UPDATE SET generation = generation + 1;
            INSERT INTO generations(collection_id, generation) VALUES('d', 1) ON CONFLICT(collection_id) DO UPDATE SET generation = generation + 1;
            COMMIT;
            """, ("@hash", ContentHash.Compute("written by preview.3")), ("@source", Source.ToString("D")));
        Assert.Equal(deletedId, (await store.FindDocumentAsync("c", Source, "new", Ct))!.Id);

        // Not one stale fact, whoever asks.
        Assert.Empty(await KeysAsync(store, "c", "d"));
        Assert.Empty(await store.GetFactSetStatesAsync("c", Source, Ct));
        Assert.Equal(0, (await store.GetStatisticsAsync("c", Ct)).Facts);
        Assert.Equal(["same", "changed", "new"], (await store.GetPendingFactsPageAsync("c", "reader", "1", null, 10, Ct)).Items.Select(i => i.Key));
        await using (var snapshot = await store.BeginReadSnapshotAsync("c", Ct))
        {
            Assert.Empty(await KeysAsync(snapshot.Reader));
        }
        await store.SealAsync(_fixture.EditionPath("stale"), Ct);
        Assert.DoesNotContain(await SchemaAsync(_fixture.EditionPath("stale")), line => line.Contains("fact", StringComparison.Ordinal));
        Assert.Empty(events.Events);

        // The next write discards them once, and the facts are pending until somebody writes them.
        await store.UpsertDocumentsAsync([WithFacts("same", "text of same", "again")], Ct);
        Assert.Equal(["again"], await KeysAsync(store, "c", "d"));
        Assert.Equal(new FactSetsDiscarded(FactDiscardReason.WrittenByOtherEngine), Assert.Single(events.Events));
        Assert.Equal([["1", "1"]], await RowsAsync(store.DatabasePath, "SELECT (SELECT COUNT(*) FROM facts), (SELECT COUNT(*) FROM fact_sets)"));
        await store.UpsertDocumentsAsync([WithFacts("same", "text of same", "and again")], Ct);
        Assert.Single(events.Events);
    }

    [Fact]
    public async Task A_new_document_with_the_id_of_a_deleted_one_has_none_of_its_facts()
    {
        await using var store = await OpenAsync(_fixture.PathOf("reused"));
        await store.UpsertDocumentsAsync([WithFacts("first", "text", "old")], Ct);
        var id = (await store.FindDocumentAsync("c", Source, "first", Ct))!.Id;
        await store.DeleteDocumentsAsync("c", Source, ["first"], Ct);
        await store.UpsertDocumentsAsync([EditionFixture.Document("second", "text")], Ct);
        Assert.Equal(id, (await store.FindDocumentAsync("c", Source, "second", Ct))!.Id);
        Assert.Empty(await KeysAsync(store));
        Assert.Empty(await store.GetFactSetStatesAsync("c", Source, Ct));
    }

    [Fact]
    public async Task Without_the_right_to_upgrade_a_write_of_facts_fails_and_everything_else_works()
    {
        await using (var store = await _fixture.CreateStoreAsync("fixed"))
        {
        }
        var path = _fixture.PathOf("fixed");
        await using (var fixedStore = new SqliteIndexStore(path))
        {
            await fixedStore.OpenAsync(StoreOpenMode.ReadWrite, StoreUpgradePolicy.NoUpgrades, Ct);
            var error = await Assert.ThrowsAsync<StoreUnavailableException>(() => WriteAsync(fixedStore, "a", "k"));
            Assert.Equal(EngineMessageCodes.StoreSchemaMissing, error.ErrorCode);
            await fixedStore.UpsertDocumentsAsync([EditionFixture.Document("later", "later")], Ct);
            Assert.Empty(await KeysAsync(fixedStore));

            // A program with the right creates them once; the open store then writes too.
            await using var admin = await OpenAsync(path);
            await WriteAsync(admin, "a", "k");
            Assert.Equal(["k"], await KeysAsync(fixedStore));
            await WriteAsync(fixedStore, "later", "l");
            Assert.Equal(["k", "l"], await KeysAsync(admin));
        }
    }

    [Fact]
    public async Task Facts_of_a_newer_engine_are_not_touched()
    {
        await using var store = await OpenAsync(_fixture.PathOf("newer"));
        await store.UpsertDocumentsAsync([WithFacts("a", "text", "k")], Ct);
        await SetVersionAsync(store.DatabasePath, SqliteFactSchema.Version + 1);

        Func<Task>[] members =
        [
            () => KeysAsync(store),
            () => WriteAsync(store, "a", "x"),
            async () => await store.GetFactSetStatesAsync("c", Source, Ct),
            async () => await store.GetPendingFactsPageAsync("c", "reader", "1", null, 1, Ct),
            async () => await store.DeleteFactSetsAsync("c", "reader", Ct),
            async () => await store.SetFactLinksAsync("c", [new FactLinkUpdate(1, null)], Ct),
            async () => await store.UpsertDocumentsAsync([WithFacts("b", "text", "k")], Ct),
        ];
        foreach (var member in members)
        {
            var error = await Assert.ThrowsAsync<StoreUnavailableException>(member);
            Assert.Equal(EngineMessageCodes.StoreSchemaNewer, error.ErrorCode);
        }
        await store.UpsertDocumentsAsync([EditionFixture.Document("b", "text")], Ct);
        await store.DeleteDocumentsAsync("c", Source, ["b"], Ct);
        Assert.Null((await store.GetStatisticsAsync("c", Ct)).Facts);
        Assert.Equal([["1"]], await RowsAsync(store.DatabasePath, "SELECT COUNT(*) FROM facts"));
    }

    [Fact]
    public async Task Facts_of_an_older_layout_are_pending_and_their_ids_are_not_used_again()
    {
        var events = new RecordingEventSink();
        await using var store = await OpenAsync(_fixture.PathOf("older"), events);
        await store.UpsertDocumentsAsync([WithFacts("a", "text", "k1", "k2")], Ct);
        var last = (await store.FindFactsAsync(Query(), Ct)).Items[^1].Id;
        await EditionFixture.ExecuteAsync(store.DatabasePath, "ALTER TABLE facts RENAME COLUMN parent TO something_else;");
        await SetVersionAsync(store.DatabasePath, SqliteFactSchema.Version - 1);

        Assert.Empty(await KeysAsync(store));
        Assert.Single((await store.GetPendingFactsPageAsync("c", "reader", "1", null, 10, Ct)).Items);
        await store.UpsertDocumentsAsync([EditionFixture.Document("b", "text")], Ct);
        Assert.Empty(events.Events);

        await WriteAsync(store, "a", "new");
        Assert.Equal(new FactSetsDiscarded(FactDiscardReason.LayoutOutdated), Assert.Single(events.Events));
        var fact = Assert.Single((await store.FindFactsAsync(Query(), Ct)).Items);
        Assert.True(fact.Id > last);
        Assert.Equal("new", fact.Fact.Key);
    }

    [Fact]
    public async Task A_reset_of_the_index_takes_the_facts_with_it()
    {
        var path = _fixture.PathOf("reset");
        await using (var store = await OpenAsync(path))
        {
            await store.UpsertDocumentsAsync([WithFacts("a", "text", "k")], Ct);
        }
        await EditionFixture.ExecuteAsync(path, SqliteStoreFactory.MakeUnconvertible);
        await using var reset = new SqliteIndexStore(path);
        Assert.True((await reset.OpenAsync(cancellationToken: Ct)).WasReset);
        await using var fresh = await _fixture.CreateStoreAsync("fresh");
        Assert.Equal(await SchemaAsync(fresh.DatabasePath), await SchemaAsync(path));
        await reset.UpsertDocumentsAsync([EditionFixture.Document("a", "text")], Ct);
        Assert.Empty(await KeysAsync(reset));
    }

    // ---------------------------------------------------------------- damaged rows, encrypted values

    [Theory]
    [InlineData("UPDATE facts SET attributes = 'no json'")]
    [InlineData("UPDATE facts SET attributes = '[1]'")]
    [InlineData("UPDATE facts SET attributes = 'null'")]
    [InlineData("UPDATE facts SET attributes = '{\"a\":1}'")]
    [InlineData("UPDATE facts SET kind = X'00FF'")]
    [InlineData("UPDATE facts SET fact_key = X'00'")]
    [InlineData("UPDATE facts SET target = 5.5, name = X'01'")]
    [InlineData("UPDATE facts SET certainty = 'high'")]
    [InlineData("UPDATE facts SET certainty = 9223372036854775807")]
    [InlineData("UPDATE facts SET line_start = 'x'")]
    [InlineData("UPDATE facts SET page = 9000000000")]
    [InlineData("UPDATE facts SET ordinal = 1.5")]
    [InlineData("UPDATE facts SET link_state = X'01'")]
    [InlineData("UPDATE fact_sets SET problem = 'x'")]
    [InlineData("UPDATE fact_sets SET problem = '{}'")]
    [InlineData("UPDATE fact_sets SET producer = X'01'")]
    [InlineData("UPDATE store_props SET value = 'x' WHERE name = 'facts_version'")]
    [InlineData("DROP TABLE facts", EngineMessageCodes.StoreFailed)]
    [InlineData("DROP TABLE fact_state", EngineMessageCodes.StoreFailed)]
    public async Task Damaged_facts_fail_with_a_code(string sql, string code = EngineMessageCodes.StoreDamaged)
    {
        await using var store = await OpenAsync(_fixture.PathOf("damaged"));
        await store.UpsertDocumentsAsync(
            [EditionFixture.Document("a", "text") with
            {
                FactSets =
                [
                    new FactSet("reader", "1", [new DocumentFact("uses", "k")
                    {
                        Target = "t", Lines = new LineRange(1, 2), Link = new FactLink("exact"), Attributes = new Dictionary<string, string> { ["a"] = "b" },
                    }]),
                ],
            }], Ct);
        await EditionFixture.ExecuteAsync(store.DatabasePath, sql);

        var failure = await Assert.ThrowsAsync<StoreFailureException>(async () =>
        {
            await KeysAsync(store);
            await store.GetFactSetStatesAsync("c", Source, Ct);
        });
        Assert.Equal(code, failure.ErrorCode);
        Assert.Equal("text", await store.GetDocumentContentAsync((await store.FindDocumentAsync("c", Source, "a", Ct))!.Id, Ct));
    }

    [Fact]
    public async Task No_fact_value_is_readable_in_the_file()
    {
        await using var factory = new ProtectedStoreFactory<SqliteStoreFactory>();
        string[] secrets = ["Quokkakey", "Quokkatarget", "Quokkaname", "Quokkaparent", "Quokkavalue", "Quokkalinkkey"];
        var fact = new DocumentFact("plain-kind", secrets[0])
        {
            Target = secrets[1], Name = secrets[2], Parent = secrets[3], Attributes = new Dictionary<string, string> { ["plain-name"] = secrets[4] },
            Link = new FactLink("plain-state") { Key = secrets[5] },
        };
        var document = EditionFixture.Document("a", "text") with { FactSets = [new FactSet("plain-producer", "plain-version", [fact, fact])] };
        await using (var store = factory.Create("protected"))
        {
            await store.OpenAsync(cancellationToken: Ct);
            await store.UpsertDocumentsAsync([document], Ct);
            await store.SetFactLinksAsync("c", [new FactLinkUpdate((await store.FindFactsAsync(Query(), Ct)).Items[0].Id, fact.Link)], Ct);
            Assert.Equal(2, (await store.FindFactsAsync(Query() with { Name = "quokkaNAME", Targets = [secrets[5]] }, Ct)).Items.Count);
        }
        await using (var plain = factory.Inner.Create("plain"))
        {
            await plain.OpenAsync(cancellationToken: Ct);
            await plain.UpsertDocumentsAsync([document], Ct);
        }
        SqliteConnection.ClearAllPools();
        var protectedText = await FileTextAsync(factory.Inner.PathOf("protected"));
        var plainText = await FileTextAsync(factory.Inner.PathOf("plain"));
        Assert.All(secrets, secret =>
        {
            Assert.DoesNotContain(secret, protectedText, StringComparison.OrdinalIgnoreCase);
            Assert.Contains(secret, plainText, StringComparison.OrdinalIgnoreCase);
        });
        // What the store filters by stays plain, as documented.
        Assert.All(
            ["plain-kind", "plain-producer", "plain-version", "plain-name", "plain-state"],
            value => Assert.Contains(value, protectedText, StringComparison.Ordinal));
    }

    // ---------------------------------------------------------------- rebuild

    private static async Task<IndexEngine> EngineAsync(IndexStoreBase store, ISourceConnector connector, params IFactExtractor[] extractors)
    {
        var engine = await EngineBuilder.Create().UseStore(store).AddFactExtractors(extractors).OpenAsync(Ct);
        engine.SetCollection(new CollectionSpec("c", [ConnectorSource.Create(Source, connector)]));
        return engine;
    }

    /// <summary>Constraint C1: a rebuild of an index without facts leaves no trace of them in the file.</summary>
    [Fact]
    public async Task A_rebuild_of_an_index_of_preview_3_without_facts_keeps_its_schema()
    {
        var path = CopyOfPreview3("index.db");
        // The first open converts the layout; the rebuild is what must not change the schema.
        await (await OpenAsync(path)).DisposeAsync();
        var schema = await SchemaAsync(path);
        var connector = new ScriptedConnector();
        connector.Set("a", "alpha");
        connector.Set("ملف", "beta");
        await using (var engine = await EngineAsync(new SqliteIndexStore(path), connector))
        {
            var result = await engine.RebuildAsync("c", rebuild: new RebuildOptions { AllowSpaceChange = true }, cancellationToken: Ct);
            Assert.Null(result.Run.Exception);
            Assert.Equal((true, 0L), (result.IsSwapped, result.PendingFactSets));
        }
        Assert.Equal(schema, await SchemaAsync(path));
    }

    /// <summary>Facts of a newer engine: this one cannot read them, and the rebuild does not fail for it.</summary>
    [Fact]
    public async Task A_rebuild_goes_on_when_the_facts_are_those_of_a_newer_engine()
    {
        var path = _fixture.PathOf("newer");
        var connector = new ScriptedConnector();
        connector.Set("a", "alpha");
        await using (var engine = await EngineAsync(new SqliteIndexStore(path), connector, new LineFactExtractor()))
        {
            Assert.Equal(IndexRunState.Completed, (await engine.SyncAsync("c", cancellationToken: Ct)).Run.State);
        }
        await EditionFixture.ExecuteAsync(path, "UPDATE store_props SET value = '99' WHERE name = 'facts_version';");
        await using (var engine = await EngineAsync(new SqliteIndexStore(path), connector))
        {
            var result = await engine.RebuildAsync("c", cancellationToken: Ct);
            Assert.Null(result.Run.Exception);
            Assert.Equal((true, 0L), (result.IsSwapped, result.PendingFactSets));
        }
    }

    /// <summary>Constraint C5: the copy writes the values as protected as they were.</summary>
    [Fact]
    public async Task A_rebuild_leaves_no_fact_value_readable_in_the_file()
    {
        await using var factory = new ProtectedStoreFactory<SqliteStoreFactory>();
        string[] secrets = ["Quokkakey", "Quokkatarget", "Quokkaname", "Quokkaparent", "Quokkavalue", "Quokkalinkkey"];
        var connector = new ScriptedConnector();
        connector.Set("a", "text");
        await using (var engine = await EngineAsync(factory.Create("protected"), connector))
        {
            await engine.SyncAsync("c", cancellationToken: Ct);
            var fact = new DocumentFact("kind", secrets[0])
            {
                Target = secrets[1], Name = secrets[2], Parent = secrets[3], Attributes = new Dictionary<string, string> { ["n"] = secrets[4] },
                Link = new FactLink("exact") { CollectionId = "far", Key = secrets[5] },
            };
            var document = (await engine.Store!.FindDocumentAsync("c", Source, "a", Ct))!;
            await engine.Store.ReplaceFactSetsAsync("c", [new FactSetWrite(Source, "a", document.ContentHash, new FactSet("app", "1", [fact]))], Ct);
            var result = await engine.RebuildAsync("c", cancellationToken: Ct);
            Assert.Equal((true, 0L), (result.IsSwapped, result.PendingFactSets));
            var query = new FactQuery(new SearchFilter(["c"])) { Name = "quokkaNAME", LinkScope = ["far"], Targets = [secrets[5]] };
            Assert.Equal(secrets[4], Assert.Single((await engine.FindFactsAsync(query, cancellationToken: Ct)).Items).Fact.Attributes!["n"]);
        }
        SqliteConnection.ClearAllPools();
        var text = await FileTextAsync(factory.Inner.PathOf("protected"));
        Assert.All(secrets, secret => Assert.DoesNotContain(secret, text, StringComparison.OrdinalIgnoreCase));
    }

    // ---------------------------------------------------------------- editions with facts

    [Fact]
    public async Task An_edition_carries_the_facts_that_fit()
    {
        await using var store = await _fixture.CreateStoreAsync("published");
        await store.UpsertDocumentsAsync(
            [WithFacts("a", "alpha", "k1", "k2"), WithFacts("x", "text", "elsewhere") with { CollectionId = "d" }], Ct);
        // An older engine wrote to one of the collections.
        await EditionFixture.ExecuteAsync(store.DatabasePath, "UPDATE generations SET generation = generation + 1 WHERE collection_id = 'd';");
        var path = _fixture.EditionPath("facts");
        await store.SealSignedAsync(path, _fixture.Signing(), Ct);

        Assert.True((await EditionVerifier.VerifyAsync(path, [_fixture.Trusted], cancellationToken: Ct)).IsValid);
        await using (var edition = new SqliteIndexStore(path))
        {
            await edition.OpenAsync(StoreOpenMode.ReadOnly, StoreUpgradePolicy.NoUpgrades, Ct);
            Assert.Equal(await KeysAsync(store), await KeysAsync(edition));
            Assert.Empty(await KeysAsync(edition, "d"));
            Assert.Equal(2, (await edition.GetStatisticsAsync("c", Ct)).Facts);
            await Assert.ThrowsAsync<StoreReadOnlyException>(() => WriteAsync(edition, "a", "x"));
        }
        Assert.Equal([["2", "1", "1"]], await RowsAsync(path,
            "SELECT (SELECT COUNT(*) FROM facts), (SELECT COUNT(*) FROM fact_sets), (SELECT COUNT(*) FROM fact_state)"));
        SqliteConnection.ClearAllPools();
        Assert.True((await EditionVerifier.VerifyAsync(path, [_fixture.Trusted], cancellationToken: Ct)).IsValid);
    }

    [Theory]
    [InlineData("UPDATE facts SET fact_key = 'other' WHERE id = 1;")]
    [InlineData("UPDATE facts SET certainty = 1;")]
    [InlineData("UPDATE facts SET parent = name, name = NULL;")]
    [InlineData("UPDATE facts SET target = CAST(target AS BLOB);")]
    [InlineData("DELETE FROM facts WHERE id = 1;")]
    [InlineData("INSERT INTO facts(set_id, document_id, kind, fact_key, certainty) VALUES(1, 1, 'uses', 'new', 100);")]
    [InlineData("UPDATE fact_sets SET version = '2';")]
    [InlineData("UPDATE fact_state SET generation = 0;")]
    [InlineData("DELETE FROM store_props WHERE name = 'facts_version';")]
    [InlineData("DROP TABLE fact_state; DROP TABLE facts; DROP TABLE fact_sets; DELETE FROM store_props WHERE name = 'facts_version';")]
    [InlineData("DROP INDEX facts_key;")]
    [InlineData("CREATE INDEX extra ON facts(kind);")]
    [InlineData("ALTER TABLE facts ADD COLUMN extra TEXT;")]
    [InlineData("ALTER TABLE facts ADD COLUMN extra TEXT GENERATED ALWAYS AS (upper(name)) VIRTUAL;")]
    [InlineData("CREATE TRIGGER t AFTER INSERT ON facts BEGIN DELETE FROM chunks; END;")]
    [InlineData("ALTER TABLE facts RENAME TO f2; CREATE VIEW facts AS SELECT * FROM f2;")]
    public async Task Changed_facts_of_an_edition_are_never_valid(string sql)
    {
        await using var store = await _fixture.CreateStoreAsync("tampered");
        await store.UpsertDocumentsAsync(
            [EditionFixture.Document("a", "alpha") with
            {
                FactSets = [new FactSet("reader", "1", [new DocumentFact("uses", "k") { Target = "t", Name = "n" }])],
            }], Ct);
        var path = _fixture.EditionPath("tampered facts");
        await store.SealSignedAsync(path, _fixture.Signing(), Ct);
        await EditionFixture.ExecuteAsync(path, sql);
        SqliteConnection.ClearAllPools();
        var result = await EditionVerifier.VerifyAsync(path, [_fixture.Trusted], cancellationToken: Ct);
        Assert.Equal((EditionStatus.ContentChanged, false), (result.Status, result.IsValid));
    }

    [Theory]
    [InlineData("ALTER TABLE facts RENAME TO f2; CREATE VIEW facts AS SELECT * FROM f2;")]
    [InlineData("DROP INDEX facts_key; CREATE INDEX facts_key ON facts(upper(fact_key));")]
    [InlineData("CREATE TRIGGER t AFTER INSERT ON facts BEGIN DELETE FROM chunks; END;")]
    public async Task An_unsigned_edition_with_another_schema_of_facts_does_not_open(string sql)
    {
        await using var store = await _fixture.CreateStoreAsync("foreign");
        await WriteAsync(store, "a", "k");
        var path = _fixture.EditionPath("foreign");
        await store.SealAsync(path, Ct);
        await EditionFixture.ExecuteAsync(path, sql);
        SqliteConnection.ClearAllPools();
        await using var edition = new SqliteIndexStore(path);
        var error = await Assert.ThrowsAnyAsync<Exception>(async () =>
            await edition.OpenAsync(StoreOpenMode.ReadOnly, StoreUpgradePolicy.NoUpgrades, Ct));
        Assert.IsAssignableFrom<IEngineMessageException>(error);
    }

    // ---------------------------------------------------------------- plans

    [Theory]
    [InlineData("key", "facts_key")]
    [InlineData("keys", "facts_key")]
    [InlineData("target", "facts_target")]
    [InlineData("target", "facts_link")]
    [InlineData("parent", "facts_parent")]
    [InlineData("exact", "facts_name")]
    [InlineData("prefix", "facts_name")]
    [InlineData("document", "facts_set")]
    public async Task A_query_by_a_value_uses_its_index(string condition, string index)
    {
        await using var store = await OpenAsync(_fixture.PathOf("plan"));
        await WriteAsync(store, "a", "k", createDocument: true);
        var query = condition switch
        {
            "key" => Query() with { Keys = ["k"] },
            "keys" => Query() with { Keys = ["k", "l"], Kinds = ["thing"], Producers = ["reader"] },
            "target" => Query() with { Targets = ["k"] },
            "parent" => Query() with { Parent = "k" },
            "exact" => Query() with { Name = "k" },
            "prefix" => Query() with { Name = "k", NameMatch = FactNameMatch.Prefix },
            _ => Query() with { Document = new FactDocumentRef("c", Source, "a") },
        };
        await using var connection = await EditionFixture.OpenAsync(store.DatabasePath);
        await using var command = SqliteIndexStore.FactQueryCommand(connection, query);
        command.CommandText = "EXPLAIN QUERY PLAN " + command.CommandText;
        var plan = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct))
        {
            plan.Add(reader.GetString(3));
        }
        Assert.Contains(plan, line => line.StartsWith("SEARCH f USING INDEX", StringComparison.Ordinal) || line.Contains(index, StringComparison.Ordinal));
        Assert.Contains(index, string.Join('\n', plan), StringComparison.Ordinal);
        Assert.DoesNotContain(plan, line => line.StartsWith("SCAN f", StringComparison.Ordinal));
    }

    // ---------------------------------------------------------------- helpers

    private static FactQuery Query(params string[] collections) => new(new SearchFilter(collections.Length == 0 ? ["c"] : collections));

    private static async Task<List<string>> KeysAsync(IndexStoreBase store, params string[] collections) =>
        [.. (await store.FindFactsAsync(Query(collections), Ct)).Items.Select(fact => fact.Fact.Key).Order(StringComparer.Ordinal)];

    private static IndexDocument WithFacts(string key, string text, params string[] facts) => EditionFixture.Document(key, text) with
    {
        FactSets = [Set(facts)],
    };

    private static FactSet Set(params string[] facts) => new("reader", "1", [.. facts.Select(fact => new DocumentFact("thing", fact))]);

    /// <summary>Writes facts for a stored document, as an application does.</summary>
    private static async Task WriteAsync(IndexStoreBase store, string key, params string[] facts) => await WriteAsync(store, key, facts, false);

    private static Task WriteAsync(IndexStoreBase store, string key, string fact, bool createDocument) =>
        WriteAsync(store, key, [fact], createDocument);

    private static async Task WriteAsync(IndexStoreBase store, string key, string[] facts, bool createDocument)
    {
        if (createDocument)
        {
            await store.UpsertDocumentsAsync([EditionFixture.Document(key, "text")], Ct);
        }
        var document = (await store.FindDocumentAsync("c", Source, key, Ct))!;
        var result = await store.ReplaceFactSetsAsync("c", [new FactSetWrite(Source, key, document.ContentHash, Set(facts))], Ct);
        Assert.Equal(1, result.Written);
    }

    private static async Task<SqliteIndexStore> OpenAsync(string path, IEngineEventSink? events = null)
    {
        var store = new SqliteIndexStore(path) { Events = events };
        await store.OpenAsync(cancellationToken: Ct);
        return store;
    }

    private async Task<(string Schema, string Content)> SealAsync(SqliteIndexStore store, string name)
    {
        var path = _fixture.EditionPath(name);
        await store.SealSignedAsync(path, _fixture.Signing(), Ct);
        var result = await EditionVerifier.VerifyAsync(path, [_fixture.Trusted], cancellationToken: Ct);
        Assert.True(result.IsValid, result.ToString());
        return (result.Manifest!.SchemaHash, result.Manifest.ContentHash);
    }

    private string CopyOfPreview3(string name)
    {
        var copy = Path.Combine(_fixture.Folder, $"preview3-{Guid.NewGuid():N}-{name}");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Preview3", name), copy);
        File.SetAttributes(copy, FileAttributes.Normal);
        return copy;
    }

    private static Task SetVersionAsync(string path, int version) => EditionFixture.ExecuteAsync(
        path, "UPDATE store_props SET value = @v WHERE name = 'facts_version';", ("@v", version.ToString(CultureInfo.InvariantCulture)));

    private static async Task<List<string[]>> RowsAsync(string path, string sql)
    {
        await using var connection = await EditionFixture.OpenAsync(path);
        return await EditionFixture.ReadAsync(connection, sql);
    }

    /// <summary>All definitions in the file with single spaces, because the line breaks are those of the computer that built the engine.</summary>
    private static async Task<List<string>> SchemaAsync(string path) =>
        [.. (await RowsAsync(path, "SELECT type || ' ' || name || ' ' || ifnull(sql, '') FROM sqlite_master WHERE name <> 'edition_manifest' ORDER BY type, name"))
            .Select(row => string.Join(' ', row[0].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))),
            .. (await RowsAsync(path, "PRAGMA user_version")).Select(row => "version " + row[0])];

    private static List<string> Sorted(List<string> lines) => [.. lines.Order(StringComparer.Ordinal)];

    /// <summary>The rows an application must not lose: documents, passages, vectors and the instance id, with their ids.</summary>
    private static async Task<List<string>> DumpAsync(string path)
    {
        var rows = new List<string>();
        foreach (var table in new[] { "documents", "chunks", "embeddings", "chunks_fts", "meta", "store_props WHERE name <> 'facts_version'" })
        {
            rows.AddRange((await RowsAsync(path, $"SELECT * FROM {table}")).Select(row => table + ": " + string.Join('|', row)));
        }
        return rows;
    }

    private static async Task<string> FileTextAsync(string path)
    {
        var text = new StringBuilder();
        foreach (var file in new[] { path, path + "-wal" }.Where(File.Exists))
        {
            text.Append(Encoding.UTF8.GetString(await File.ReadAllBytesAsync(file, Ct)));
        }
        return text.ToString();
    }
}
