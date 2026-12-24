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

namespace ContextIndex.Engine.Tests;

/// <summary>Extractors over a store that keeps no facts.</summary>
public sealed class InMemoryFactRunTests : StoreTestBase<InMemoryStoreFactory>
{
    [Fact]
    public async Task A_store_without_facts_is_indexed_as_always_and_says_so_once()
    {
        var connector = new ScriptedConnector();
        connector.Set("a", "thing x", "1");
        var extractor = new LineFactExtractor();
        var events = new RecordingEventSink();
        await using var engine = await EngineBuilder.Create()
            .UseStore(Factory.Create("main")).AddFactExtractors([extractor]).UseEvents(events).OpenAsync(Ct);
        engine.SetCollection(new CollectionSpec(CollectionA, [ConnectorSource.Create(SourceA, connector)]));
        for (var round = 0; round < 2; round++)
        {
            var result = await engine.SyncAsync(CollectionA, cancellationToken: Ct);
            Assert.Equal(IndexRunState.Completed, result.Run.State);
            var documents = result.Sources[0].Documents;
            Assert.Equal((round, 1 - round, 0, 0), (documents.Skipped, documents.Reindexed, documents.FactSets, documents.FactProblems.Count));
        }
        Assert.Empty(extractor.TakeKeys());
        Assert.Equal(
            new StoreFeatureUnavailable(StoreFeature.Facts, CapabilityLevel.NotSupported), Assert.Single(events.OfType<StoreFeatureUnavailable>()));

        var filter = new SearchFilter([CollectionA]);
        await Assert.ThrowsAsync<StoreFeatureNotSupportedException>(async () => await engine.FindFactsAsync(new FactQuery(filter), cancellationToken: Ct));
        await Assert.ThrowsAsync<StoreFeatureNotSupportedException>(async () =>
            await engine.WalkFactsAsync(new FactWalk(filter, [new FactNode(CollectionA, "x")]), cancellationToken: Ct));
    }

    [Fact]
    public async Task The_builder_checks_the_producers_before_it_opens_the_store()
    {
        var builder = IndexBuilder.Create(CollectionA).UseStore(Factory.Create("main"))
            .AddFactExtractors([new LineFactExtractor(), new LineFactExtractor()]);
        builder.AddSource(ConnectorSource.Create(SourceA, new ScriptedConnector()));
        await Assert.ThrowsAsync<ArgumentException>(async () => await builder.BuildAsync(cancellationToken: Ct));
    }
}
