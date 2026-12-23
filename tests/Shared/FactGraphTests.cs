// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Globalization;
using ContextIndex.Engine.Events;
using ContextIndex.Engine.Facts;
using ContextIndex.Engine.Indexing;
using ContextIndex.Engine.Rebuilding;
using ContextIndex.Engine.Runs;
using ContextIndex.Engine.Storage;
using ContextIndex.Engine.Stores;

namespace ContextIndex.Engine.Testing;

/// <summary>
/// Facts through <see cref="IndexEngine"/>, over a store that keeps facts: queries, walks along relations and links between collections. All
/// ids are those of the application, also after a rebuild has stored a collection under another one.
/// </summary>
public abstract class FactGraphTests<TFactory> : StoreTestBase<TFactory>
    where TFactory : IStoreFactory, new()
{
    private const string CollectionC = "collection-c";
    private static readonly SearchFilter Both = new([CollectionA, CollectionB]);
    private readonly ScriptedConnector _first = new();
    private readonly ScriptedConnector _second = new();

    private async Task<IndexEngine> OpenAsync(IndexStoreBase? store = null)
    {
        var engine = await EngineBuilder.Create().UseStore(store ?? Factory.Create("main")).AddFactExtractors([new LineFactExtractor()]).OpenAsync(Ct);
        engine.SetCollection(new CollectionSpec(CollectionA, [ConnectorSource.Create(SourceA, _first)]));
        engine.SetCollection(new CollectionSpec(CollectionB, [ConnectorSource.Create(SourceA, _second)]));
        return engine;
    }

    private static async Task SyncAsync(IndexEngine engine)
    {
        foreach (var collection in engine.Collections)
        {
            Assert.Equal(IndexRunState.Completed, (await engine.SyncAsync(collection.Id, cancellationToken: Ct)).Run.State);
        }
    }

    private static async Task RebuildAsync(IndexEngine engine, string collectionId)
    {
        var before = await engine.GetStoredCollectionIdAsync(collectionId, cancellationToken: Ct);
        Assert.True((await engine.RebuildAsync(collectionId, cancellationToken: Ct)).IsSwapped);
        Assert.NotEqual(before, await engine.GetStoredCollectionIdAsync(collectionId, cancellationToken: Ct));
    }

    /// <summary>Writes facts straight into the store: one document for each list.</summary>
    private static async Task WriteFactsAsync(IndexEngine engine, string collectionId, params IReadOnlyList<DocumentFact>[] documents) =>
        await WriteAsync(engine.Store!, [.. documents.Select((facts, i) => Doc($"d{i}", [$"text {i}"], collectionId) with
        {
            FactSets = [new FactSet("app", "1", facts)],
        })]);

    private static DocumentFact Thing(string key) => new("thing", key);

    private static DocumentFact Uses(string key, string target, int certainty = 100, FactLink? link = null) =>
        new("uses", key) { Target = target, Certainty = certainty, Link = link };

    private static FactLink To(string collectionId, string key) => new("exact") { CollectionId = collectionId, Key = key };

    private static async Task<string[]> FindAsync(IndexEngine engine, FactQuery query) =>
        [.. (await engine.FindFactsAsync(query, cancellationToken: Ct)).Items.Select(Describe)];

    private static string Describe(StoredFact fact) =>
        $"{fact.CollectionId[^1]}/{fact.Fact.Key}{(fact.Fact.Target is { } target ? ">" + target : "")}"
        + (fact.Fact.Link is { } link ? $"={(link.CollectionId ?? "?")[^1]}/{link.Key}" : fact.IsLinkHidden ? "=hidden" : "");

    private static string Describe(FactGraph graph) =>
        string.Join(' ', graph.Nodes.Select(node => $"{node.Node.CollectionId[^1]}/{node.Node.Key}:{node.Depth}:{node.Certainty}"))
        + (graph.IsTruncated ? " ..." : "");

    private static async Task<string> WalkAsync(IndexEngine engine, FactWalk walk) => Describe(await engine.WalkFactsAsync(walk, cancellationToken: Ct));

    private static FactWalk From(string collectionId, string key, SearchFilter? filter = null) => new(filter ?? Both, [new FactNode(collectionId, key)]);

    // ---------------------------------------------------------------- queries

    [Fact]
    public async Task A_query_takes_and_returns_the_ids_of_the_application_also_after_a_rebuild()
    {
        await using var engine = await OpenAsync();
        Assert.Empty(await FindAsync(engine, new FactQuery(Both)));
        _first.Set("a", "thing x\nuses x y");
        _second.Set("b", "thing y");
        await SyncAsync(engine);

        for (var round = 0; round < 3; round++)
        {
            Assert.Equal(["a/x", "a/x>y", "b/y"], (await FindAsync(engine, new FactQuery(Both))).Order());
            var fact = Assert.Single((await engine.FindFactsAsync(
                new FactQuery(Both) { Document = new FactDocumentRef(CollectionB, SourceA, "b") }, cancellationToken: Ct)).Items);
            Assert.Equal((CollectionB, SourceA, "b", "lines", "y"), (fact.CollectionId, fact.SourceId, fact.DocumentKey, fact.Producer, fact.Fact.Key));
            Assert.Empty(await FindAsync(engine, new FactQuery(new SearchFilter([CollectionA])) { Document = new FactDocumentRef(CollectionB, SourceA, "b") }));
            Assert.Equal(["b/y"], await FindAsync(engine, new FactQuery(new SearchFilter([CollectionB, CollectionB]))));

            var page = await engine.FindFactsAsync(new FactQuery(new SearchFilter([CollectionA])) { Limit = 1 }, cancellationToken: Ct);
            Assert.Equal("a/x", Describe(Assert.Single(page.Items)));
            page = await engine.FindFactsAsync(new FactQuery(new SearchFilter([CollectionA])) { Limit = 1, AfterId = page.NextCursor }, cancellationToken: Ct);
            Assert.Equal("a/x>y", Describe(Assert.Single(page.Items)));
            await RebuildAsync(engine, round == 0 ? CollectionA : CollectionB);
        }
    }

    [Fact]
    public async Task An_extractor_sees_the_collection_of_the_application_during_a_rebuild()
    {
        var extractor = new LineFactExtractor();
        await using var engine = await EngineBuilder.Create().UseStore(Factory.Create("main")).AddFactExtractors([extractor]).OpenAsync(Ct);
        engine.SetCollection(new CollectionSpec(CollectionA, [ConnectorSource.Create(SourceA, _first)]));
        _first.Set("a", "thing x");
        await SyncAsync(engine);
        await RebuildAsync(engine, CollectionA);
        await SyncAsync(engine);
        Assert.Equal([CollectionA, CollectionA], extractor.TakeAsked().Select(document => document.CollectionId));
        Assert.Equal(["a/x"], await FindAsync(engine, new FactQuery(new SearchFilter([CollectionA]))));
    }

    [Fact]
    public async Task A_query_that_meets_a_swap_reads_again()
    {
        var store = new SwappingStore(Factory.Create("main"));
        await using var engine = await OpenAsync(store);
        _first.Set("a", "thing old");
        await SyncAsync(engine);
        _first.Set("a", "thing new");
        store.BeforeFind = async () =>
        {
            store.BeforeFind = null;
            await RebuildAsync(engine, CollectionA);
        };
        Assert.Equal(["a/new"], await FindAsync(engine, new FactQuery(new SearchFilter([CollectionA]))));
        Assert.Null(store.BeforeFind);
    }

    [Fact]
    public async Task Wrong_queries_and_walks_are_refused()
    {
        await using var engine = await OpenAsync();
        var walk = From(CollectionA, "x");
        FactWalk[] wrong =
        [
            walk with { Start = [] }, walk with { Start = null! }, walk with { Start = [new FactNode("elsewhere", "x")] },
            walk with { Start = [new FactNode(CollectionA, null!)] }, walk with { Start = [null!] },
            walk with { Start = [.. Enumerable.Range(0, 1_001).Select(i => new FactNode(CollectionA, $"{i}"))] },
            walk with { Filter = new SearchFilter([]) }, walk with { Filter = null! },
            walk with { MaxDepth = 0 }, walk with { MaxDepth = 9 }, walk with { MaxRelations = 0 }, walk with { MaxRelations = 10_001 },
            walk with { MinCertainty = -1 }, walk with { MinCertainty = 101 }, walk with { Direction = (FactDirection)3 },
        ];
        foreach (var one in wrong)
        {
            await Assert.ThrowsAnyAsync<ArgumentException>(async () => await engine.WalkFactsAsync(one, cancellationToken: Ct));
        }
        await Assert.ThrowsAnyAsync<ArgumentException>(async () => await engine.WalkFactsAsync(null!, cancellationToken: Ct));
        await Assert.ThrowsAnyAsync<ArgumentException>(async () => await engine.FindFactsAsync(null!, cancellationToken: Ct));
        await Assert.ThrowsAnyAsync<ArgumentException>(async () => await engine.FindFactsAsync(new FactQuery(new SearchFilter([])), cancellationToken: Ct));
        await Assert.ThrowsAnyAsync<ArgumentException>(async () => await engine.FindFactsAsync(new FactQuery(Both) { Limit = 0 }, cancellationToken: Ct));
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await engine.WalkFactsAsync(walk, cancellationToken: cancelled.Token));
        // Nothing is indexed: the start is all there is.
        Assert.Equal("a/x:0:100", await WalkAsync(engine, walk));
    }

    [Fact]
    public async Task A_store_of_a_set_is_asked_by_its_id()
    {
        var set = new StoreSet(new StoreSetOptions { IdleTimeout = Timeout.InfiniteTimeSpan });
        foreach (var storeId in new[] { "one", "two" })
        {
            set.Register(new StoreRegistration(storeId, _ => Factory.Create(storeId)));
        }
        await using var engine = await EngineBuilder.Create().UseStores(set).AddFactExtractors([new LineFactExtractor()]).OpenAsync(Ct);
        engine.SetCollection(new CollectionSpec(CollectionA, [ConnectorSource.Create(SourceA, _first)]) { StoreId = "one" });
        engine.SetCollection(new CollectionSpec(CollectionB, [ConnectorSource.Create(SourceA, _second)]) { StoreId = "two" });
        _first.Set("a", "uses x y");
        _second.Set("b", "uses z y");
        Assert.Equal(IndexRunState.Completed, (await engine.SyncAsync(CollectionA, "one", cancellationToken: Ct)).Run.State);
        Assert.Equal(IndexRunState.Completed, (await engine.SyncAsync(CollectionB, "two", cancellationToken: Ct)).Run.State);
        Assert.Equal("b/z>y", Describe(Assert.Single((await engine.FindFactsAsync(new FactQuery(Both), "two", Ct)).Items)));
        Assert.Equal("a/y:0:100 a/x:1:100", Describe(await engine.WalkFactsAsync(From(CollectionA, "y"), "one", Ct)));
    }

    // ---------------------------------------------------------------- walks

    [Fact]
    public async Task A_walk_goes_level_by_level_in_the_asked_direction()
    {
        await using var engine = await OpenAsync();
        await WriteFactsAsync(engine, CollectionA,
            [Thing("a"), Thing("b"), Thing("c"), Thing("d")],
            [Uses("a", "b", 80), Uses("b", "c", 60), Uses("c", "d", 90), new DocumentFact("made-by", "b") { Target = "d", Certainty = 40 }]);
        var walk = From(CollectionA, "b");
        Assert.Equal("a/b:0:100 a/c:1:60 a/d:1:40 a/a:1:80", await WalkAsync(engine, walk));
        Assert.Equal("a/b:0:100 a/c:1:60 a/d:1:40", await WalkAsync(engine, walk with { Direction = FactDirection.Outgoing }));
        Assert.Equal("a/b:0:100 a/a:1:80", await WalkAsync(engine, walk with { Direction = FactDirection.Incoming }));
        Assert.Equal("a/b:0:100 a/c:1:60 a/a:1:80", await WalkAsync(engine, walk with { Kinds = ["uses"] }));
        Assert.Equal("a/b:0:100 a/a:1:80", await WalkAsync(engine, walk with { MinCertainty = 61 }));
        Assert.Equal("a/b:0:100", await WalkAsync(engine, walk with { Kinds = [] }));

        // The certainty of a path is its weakest relation; of the shortest paths the best one counts, of a longer one nothing.
        var deep = From(CollectionA, "a") with { Direction = FactDirection.Outgoing, MaxDepth = 8 };
        Assert.Equal("a/a:0:100 a/b:1:80 a/c:2:60 a/d:2:40", await WalkAsync(engine, deep));
        Assert.Equal("a/a:0:100 a/b:1:80 a/c:2:60", await WalkAsync(engine, deep with { MaxDepth = 2, Kinds = ["uses"] }));
        var graph = await engine.WalkFactsAsync(deep, cancellationToken: Ct);
        Assert.Equal(4, graph.Relations.Count);
        Assert.False(graph.IsTruncated);
        Assert.Equal("a/a:0:100 a/d:0:100 a/b:1:80", await WalkAsync(
            engine, deep with { Start = [.. deep.Start, new FactNode(CollectionA, "d"), .. deep.Start], MaxDepth = 1 }));
    }

    [Fact]
    public async Task Of_the_shortest_paths_the_most_certain_one_counts()
    {
        await using var engine = await OpenAsync();
        await WriteFactsAsync(engine, CollectionA,
        [
            Thing("low"), Thing("high"), Thing("end"),
            Uses("start", "low", 10), Uses("start", "high", 90), Uses("low", "end"), Uses("high", "end", 70),
        ]);
        Assert.Equal("a/start:0:100 a/low:1:10 a/high:1:90 a/end:2:70",
            await WalkAsync(engine, From(CollectionA, "start") with { Direction = FactDirection.Outgoing, MaxDepth = 3 }));
        Assert.Equal("a/end:0:100 a/low:1:100 a/high:1:70 a/start:2:70",
            await WalkAsync(engine, From(CollectionA, "end") with { Direction = FactDirection.Incoming, MaxDepth = 3 }));
    }

    [Fact]
    public async Task A_cycle_and_a_relation_to_itself_end()
    {
        await using var engine = await OpenAsync();
        await WriteFactsAsync(engine, CollectionA, [Thing("a"), Thing("b"), Uses("a", "b"), Uses("b", "a"), Uses("a", "a"), Uses("a", "b")]);
        var graph = await engine.WalkFactsAsync(From(CollectionA, "a") with { MaxDepth = 8 }, cancellationToken: Ct);
        Assert.Equal("a/a:0:100 a/b:1:100", Describe(graph));
        // Every relation once, also the two with the same content.
        Assert.Equal(["a/a>a", "a/a>b", "a/a>b", "a/b>a"], graph.Relations.Select(Describe).Order());
    }

    [Fact]
    public async Task A_target_leads_to_its_own_collection_first_and_then_to_the_others()
    {
        await using var engine = await OpenAsync();
        await WriteFactsAsync(engine, CollectionA, [Thing("both"), Uses("a", "both"), Uses("a", "only-b"), Uses("a", "nowhere"), Uses("nowhere", "both")]);
        await WriteFactsAsync(engine, CollectionB, [Thing("both"), Thing("only-b"), Uses("only-b", "both"), Uses("both", "deep-b")]);
        await WriteFactsAsync(engine, CollectionC, [Thing("only-b"), Thing("nowhere")]);
        var walk = From(CollectionA, "a") with { Direction = FactDirection.Outgoing, MaxDepth = 2 };
        // Nothing in the filter declares "nowhere": it is reported where the relation is, and the walk does not go on from there.
        Assert.Equal("a/a:0:100 a/both:1:100 b/only-b:1:100 a/nowhere:1:100 b/both:2:100", await WalkAsync(engine, walk));
        Assert.Equal("a/a:0:100 a/both:1:100 a/only-b:1:100 a/nowhere:1:100", await WalkAsync(engine, walk with { Filter = new SearchFilter([CollectionA]) }));
        // Declared in two other collections: it leads to both.
        Assert.Equal("a/a:0:100 a/both:1:100 b/only-b:1:100 c/only-b:1:100 c/nowhere:1:100",
            await WalkAsync(engine, walk with { Filter = new SearchFilter([CollectionC, CollectionA, CollectionB]), MaxDepth = 1 }));

        // Backwards the same relations are found, and no others: "both" of A is not "both" of B.
        Assert.Equal("a/both:0:100 a/a:1:100 a/nowhere:1:100", await WalkAsync(engine, From(CollectionA, "both") with { Direction = FactDirection.Incoming }));
        Assert.Equal("b/both:0:100 b/only-b:1:100 a/a:2:100",
            await WalkAsync(engine, From(CollectionB, "both") with { Direction = FactDirection.Incoming, MaxDepth = 2 }));
        Assert.Equal("a/only-b:0:100", await WalkAsync(engine, From(CollectionA, "only-b") with { Direction = FactDirection.Incoming }));

        // After a rebuild of the target collection the walk is the same.
        _second.Set("b", "thing only-b\nthing both\nuses only-b both");
        await engine.SyncAsync(CollectionB, cancellationToken: Ct);
        await RebuildAsync(engine, CollectionB);
        Assert.Equal("a/a:0:100 a/both:1:100 b/only-b:1:100 a/nowhere:1:100 b/both:2:100", await WalkAsync(engine, walk));
    }

    [Fact]
    public async Task A_walk_that_is_too_large_ends_and_says_so()
    {
        await using var engine = await OpenAsync();
        // Two documents say 100,000 times that something uses "popular".
        const int perDocument = 50_000;
        await WriteFactsAsync(engine, CollectionA,
            [Thing("popular"), .. Enumerable.Range(0, perDocument).Select(i => Uses($"user-{i}", "popular"))],
            [Thing("start"), Uses("start", "popular"), .. Enumerable.Range(perDocument, perDocument).Select(i => Uses($"user-{i}", "popular"))]);
        var walk = From(CollectionA, "start") with { MaxDepth = 3 };
        var graph = await engine.WalkFactsAsync(walk, cancellationToken: Ct);
        Assert.True(graph.IsTruncated);
        Assert.Equal(walk.MaxRelations, graph.Relations.Count);
        // The level before it is complete.
        Assert.Equal("a/start:0:100 a/popular:1:100", Describe(graph with { Nodes = [.. graph.Nodes.Where(node => node.Depth < 2)], IsTruncated = false }));

        graph = await engine.WalkFactsAsync(walk with { MaxRelations = 10_000 }, cancellationToken: Ct);
        Assert.Equal((true, 10_000), (graph.IsTruncated, graph.Relations.Count));
        graph = await engine.WalkFactsAsync(walk with { MaxRelations = 1 }, cancellationToken: Ct);
        Assert.Equal((true, 1), (graph.IsTruncated, graph.Relations.Count));
        // Exactly as many as allowed is not too many.
        graph = await engine.WalkFactsAsync(walk with { MaxDepth = 1, MaxRelations = 1 }, cancellationToken: Ct);
        Assert.Equal((false, 1), (graph.IsTruncated, graph.Relations.Count));

        // The same key in a collection where nobody uses it: all relations lead elsewhere, and the walk gives up reading them.
        await WriteFactsAsync(engine, CollectionB, [Thing("popular")]);
        graph = await engine.WalkFactsAsync(From(CollectionB, "popular"), cancellationToken: Ct);
        Assert.Equal((true, 0), (graph.IsTruncated, graph.Relations.Count));
        Assert.Equal("b/popular:0:100", Describe(graph with { IsTruncated = false }));
    }

    [Fact]
    public async Task A_small_walk_past_many_relations_of_others_needs_few_queries()
    {
        var store = new CountingStore(Factory.Create("main"));
        await using var engine = await OpenAsync(store);
        // Another collection uses its own "popular" 3,000 times. Those relations are found by the target and do not belong to the walk.
        await WriteFactsAsync(engine, CollectionB, [Thing("popular"), .. Enumerable.Range(0, 3_000).Select(i => Uses($"other-{i}", "popular"))]);
        await WriteFactsAsync(engine, CollectionA, [Thing("popular"), .. Enumerable.Range(0, 20).Select(i => Uses($"user-{i}", "popular"))]);
        store.Finds = 0;
        var graph = await engine.WalkFactsAsync(
            From(CollectionA, "popular") with { Direction = FactDirection.Incoming, MaxDepth = 1, MaxRelations = 20 }, cancellationToken: Ct);
        Assert.Equal((false, 20), (graph.IsTruncated, graph.Relations.Count));
        Assert.InRange(store.Finds, 1, 8);
    }

    [Fact]
    public async Task A_walk_reads_one_state_of_a_store_with_snapshots()
    {
        var store = new SwappingStore(Factory.Create("main"));
        if (store.Capabilities.ReadSnapshot != CapabilityLevel.Native)
        {
            return;
        }
        await using var engine = await OpenAsync(store);
        await WriteFactsAsync(engine, CollectionA, [Thing("a"), Thing("b"), Uses("a", "b"), Uses("b", "c")]);
        var walk = From(CollectionA, "a") with { Direction = FactDirection.Outgoing, MaxDepth = 4 };
        var before = await WalkAsync(engine, walk);
        Assert.Equal("a/a:0:100 a/b:1:100 a/c:2:100", before);
        store.AfterSnapshot = async () =>
        {
            store.AfterSnapshot = null;
            await store.DeleteDocumentsAsync(CollectionA, SourceA, ["d0"], Ct);
        };
        Assert.Equal(before, await WalkAsync(engine, walk));
        Assert.Equal("a/a:0:100", await WalkAsync(engine, walk));
    }

    /// <summary>Random facts in three collections, walked by the engine and by the plain rules over all facts in memory.</summary>
    [Fact]
    public async Task Every_walk_finds_what_the_rules_find_in_memory()
    {
        await using var engine = await OpenAsync();
        var random = new Random(20261224);
        T Pick<T>(params T[] values) => values[random.Next(values.Length)];
        string[] collections = [CollectionA, CollectionB, CollectionC];
        string Key() => $"k{random.Next(14).ToString(CultureInfo.InvariantCulture)}";
        foreach (var collection in collections)
        {
            await WriteFactsAsync(engine, collection, [.. Enumerable.Range(0, 4).Select(_ => (IReadOnlyList<DocumentFact>)
            [
                .. Enumerable.Range(0, 2).Select(_ => Thing(Key())),
                .. Enumerable.Range(0, 6).Select(_ => new DocumentFact(Pick("uses", "made-by"), Key())
                {
                    Target = Key(),
                    Certainty = Pick(20, 50, 100),
                    Link = Pick(null, null, null, new FactLink("external"), new FactLink("exact") { Key = Key() }, To(Pick(collections), Key())),
                }),
            ])]);
        }
        var all = (await engine.FindFactsAsync(new FactQuery(new SearchFilter(collections)) { Limit = 1_000 }, cancellationToken: Ct)).Items;
        Assert.Equal(96, all.Count);
        var reached = 0;
        for (var round = 0; round < 150; round++)
        {
            string[] filter = [.. collections.Where(_ => random.Next(4) > 0)];
            filter = filter.Length == 0 ? [CollectionA] : filter;
            var walk = new FactWalk(new SearchFilter(filter), [.. Enumerable.Range(0, random.Next(1, 3)).Select(_ => new FactNode(Pick(filter), Key()))])
            {
                Direction = Pick(FactDirection.Both, FactDirection.Outgoing, FactDirection.Incoming),
                Kinds = Pick<string[]?>(null, ["uses"]),
                MinCertainty = Pick(0, 50),
                MaxDepth = random.Next(1, 6),
            };
            var graph = await engine.WalkFactsAsync(walk, cancellationToken: Ct);
            var (nodes, relations) = Expect(all, walk);
            Assert.False(graph.IsTruncated);
            Assert.Equal(nodes.Order(), Describe(graph).Split(' ').Order());
            Assert.Equal(relations.Order(), graph.Relations.Select(relation => relation.Id).Order());
            Assert.Equal(graph.Nodes.Select(node => node.Depth).Order(), graph.Nodes.Select(node => node.Depth));
            reached += nodes.Count;
        }
        Assert.True(reached > 600, $"The walks reached only {reached} things.");
    }

    /// <summary>The rules of <see cref="FactWalk"/>, without any thought of speed.</summary>
    private static (List<string> Nodes, List<long> Relations) Expect(IReadOnlyList<StoredFact> all, FactWalk walk)
    {
        var visible = walk.Filter.CollectionIds;
        var facts = all.Where(fact => visible.Contains(fact.CollectionId)).ToList();
        var declared = facts.Where(fact => fact.Fact.Target is null).Select(fact => new FactNode(fact.CollectionId, fact.Fact.Key)).ToHashSet();
        List<FactNode> LeadsTo(StoredFact relation)
        {
            if (relation.Fact.Link is { } link)
            {
                return link.Key is null || (link.CollectionId is { } linked && !visible.Contains(linked))
                    ? [] : [new FactNode(link.CollectionId ?? relation.CollectionId, link.Key)];
            }
            var own = new FactNode(relation.CollectionId, relation.Fact.Target!);
            var others = visible.Distinct().Select(collection => own with { CollectionId = collection }).Where(declared.Contains).ToList();
            return declared.Contains(own) || others.Count == 0 ? [own] : others;
        }
        var relations = facts.Where(fact => fact.Fact.Target is not null && fact.Fact.Certainty >= walk.MinCertainty
            && (walk.Kinds is null || walk.Kinds.Contains(fact.Fact.Kind))).ToList();
        var found = walk.Start.Distinct().ToDictionary(node => node, _ => (Depth: 0, Certainty: 100, IsFollowed: true));
        var used = new HashSet<long>();
        for (var depth = 0; depth < walk.MaxDepth; depth++)
        {
            foreach (var (from, state) in found.Where(node => node.Value.Depth == depth && node.Value.IsFollowed).ToList())
            {
                void Reach(FactNode node, StoredFact relation, bool isFollowed)
                {
                    used.Add(relation.Id);
                    var certainty = Math.Min(state.Certainty, relation.Fact.Certainty);
                    if (!found.TryGetValue(node, out var known))
                    {
                        found[node] = (depth + 1, certainty, isFollowed);
                    }
                    else if (known.Depth == depth + 1)
                    {
                        found[node] = (known.Depth, Math.Max(known.Certainty, certainty), known.IsFollowed || isFollowed);
                    }
                }
                foreach (var relation in relations)
                {
                    if (walk.Direction != FactDirection.Incoming && relation.CollectionId == from.CollectionId && relation.Fact.Key == from.Key)
                    {
                        used.Add(relation.Id);
                        LeadsTo(relation).ForEach(node => Reach(node, relation, declared.Contains(node)));
                    }
                    if (walk.Direction != FactDirection.Outgoing && LeadsTo(relation).Contains(from))
                    {
                        Reach(new FactNode(relation.CollectionId, relation.Fact.Key), relation, isFollowed: true);
                    }
                }
            }
        }
        return ([.. found.Select(node => $"{node.Key.CollectionId[^1]}/{node.Key.Key}:{node.Value.Depth}:{node.Value.Certainty}")], [.. used]);
    }

    // ---------------------------------------------------------------- links

    [Fact]
    public async Task A_linker_decides_only_what_is_new()
    {
        await using var engine = await OpenAsync();
        _first.Set("a", "uses soup salt\nuses soup pepper");
        _first.Set("b", "uses bread salt");
        _second.Set("goods", "thing goods/1");
        await SyncAsync(engine);
        var store = engine.Store!;
        var work = new FactQuery(new SearchFilter([CollectionA])) { Unlinked = true };

        async Task<int> LinkAsync()
        {
            // A linker of an application: "salt" is sold as "goods/1", for everything else there is nothing.
            var open = (await engine.FindFactsAsync(work, cancellationToken: Ct)).Items;
            return await store.SetFactLinksAsync(
                await engine.GetStoredCollectionIdAsync(CollectionA, cancellationToken: Ct),
                [.. open.Select(fact => new FactLinkUpdate(fact.Id, fact.Fact.Target == "salt" ? To(CollectionB, "goods/1") : new FactLink("none")))], Ct);
        }
        Assert.Equal(3, await LinkAsync());
        Assert.Empty(await FindAsync(engine, work));
        Assert.Equal(["a/bread>salt=b/goods/1", "a/soup>salt=b/goods/1"], (await FindAsync(engine, new FactQuery(Both) { Targets = ["goods/1"] })).Order());

        // A run that finds nothing new leaves the links. A changed document has new relations, and only those are open.
        await SyncAsync(engine);
        Assert.Empty(await FindAsync(engine, work));
        _first.Set("b", "uses bread salt\nuses bread flour");
        await SyncAsync(engine);
        Assert.Equal(["a/bread>salt", "a/bread>flour"], await FindAsync(engine, work));
        Assert.Equal(2, await LinkAsync());

        // The rebuilt target has another stored id; the links name the one of the application.
        await RebuildAsync(engine, CollectionB);
        Assert.Equal(2, (await FindAsync(engine, new FactQuery(Both) { Targets = ["goods/1"] })).Length);
        Assert.Equal("b/goods/1:0:100 a/bread:1:100 a/soup:1:100", string.Join(' ',
            (await WalkAsync(engine, From(CollectionB, "goods/1"))).Split(' ').OrderBy(node => node[0] == 'a').ThenBy(node => node, StringComparer.Ordinal)));

        // The rebuilt collection has new facts of the extractor, with the links that were decided. Only a changed document is open again.
        _first.Set("a", "uses soup salt\nuses soup pepper\nuses soup leek");
        await RebuildAsync(engine, CollectionA);
        Assert.Equal(["a/soup>salt", "a/soup>pepper", "a/soup>leek"], await FindAsync(engine, work));
        Assert.Equal(3, await LinkAsync());
        Assert.Equal(2, (await FindAsync(engine, new FactQuery(Both) { Targets = ["goods/1"] })).Length);
    }

    [Fact]
    public async Task Links_to_a_removed_collection_are_found_and_reset()
    {
        await using var engine = await OpenAsync();
        await WriteFactsAsync(engine, CollectionA,
            [Uses("a", "x", link: To(CollectionB, "gone")), Uses("b", "x", link: new FactLink("exact") { Key = "own" }), Uses("c", "x", link: To(CollectionA, "own"))]);
        await WriteFactsAsync(engine, CollectionB, [Thing("gone")]);
        await engine.Store!.DeleteCollectionAsync(CollectionB, Ct);

        // The link stays and leads to nothing.
        var walk = From(CollectionA, "a") with { MaxDepth = 3 };
        Assert.Equal("a/a:0:100 b/gone:1:100", await WalkAsync(engine, walk));
        Assert.Empty(await FindAsync(engine, new FactQuery(Both) { Keys = ["gone"] }));
        var query = new FactQuery(new SearchFilter([CollectionA])) { LinkedCollectionIds = [CollectionB], LinkScope = [CollectionB] };
        var broken = Assert.Single((await engine.FindFactsAsync(query, cancellationToken: Ct)).Items);
        Assert.Equal(1, await engine.Store.SetFactLinksAsync(CollectionA, [new FactLinkUpdate(broken.Id, null)], Ct));
        Assert.Equal(["a/a>x"], await FindAsync(engine, new FactQuery(Both) { Unlinked = true }));
        Assert.Equal("a/a:0:100 a/x:1:100", await WalkAsync(engine, walk));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_link_to_a_collection_the_reader_may_not_see_tells_nothing(bool rebuilt)
    {
        var extractor = new LinkingExtractor(To(CollectionB, "secret"));
        await using (var indexing = await EngineBuilder.Create().UseStore(Factory.Create("main")).AddFactExtractors([extractor]).OpenAsync(Ct))
        {
            indexing.SetCollection(new CollectionSpec(CollectionA, [ConnectorSource.Create(SourceA, _first)]));
            _first.Set("a", "uses a x");
            _first.Set("b", "uses named x\nuses unnamed x");
            await SyncAsync(indexing);
            if (rebuilt)
            {
                await RebuildAsync(indexing, CollectionA);
            }
        }
        await using var engine = await OpenAsync();
        await WriteFactsAsync(engine, CollectionB, [Thing("secret"), Thing("x"), Uses("secret", "more")]);

        var narrow = new SearchFilter([CollectionA]);
        Assert.Equal(["a/a>x=hidden", "a/named>x=a/own", "a/unnamed>x=?/own"], await FindAsync(engine, new FactQuery(narrow)));
        Assert.Empty(await FindAsync(engine, new FactQuery(narrow) { Targets = ["secret"] }));
        Assert.Empty(await FindAsync(engine, new FactQuery(narrow) { LinkedCollectionIds = [CollectionB] }));
        Assert.Empty(await FindAsync(engine, new FactQuery(narrow) { Unlinked = true }));
        // Links inside the collection count for its id, whatever it is stored under and whether the link names it or not.
        Assert.Equal(["a/named>x=a/own", "a/unnamed>x=?/own"], await FindAsync(engine, new FactQuery(narrow) { LinkedCollectionIds = [CollectionA] }));
        Assert.Equal(["a/a>x=b/secret"], await FindAsync(engine, new FactQuery(narrow) { Targets = ["secret"], LinkScope = [CollectionA, CollectionB] }));

        // The walk shows the relation from its own side, and does not follow it: not even to the target that B declares.
        var graph = await engine.WalkFactsAsync(From(CollectionA, "a", narrow) with { MaxDepth = 4 }, cancellationToken: Ct);
        Assert.Equal("a/a:0:100", Describe(graph));
        Assert.Equal("a/a>x=hidden", Describe(Assert.Single(graph.Relations)));
        Assert.Equal("a/x:0:100", await WalkAsync(engine, From(CollectionA, "x", narrow)));
        Assert.Equal("a/a:0:100 b/secret:1:100 b/more:2:100", await WalkAsync(engine, From(CollectionA, "a") with { MaxDepth = 4 }));
    }

    /// <summary>Gives the relation of "a" a link, and the others one inside the collection, with and without its name.</summary>
    private sealed class LinkingExtractor(FactLink link) : IFactExtractor
    {
        public string Id => "linking";

        public string Version => "1";

        public bool Reads(string kind) => true;

        public ValueTask<IReadOnlyList<DocumentFact>> ExtractAsync(FactDocument document, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<IReadOnlyList<DocumentFact>>([.. LineFactExtractor.Find(document.Text).Select(fact => fact with
            {
                Link = fact.Key == "a" ? link : new FactLink("exact") { Key = "own", CollectionId = fact.Key == "named" ? document.CollectionId : null },
            })]);
    }

    /// <summary>Counts the queries for facts. Without snapshots, because the reader of a snapshot is the inner store itself.</summary>
    private sealed class CountingStore(IndexStoreBase inner) : DelegatingIndexStore(inner)
    {
        public int Finds { get; set; }

        public override StoreCapabilities Capabilities => base.Capabilities with { ReadSnapshot = CapabilityLevel.Emulated };

        protected override ValueTask<FactPage> FindFactsCoreAsync(FactQuery query, CancellationToken cancellationToken)
        {
            Finds++;
            return base.FindFactsCoreAsync(query, cancellationToken);
        }
    }

    /// <summary>Lets a test act in the middle of a read.</summary>
    private sealed class SwappingStore(IndexStoreBase inner) : DelegatingIndexStore(inner)
    {
        public Func<Task>? BeforeFind { get; set; }

        public Func<Task>? AfterSnapshot { get; set; }

        protected override async ValueTask<FactPage> FindFactsCoreAsync(FactQuery query, CancellationToken cancellationToken)
        {
            await (BeforeFind?.Invoke() ?? Task.CompletedTask);
            return await base.FindFactsCoreAsync(query, cancellationToken);
        }

        protected override async ValueTask<ReadSnapshot> BeginReadSnapshotCoreAsync(string collectionId, CancellationToken cancellationToken)
        {
            var snapshot = await base.BeginReadSnapshotCoreAsync(collectionId, cancellationToken);
            await (AfterSnapshot?.Invoke() ?? Task.CompletedTask);
            return snapshot;
        }
    }
}
