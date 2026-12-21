// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Events;
using ContextIndex.Engine.Indexing;
using ContextIndex.Engine.Searching;
using ContextIndex.Engine.Sources;
using ContextIndex.Engine.Storage;
using ContextIndex.Engine.Testing;

namespace ContextIndex.Engine.Store.Sqlite.Tests;

/// <summary>Builder and rebuild over the SQLite store.</summary>
[RequiresNative("SQLite")]
public sealed class SqliteRebuildTests : RebuildTests<SqliteStoreFactory>
{
    // TEMPORARY stress loop (removed before the branch is finished): the same guarantee over SQLite, for comparison.
    public static TheoryData<int> StressRounds => [.. Enumerable.Range(1, 100)];

    [Theory]
    [MemberData(nameof(StressRounds))]
    public Task Stress_searches_never_see_anything_but_one_complete_version(int round) =>
        round > 0 ? Searches_never_see_anything_but_one_complete_version() : Task.CompletedTask;

    [Fact]
    public async Task A_built_index_can_be_sealed_and_shipped()
    {
        var connector = new ScriptedConnector();
        connector.Set("a", "alpha");
        var edition = Factory.PathOf("docs-edition");
        await using (var store = new SqliteIndexStore(Factory.PathOf("work")))
        {
            var result = await IndexBuilder.Create("docs")
                .AddSource(ConnectorSource.Create(SourceA, connector)).UseStore(store).BuildAsync(cancellationToken: Ct);
            Assert.True(result.IsSwapped);
            await store.SealAsync(edition, Ct);
        }
        await using var engine = await EngineBuilder.Create()
            .UseStore(new SqliteIndexStore(edition), StoreOpenMode.ReadOnly).OpenAsync(Ct);
        Assert.False(engine.RebuildRequired);
        var hit = Assert.Single((await engine.SearchAsync(new SearchQuery("alpha", ["docs"]), Ct)).Hits);
        Assert.Equal(("docs", "a"), (hit.Citation.Passage.CollectionId, hit.Citation.Passage.DocumentKey));
    }

}

/// <summary>The tests that measure the memory of the process run alone.</summary>
[CollectionDefinition(nameof(MemoryMeasurement), DisableParallelization = true)]
public sealed class MemoryMeasurement;

/// <summary>A large index over the SQLite store.</summary>
[RequiresNative("SQLite")]
[Collection(nameof(MemoryMeasurement))]
public sealed class SqliteLargeRebuildTests : StoreTestBase<SqliteStoreFactory>
{
    /// <summary>10,000 documents with about 160 million characters, made when they are read.</summary>
    private sealed class LargeConnector(int documents) : ISourceConnector
    {
        public string Id => "large";

        public ValueTask<SourceScan> ScanAsync(CancellationToken cancellationToken = default) => ValueTask.FromResult(
            new SourceScan([.. Enumerable.Range(0, documents).Select(i => new SourceEntry($"doc {i:D5}", "1"))]));

        public ValueTask<SourceContent> ReadAsync(SourceEntry entry, CancellationToken cancellationToken = default)
        {
            var number = entry.Key[4..];
            var line = $"Passage of document{number} with the same words again and again, كتاب Straße.\n";
            return ValueTask.FromResult(SourceContent.FromText(string.Concat(Enumerable.Repeat(line, 16_000 / line.Length))));
        }
    }

    private sealed class Progress(Action<RebuildProgress> report) : IProgress<RebuildProgress>
    {
        public void Report(RebuildProgress value) => report(value);
    }

    [Fact]
    public async Task Ten_thousand_documents_are_built_and_rebuilt_within_the_memory_budget()
    {
        const int documents = 10_000;
        const long budget = 64L * 1024 * 1024;
        var source = ConnectorSource.Create(SourceA, new LargeConnector(documents));
        var baseline = GC.GetTotalMemory(forceFullCollection: true);
        var highest = long.MinValue;
        var measured = 0;
        var next = 0L;
        var measure = new Progress(step =>
        {
            if (step.Phase == RebuildPhase.Documents && step.Done < next)
            {
                return;
            }
            next = step.Done + 1_000;
            measured++;
            highest = Math.Max(highest, GC.GetTotalMemory(forceFullCollection: true) - baseline);
        });
        await using var engine = await EngineBuilder.Create().UseStore(Factory.Create("large")).OpenAsync(Ct);
        engine.SetCollection(new CollectionSpec(CollectionA, [source]));
        for (var build = 1; build <= 2; build++)
        {
            next = 0;
            var result = await engine.RebuildAsync(CollectionA, progress: measure, cancellationToken: Ct);
            Assert.True(result.IsSwapped, result.Run.Exception?.ToString());
            Assert.Null(result.CleanupException);
            Assert.Equal(documents, result.Run.Run.Counts.Reindexed);
            Assert.True(measured >= 10 * build, $"Measured {measured} times.");
            Assert.True(highest <= budget, $"{highest:N0} bytes above the start.");
            var found = await engine.SearchAsync(new SearchQuery("document09999", [CollectionA], SearchMode.Keyword), Ct);
            Assert.Equal("doc 09999", found.Hits[0].Citation.Passage.DocumentKey);
        }
        var storedId = await engine.GetStoredCollectionIdAsync(CollectionA, cancellationToken: Ct);
        Assert.Equal(documents, (await engine.Store!.GetStatisticsAsync(storedId, Ct)).Documents);
        TestContext.Current.SendDiagnosticMessage($"Highest live memory above the start: {highest / 1024 / 1024} MiB.");
    }
}
