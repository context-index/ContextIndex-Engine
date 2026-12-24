// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Text.Json;
using ContextIndex.Engine.Events;
using ContextIndex.Engine.Facts;
using ContextIndex.Engine.Indexing;
using ContextIndex.Engine.Rebuilding;
using ContextIndex.Engine.Runs;
using ContextIndex.Engine.Storage;
using ContextIndex.Engine.Text;

namespace ContextIndex.Engine.Testing;

/// <summary>
/// The facts of the application in a rebuild, over a store that keeps facts: what is copied, what is pending, and that a crash or an
/// interrupted rebuild leaves neither half of them nor old ones.
/// </summary>
public abstract class FactRebuildTests<TFactory> : StoreTestBase<TFactory>
    where TFactory : IStoreFactory, new()
{
    private static readonly SearchFilter All = new([CollectionA]);

    private readonly ScriptedConnector _connector = new();
    private readonly RecordingEventSink _events = new();

    private async Task<IndexEngine> OpenAsync(IndexStoreBase store, ChunkerOptions? chunking = null, params IFactExtractor[] extractors)
    {
        var engine = await EngineBuilder.Create(new EngineOptions { Indexing = new IndexPipelineOptions { BatchSize = 2 } })
            .UseStore(store).AddFactExtractors(extractors).UseEvents(_events).OpenAsync(Ct);
        engine.SetCollection(new CollectionSpec(CollectionA, [ConnectorSource.Create(SourceA, _connector) with { Chunking = chunking ?? ChunkerOptions.Default }]));
        return engine;
    }

    private static async Task SyncAsync(IndexEngine engine)
    {
        var result = await engine.SyncAsync(CollectionA, cancellationToken: Ct);
        Assert.Null(result.Exception);
        Assert.Equal(IndexRunState.Completed, result.Run.State);
    }

    private static async Task<RebuildResult> RebuildAsync(IndexEngine engine, RebuildOptions? options = null)
    {
        var result = await engine.RebuildAsync(CollectionA, rebuild: options, cancellationToken: Ct);
        Assert.Null(result.Run.Exception);
        Assert.True(result.IsSwapped);
        return result;
    }

    private static ValueTask<string> StoredIdAsync(IndexEngine engine) => engine.GetStoredCollectionIdAsync(CollectionA, cancellationToken: Ct);

    /// <summary>Writes sets as an application does: with the content hash of the stored document.</summary>
    private static async Task WriteSetsAsync(IndexEngine engine, string key, params FactSet[] sets)
    {
        var storedId = await StoredIdAsync(engine);
        var document = (await engine.Store!.FindDocumentAsync(storedId, SourceA, key, Ct))!;
        var result = await engine.Store.ReplaceFactSetsAsync(
            storedId, [.. sets.Select(set => new FactSetWrite(SourceA, key, document.ContentHash, set))], Ct);
        Assert.Equal((sets.Length, 0), (result.Written, result.Rejected.Count));
    }

    private static FactSet Set(string producer, params DocumentFact[] facts) => new(producer, "1", facts);

    /// <summary>Everything the store has about the facts, as an export gives it: with every link and every problem.</summary>
    private static async Task<string[]> SetsAsync(IndexEngine engine, string? producer = null)
    {
        var reader = new SetReader();
        await engine.Store!.ExportAsync(await StoredIdAsync(engine), reader, Ct);
        return [.. reader.Sets.Where(set => producer is null || set.Contains($"|{producer}|", StringComparison.Ordinal)).Order(StringComparer.Ordinal)];
    }

    private sealed class SetReader : IStoreExportWriter
    {
        public List<string> Sets { get; } = [];

        public ValueTask WriteAsync(ExportedDocument document, CancellationToken cancellationToken)
        {
            Sets.AddRange((document.Document.FactSets ?? []).Select(set =>
                $"{document.Document.Key}|{set.Producer}|{set.Version}|{JsonSerializer.Serialize(set.Problem)}|{JsonSerializer.Serialize(set.Facts)}"));
            return ValueTask.CompletedTask;
        }
    }

    private static async Task<string[]> PendingAsync(IndexEngine engine, string producer) =>
        [.. (await engine.Store!.GetPendingFactsPageAsync(await StoredIdAsync(engine), producer, "1", null, 100, Ct)).Items.Select(item => item.Key)];

    [Fact]
    public async Task The_facts_of_the_application_are_copied_with_everything_they_have()
    {
        await using var engine = await OpenAsync(Factory.Create("main"));
        _connector.Set("a", "alpha", "1");
        _connector.Set("ملف", "beta", "1");
        await SyncAsync(engine);
        await WriteSetsAsync(engine, "a",
            Set("app",
                new DocumentFact("thing", "ключ/é")
                {
                    Name = "Straße", Parent = "p", Certainty = 7, Page = 3, Lines = new LineRange(1, 1), PassageOrdinal = 0,
                    Attributes = new Dictionary<string, string> { ["a"] = "1", ["b"] = "\n" },
                },
                new DocumentFact("uses", "x") { Target = "own", Link = new FactLink("exact") { Key = "own" } },
                new DocumentFact("uses", "x") { Target = "far", Link = new FactLink("by-name") { CollectionId = "a collection nobody named", Key = "far/1" } },
                new DocumentFact("uses", "x") { Target = "none", Link = new FactLink("external") },
                new DocumentFact("uses", "x") { Target = "open" }),
            Set("empty"));
        await WriteSetsAsync(engine, "ملف",
            Set("app", new DocumentFact("thing", "y")),
            new FactSet("tried", "7", []) { Problem = EngineMessage.Create("AppGaveUp", ("Reason", "too long"), ("Limit", 5)) });
        var before = await SetsAsync(engine);
        Assert.Equal(4, before.Length);

        for (var round = 0; round < 3; round++)
        {
            var old = await StoredIdAsync(engine);
            Assert.Equal(0, (await RebuildAsync(engine)).PendingFactSets);
            Assert.NotEqual(old, await StoredIdAsync(engine));
            Assert.Equal(before, await SetsAsync(engine));
        }
        Assert.Empty(await PendingAsync(engine, "app"));
        Assert.Equal(["ملف"], await PendingAsync(engine, "empty"));

        // The link nobody may see is still hidden, and the open relation is still the only work of the linker.
        var facts = (await engine.FindFactsAsync(new FactQuery(All) { Keys = ["x"] }, cancellationToken: Ct)).Items;
        Assert.Equal("far", Assert.Single(facts, fact => fact.IsLinkHidden).Fact.Target);
        Assert.Equal("open", Assert.Single((await engine.FindFactsAsync(new FactQuery(All) { Unlinked = true }, cancellationToken: Ct)).Items).Fact.Target);
        Assert.Equal(["ключ/é"], (await engine.FindFactsAsync(new FactQuery(All) { Name = "STRAßE" }, cancellationToken: Ct)).Items.Select(fact => fact.Fact.Key));

        // A normal run afterwards keeps them.
        await SyncAsync(engine);
        Assert.Equal(before, await SetsAsync(engine));
    }

    [Fact]
    public async Task A_copied_fact_leads_to_the_passage_that_has_its_lines_now()
    {
        var text = string.Concat(Enumerable.Range(1, 120).Select(i => $"Line {i} with some words of its own.\n\n"));
        _connector.Set("a", text, "1");
        await using (var engine = await OpenAsync(Factory.Create("main"), new ChunkerOptions { TargetCharacters = 1_500, MaxCharacters = 2_000 }))
        {
            await SyncAsync(engine);
            await WriteSetsAsync(engine, "a", Set("app",
                new DocumentFact("thing", "placed") { Lines = new LineRange(181, 183), PassageOrdinal = 1 },
                new DocumentFact("thing", "beyond") { Lines = new LineRange(9_000, 9_000), PassageOrdinal = 1 },
                new DocumentFact("thing", "without lines") { Page = 2, PassageOrdinal = 1 },
                new DocumentFact("thing", "without passage") { Lines = new LineRange(181, 183) },
                new DocumentFact("thing", "nowhere")));
        }

        async Task<Dictionary<string, DocumentFact>> CopyAsync(ChunkerOptions chunking)
        {
            await using var engine = await OpenAsync(Factory.Create("main"), chunking);
            Assert.Equal(0, (await RebuildAsync(engine)).PendingFactSets);
            var facts = (await engine.FindFactsAsync(new FactQuery(All), cancellationToken: Ct)).Items.ToDictionary(fact => fact.Fact.Key, fact => fact.Fact);
            if (facts["placed"].PassageOrdinal is { } ordinal)
            {
                var document = await engine.Store!.FindDocumentAsync(await StoredIdAsync(engine), SourceA, "a", Ct);
                var passage = Assert.Single(await ChunksOfAsync(engine.Store, document!.Id), chunk => chunk.Ordinal == ordinal);
                Assert.Contains("Line 91 with", passage.Text, StringComparison.Ordinal);
            }
            Assert.Equal(new LineRange(181, 183), facts["placed"].Lines);
            Assert.Equal((null, null), (facts["beyond"].PassageOrdinal, facts["nowhere"].PassageOrdinal));
            Assert.Equal((null, 2), (facts["without lines"].PassageOrdinal, facts["without lines"].Page));
            Assert.Equal((null, new LineRange(181, 183)), (facts["without passage"].PassageOrdinal, facts["without passage"].Lines));
            return facts;
        }
        Assert.True((await CopyAsync(new ChunkerOptions { TargetCharacters = 200, MaxCharacters = 400 }))["placed"].PassageOrdinal > 5);
        // Passages without lines cannot say where the fact is.
        Assert.Null((await CopyAsync(new ChunkerOptions { TargetCharacters = 200, MaxCharacters = 400, LineNumbers = false }))["placed"].PassageOrdinal);
    }

    [Fact]
    public async Task What_belongs_to_another_text_is_pending_and_does_not_stop_the_swap()
    {
        await using var engine = await OpenAsync(Factory.Create("main"));
        foreach (var key in new[] { "changed", "gone", "same" })
        {
            _connector.Set(key, "text of " + key, "1");
        }
        await SyncAsync(engine);
        foreach (var key in new[] { "changed", "gone", "same" })
        {
            await WriteSetsAsync(engine, key, Set("app", new DocumentFact("thing", key)), Set("other"));
        }
        _connector.Set("changed", "another text", "2");
        _connector.Remove("gone");

        // Two sets of the changed document. Those of the document that is gone are not pending: nobody could write them.
        Assert.Equal(2, (await RebuildAsync(engine)).PendingFactSets);
        Assert.Equal(["same|app", "same|other"], (await SetsAsync(engine)).Select(set => string.Join('|', set.Split('|')[..2])));
        Assert.Equal(["changed"], await PendingAsync(engine, "app"));
        await WriteSetsAsync(engine, "changed", Set("app", new DocumentFact("thing", "again")), Set("other"));
        Assert.Equal(0, (await RebuildAsync(engine)).PendingFactSets);
        Assert.Equal(4, (await SetsAsync(engine)).Length);
    }

    [Fact]
    public async Task Facts_of_the_run_are_made_again_and_never_copied()
    {
        var extractor = new LineFactExtractor();
        var gone = new LineFactExtractor("gone");
        _connector.Set("a", "thing x", "1");
        _connector.Set("b", "thing y", "1");
        await using (var first = await OpenAsync(Factory.Create("main"), null, extractor, gone, new SectionFactExtractor()))
        {
            await SyncAsync(first);
            await WriteSetsAsync(first, "a", Set("app", new DocumentFact("thing", "mine")));
        }
        extractor.TakeKeys();
        extractor.Version = "2";
        extractor.Instead = (document, _) => document.Key == "a" ? [new DocumentFact("thing", "new")] : throw new InvalidOperationException();
        await using var engine = await OpenAsync(Factory.Create("main"), null, extractor);
        var result = await RebuildAsync(engine);
        Assert.Equal(["a", "b"], extractor.TakeKeys());
        Assert.Equal(EngineMessageCodes.FactsFailed, Assert.Single(result.Run.Sources[0].Documents.FactProblems).Reason.Code);
        Assert.Equal(0, result.PendingFactSets);
        // The failed set is missing, not the one of the version before. An extractor the engine does not know any more counts as the application,
        // and its own section extractor does not.
        Assert.Equal(["a|app|1", "a|gone|1", "a|lines|2", "b|gone|1"], (await SetsAsync(engine)).Select(set => string.Join('|', set.Split('|')[..3])));
    }

    [Fact]
    public async Task Links_the_application_set_on_facts_of_an_extractor_stay_while_the_extractor_is_the_same()
    {
        var given = new FactLink("given") { CollectionId = "far", Key = "guess" };
        var extractor = new LineFactExtractor
        {
            Instead = (document, _) => document.Key == "other" ? null :
            [
                new DocumentFact("uses", "a") { Target = "x", Link = given },
                new DocumentFact("uses", "b") { Target = "x", Link = given },
                new DocumentFact("uses", "c") { Target = "x" },
                new DocumentFact("uses", "c") { Target = "x" },
                new DocumentFact("uses", "c") { Target = "x" },
                new DocumentFact("thing", "x"),
            ],
        };
        await using var engine = await OpenAsync(Factory.Create("main"), null, extractor);
        _connector.Set("doc", "text", "1");
        _connector.Set("other", "uses y z", "1");
        await SyncAsync(engine);
        var facts = (await engine.FindFactsAsync(
            new FactQuery(All) { Document = new FactDocumentRef(CollectionA, SourceA, "doc") }, cancellationToken: Ct)).Items;
        // The first of the same three relations stays open; the guess of the extractor for "b" was wrong.
        Assert.Equal(3, await engine.Store!.SetFactLinksAsync(CollectionA,
            [
                new FactLinkUpdate(facts[1].Id, new FactLink("exact") { CollectionId = "farther", Key = "right" }),
                new FactLinkUpdate(facts[3].Id, new FactLink("exact") { Key = "x" }),
                new FactLinkUpdate(facts[4].Id, new FactLink("external")),
            ], Ct));
        var before = await SetsAsync(engine);
        for (var round = 0; round < 2; round++)
        {
            Assert.Equal(0, (await RebuildAsync(engine)).PendingFactSets);
            Assert.Equal(before, await SetsAsync(engine));
        }
        // Another version may mean something else with the same words, as in a normal run.
        extractor.Version = "2";
        await RebuildAsync(engine);
        Assert.Equal(
            ["c", "c", "c", "y"],
            (await engine.FindFactsAsync(new FactQuery(All) { Unlinked = true }, cancellationToken: Ct)).Items.Select(fact => fact.Fact.Key).Order());
    }

    /// <summary>Constraint C2, also in a rebuilt collection.</summary>
    [Fact]
    public async Task After_a_rebuild_a_new_extractor_version_renews_only_its_facts()
    {
        var extractor = new LineFactExtractor();
        await using var engine = await OpenAsync(Factory.Create("main"), null, extractor);
        _connector.Set("a", "thing x", "1");
        _connector.Set("b", "thing y", "1");
        await SyncAsync(engine);
        await WriteSetsAsync(engine, "a", Set("app", new DocumentFact("uses", "x") { Target = "y", Link = new FactLink("exact") { Key = "y" } }));
        await RebuildAsync(engine);
        var storedId = await StoredIdAsync(engine);
        await EmbedAllAsync(engine.Store!, storedId);

        async Task<string[]> PassagesAsync()
        {
            var passages = new List<string>();
            foreach (var document in await ListAllAsync(engine.Store!, new DocumentListQuery(storedId)))
            {
                passages.AddRange((await ChunksOfAsync(engine.Store!, document.Id)).Select(chunk => $"{document.Id} {chunk.Id} {chunk.Ordinal} {chunk.Text}"));
            }
            return [.. passages];
        }
        var before = await PassagesAsync();
        var mine = await SetsAsync(engine, "app");
        extractor.TakeKeys();
        extractor.Version = "2";
        var documents = (await engine.SyncAsync(CollectionA, cancellationToken: Ct)).Sources[0].Documents;
        Assert.Equal((2, 0, 2), (documents.Unchanged, documents.Reindexed, documents.FactSets));
        Assert.Equal(["a", "b"], extractor.TakeKeys());
        Assert.Equal(before, await PassagesAsync());
        Assert.Empty((await engine.Store!.GetPendingEmbeddingsPageAsync(storedId, Model, null, 10, Ct)).Items);
        Assert.Equal(mine, await SetsAsync(engine, "app"));
        Assert.All(await SetsAsync(engine, "lines"), set => Assert.Contains("|lines|2|", set, StringComparison.Ordinal));
        Assert.Equal(storedId, await StoredIdAsync(engine));
    }

    [Fact]
    public async Task A_rebuild_taken_back_brings_the_old_facts_back()
    {
        await using var engine = await OpenAsync(Factory.Create("main"));
        _connector.Set("a", "alpha", "1");
        await SyncAsync(engine);
        await WriteSetsAsync(engine, "a", Set("app", new DocumentFact("thing", "old")));
        var before = await SetsAsync(engine);
        await RebuildAsync(engine, new RebuildOptions { KeepPrevious = true });
        await WriteSetsAsync(engine, "a", Set("app", new DocumentFact("thing", "new")));
        Assert.NotEqual(before, await SetsAsync(engine));
        Assert.True(await engine.RevertRebuildAsync(CollectionA, cancellationToken: Ct));
        Assert.Equal(before, await SetsAsync(engine));
        Assert.Equal(["old"], (await engine.FindFactsAsync(new FactQuery(All), cancellationToken: Ct)).Items.Select(fact => fact.Fact.Key));
    }

    [Fact]
    public async Task A_link_taken_back_does_not_return()
    {
        // The extractor gives a link, the application says it is undecided.
        var extractor = new LineFactExtractor
        {
            Instead = (_, _) =>
            [
                new DocumentFact("uses", "a") { Target = "x", Link = new FactLink("given") { Key = "guess" } },
                new DocumentFact("uses", "b") { Target = "x", Link = new FactLink("given") { CollectionId = "far", Key = "guess" } },
            ],
        };
        await using var engine = await OpenAsync(Factory.Create("main"), null, extractor);
        _connector.Set("doc", "text", "1");
        await SyncAsync(engine);
        var facts = (await engine.FindFactsAsync(new FactQuery(All), cancellationToken: Ct)).Items;
        Assert.Equal(2, await engine.Store!.SetFactLinksAsync(CollectionA, [.. facts.Select(fact => new FactLinkUpdate(fact.Id, null))], Ct));
        await RebuildAsync(engine);
        Assert.Equal(2, (await engine.FindFactsAsync(new FactQuery(All) { Unlinked = true }, cancellationToken: Ct)).Items.Count);
    }

    [Fact]
    public async Task An_interrupted_rebuild_copies_what_is_there_when_it_goes_on()
    {
        _connector.Set("a", "alpha", "1");
        _connector.Set("b", "beta", "1");
        await using (var store = new FaultyStore(Factory.Create("main")) { Kind = FaultKind.DiesAfter })
        await using (var engine = await OpenAsync(store))
        {
            await SyncAsync(engine);
            await WriteSetsAsync(engine, "a", Set("app", new DocumentFact("thing", "a1")), Set("dropped", new DocumentFact("thing", "a2")));
            await WriteSetsAsync(engine, "b", Set("app", new DocumentFact("thing", "b1")));
            store.Before = name =>
            {
                store.FailAt = name == "WriteFacts" ? store.Calls + 1 : 0;
                return Task.CompletedTask;
            };
            Assert.False((await engine.RebuildAsync(CollectionA, cancellationToken: Ct)).IsSwapped);
            Assert.True(store.HasFailed);
        }

        await using var next = await OpenAsync(Factory.Create("main"));
        Assert.Equal(3, (await SetsAsync(next)).Length);
        // Meanwhile the application goes on with the version in use.
        Assert.Equal(1, await next.Store!.DeleteFactSetsAsync(CollectionA, "dropped", Ct));
        await WriteSetsAsync(next, "a", Set("app", new DocumentFact("thing", "newer")));
        var expected = await SetsAsync(next);
        Assert.Equal(0, (await RebuildAsync(next)).PendingFactSets);
        Assert.Equal(expected, await SetsAsync(next));
        Assert.Equal(["b1", "newer"], (await next.FindFactsAsync(new FactQuery(All), cancellationToken: Ct)).Items.Select(fact => fact.Fact.Key).Order());
    }

    /// <summary>The process dies at every store call of a rebuild: the facts are always complete, before and after the next rebuild.</summary>
    [Theory]
    [InlineData(FaultKind.DiesBefore)]
    [InlineData(FaultKind.DiesAfter)]
    [InlineData(FaultKind.FailsOnceAfter)]
    public async Task A_crash_at_any_step_loses_no_fact(FaultKind kind)
    {
        foreach (var key in new[] { "a", "b", "c" })
        {
            _connector.Set(key, $"thing {key}\nuses {key} salt", "1");
        }
        for (var step = 1; ; step++)
        {
            Assert.InRange(step, 1, 500);
            var storage = $"crash-{step}";
            string[] expected;
            await using (var engine = await OpenAsync(Factory.Create(storage), null, new LineFactExtractor()))
            {
                await SyncAsync(engine);
                foreach (var key in new[] { "a", "b", "c" })
                {
                    await WriteSetsAsync(engine, key, Set("app", new DocumentFact("uses", key) { Target = "x", Link = new FactLink("exact") { CollectionId = "far", Key = "x" } }));
                }
                var open = (await engine.FindFactsAsync(new FactQuery(All) { Unlinked = true }, cancellationToken: Ct)).Items;
                Assert.Equal(3, await engine.Store!.SetFactLinksAsync(
                    CollectionA, [.. open.Select(fact => new FactLinkUpdate(fact.Id, new FactLink("exact") { CollectionId = "far", Key = "goods" }))], Ct));
                expected = await SetsAsync(engine);
                Assert.Equal((6, 6), (expected.Length, expected.Count(set => set.Contains("far", StringComparison.Ordinal))));
            }
            bool hasFailed;
            await using (var faulty = new FaultyStore(Factory.Create(storage)) { Kind = kind })
            await using (var engine = await OpenAsync(faulty, null, new LineFactExtractor()))
            {
                faulty.Reset();
                faulty.FailAt = step;
                await engine.RebuildAsync(CollectionA, cancellationToken: Ct);
                hasFailed = faulty.HasFailed;
            }
            await using (var engine = await OpenAsync(Factory.Create(storage), null, new LineFactExtractor()))
            {
                Assert.Equal(expected, await SetsAsync(engine));
                Assert.Equal(0, (await RebuildAsync(engine)).PendingFactSets);
                Assert.Equal(expected, await SetsAsync(engine));
            }
            if (!hasFailed)
            {
                Assert.True(step > 20, $"Only {step - 1} steps failed.");
                return;
            }
        }
    }

    [Fact]
    public async Task A_store_that_cannot_export_leaves_them_pending()
    {
        await using var engine = await OpenAsync(new StoreWithoutTransfer(Factory.Create("main")));
        _connector.Set("a", "alpha", "1");
        _connector.Set("gone", "beta", "1");
        await SyncAsync(engine);
        await WriteSetsAsync(engine, "a", Set("app", new DocumentFact("thing", "x")));
        await WriteSetsAsync(engine, "gone", Set("app", new DocumentFact("thing", "y")));
        _connector.Remove("gone");
        Assert.Equal(1, (await RebuildAsync(engine)).PendingFactSets);
        Assert.Equal(["a"], await PendingAsync(engine, "app"));
    }

    private sealed class StoreWithoutTransfer(IndexStoreBase inner) : DelegatingIndexStore(inner)
    {
        public override StoreCapabilities Capabilities => base.Capabilities with { Transfer = CapabilityLevel.NotSupported };
    }

    /// <summary>More documents and facts than one write takes.</summary>
    [Fact]
    public async Task Many_facts_are_copied_in_several_writes()
    {
        await using var store = new FaultyStore(Factory.Create("main"));
        await using var engine = await OpenAsync(store);
        for (var i = 0; i < 5; i++)
        {
            _connector.Set("d" + i, "text " + i, "1");
        }
        await SyncAsync(engine);
        await WriteSetsAsync(engine, "d0", Set("app", [.. Enumerable.Range(0, 10_050).Select(i => new DocumentFact("thing", "k" + i))]));
        for (var i = 1; i < 5; i++)
        {
            await WriteSetsAsync(engine, "d" + i, Set("app", new DocumentFact("thing", "other" + i)));
        }
        var before = await SetsAsync(engine);
        var writes = 0;
        store.Before = name =>
        {
            writes += name == "WriteFacts" ? 1 : 0;
            return Task.CompletedTask;
        };
        Assert.Equal(0, (await RebuildAsync(engine)).PendingFactSets);
        Assert.Equal(3, writes);
        Assert.Equal(before, await SetsAsync(engine));
    }
}
