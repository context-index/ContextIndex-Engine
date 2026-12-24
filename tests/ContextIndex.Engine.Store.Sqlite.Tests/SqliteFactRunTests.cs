// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Events;
using ContextIndex.Engine.Facts;
using ContextIndex.Engine.Indexing;
using ContextIndex.Engine.Runs;
using ContextIndex.Engine.Storage;
using ContextIndex.Engine.Testing;

namespace ContextIndex.Engine.Store.Sqlite.Tests;

/// <summary>Facts in the index run over the SQLite store.</summary>
[RequiresNative("SQLite")]
public sealed class SqliteFactRunTests : FactRunTests<SqliteStoreFactory>;

/// <summary>The same with encrypted values.</summary>
[RequiresNative("SQLite")]
public sealed class ProtectedSqliteFactRunTests : FactRunTests<ProtectedStoreFactory<SqliteStoreFactory>>;

/// <summary>Queries, walks and links over the SQLite store.</summary>
[RequiresNative("SQLite")]
public sealed class SqliteFactGraphTests : FactGraphTests<SqliteStoreFactory>;

/// <summary>The same with encrypted values.</summary>
[RequiresNative("SQLite")]
public sealed class ProtectedSqliteFactGraphTests : FactGraphTests<ProtectedStoreFactory<SqliteStoreFactory>>;

/// <summary>The facts of the application in a rebuild over the SQLite store.</summary>
[RequiresNative("SQLite")]
public sealed class SqliteFactRebuildTests : FactRebuildTests<SqliteStoreFactory>;

/// <summary>The same with encrypted values.</summary>
[RequiresNative("SQLite")]
public sealed class ProtectedSqliteFactRebuildTests : FactRebuildTests<ProtectedStoreFactory<SqliteStoreFactory>>;

/// <summary>What a run with extractors does with an index that cannot take facts, and with one that has none.</summary>
[RequiresNative("SQLite")]
public sealed class SqliteFactRunSchemaTests : StoreTestBase<SqliteStoreFactory>
{
    private readonly ScriptedConnector _connector = new();
    private readonly RecordingEventSink _events = new();
    private readonly Dictionary<IndexStoreBase, EngineStoreOpenResult> _opened = [];

    private async Task<SyncResult> RunAsync(IndexStoreBase store, StoreUpgradePolicy policy, params IFactExtractor[] extractors)
    {
        if (!_opened.TryGetValue(store, out var opened))
        {
            _opened[store] = opened = await EngineStoreOpener.OpenAsync(store, new EngineStoreOpenOptions { Policy = policy }, null, Ct);
        }
        var options = new IndexPipelineOptions { FactExtractors = extractors, Runner = new IndexRunnerOptions { Events = _events } };
        var result = await new IndexPipeline(store, opened, new InMemoryRunJournal(), options)
            .RunAsync(CollectionA, [ConnectorSource.Create(SourceA, _connector)], cancellationToken: Ct);
        Assert.Null(result.Exception);
        Assert.Equal(IndexRunState.Completed, result.Run.State);
        return result.Sources[0].Documents;
    }

    private async Task<bool> HasFactTablesAsync()
    {
        await using var connection = await EditionFixture.OpenAsync(Factory.PathOf("main"));
        return (await EditionFixture.ReadAsync(connection, "SELECT name FROM sqlite_master WHERE name LIKE 'fact%'")).Count > 0;
    }

    [Fact]
    public async Task Without_the_right_to_create_tables_a_run_goes_on_without_facts_and_says_so_once()
    {
        _connector.Set("a", "thing x", "1");
        await using (var first = Factory.Create("main"))
        {
            await RunAsync(first, StoreUpgradePolicy.AllowUpgrades);
        }
        var extractor = new LineFactExtractor();
        await using var store = Factory.Create("main");
        _connector.Set("b", "thing y", "1");
        for (var round = 0; round < 2; round++)
        {
            var result = await RunAsync(store, StoreUpgradePolicy.NoUpgrades, extractor);
            Assert.Equal((2 - (round == 0 ? 1 : 0), round == 0 ? 1 : 0, 0), (result.Skipped, result.Reindexed, result.FactSets));
            Assert.Empty(result.FactProblems);
        }
        Assert.Empty(extractor.TakeKeys());
        Assert.False(await HasFactTablesAsync());
        Assert.Equal(
            new StoreFeatureUnavailable(StoreFeature.Facts, CapabilityLevel.NotSupported), Assert.Single(_events.OfType<StoreFeatureUnavailable>()));

        // With the right the next run makes them.
        await using var admin = Factory.Create("main");
        var made = await RunAsync(admin, StoreUpgradePolicy.AllowUpgrades, extractor);
        Assert.Equal((2, 2), (made.Unchanged, made.FactSets));
        Assert.True(await HasFactTablesAsync());
    }

    [Fact]
    public async Task A_run_whose_extractors_read_nothing_creates_no_tables()
    {
        _connector.Set("a", "thing x", "1");
        await using var store = Factory.Create("main");
        await RunAsync(store, StoreUpgradePolicy.AllowUpgrades, new LineFactExtractor { Kind = DocumentKind.Markdown });
        var generation = await store.GetGenerationAsync(CollectionA, Ct);
        Assert.Equal(1, (await RunAsync(store, StoreUpgradePolicy.AllowUpgrades, new LineFactExtractor { Kind = DocumentKind.Markdown })).Skipped);
        Assert.Equal(generation, await store.GetGenerationAsync(CollectionA, Ct));
        Assert.False(await HasFactTablesAsync());
        Assert.Empty(_events.OfType<StoreFeatureUnavailable>());
    }

    [Fact]
    public async Task Facts_an_older_engine_made_stale_are_made_again_by_the_next_run()
    {
        _connector.Set("a", "thing x", "1");
        _connector.Set("b", "thing y", "1");
        var extractor = new LineFactExtractor();
        await using var store = Factory.Create("main");
        await RunAsync(store, StoreUpgradePolicy.AllowUpgrades, extractor);
        // As preview.3 writes: the document and the generation, nothing else.
        await EditionFixture.ExecuteAsync(
            Factory.PathOf("main"),
            "UPDATE documents SET change_token = 'older' WHERE doc_key = 'a'; UPDATE generations SET generation = generation + 1;");
        extractor.TakeKeys();
        var result = await RunAsync(store, StoreUpgradePolicy.AllowUpgrades, extractor);
        Assert.Equal((0, 2, 2), (result.Skipped, result.Extracted, result.FactSets));
        Assert.Equal(["a", "b"], extractor.TakeKeys());
        Assert.Equal(2, (await RunAsync(store, StoreUpgradePolicy.AllowUpgrades, extractor)).Skipped);
    }
}
