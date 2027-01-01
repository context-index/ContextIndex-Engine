// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Runtime.CompilerServices;
using ContextIndex.Engine.Facts;
using ContextIndex.Engine.Storage;
using Xunit;

namespace ContextIndex.Engine.Testing;

/// <summary>
/// Contract tests of <see cref="StoreFeature.Facts"/>. Every store with the feature has to pass them; for a store without it they do nothing
/// (<see cref="OptionalStoreContractTests{TFactory}"/> checks that it refuses facts).
/// </summary>
public abstract class FactStoreContractTests<TFactory> : StoreTestBase<TFactory>
    where TFactory : IStoreFactory, new()
{
    private const string Reader = "reader";
    private const string Linker = "linker";

    // ---------------------------------------------------------------- write and read

    [Fact]
    public async Task Facts_are_read_back_unchanged()
    {
        if (await OpenFactStoreAsync() is not { } store)
        {
            return;
        }
        DocumentFact[] facts =
        [
            new("recipe", "وصفة/كبسة")
            {
                Name = "كَبْسَة", Parent = "أطباق", Certainty = 0, Lines = new LineRange(1, 9), Page = 3, PassageOrdinal = 0,
                Attributes = new Dictionary<string, string> { ["نوع"] = "رئيسي", ["empty"] = "", ["quote"] = "\"\\'\n\t%_" },
            },
            new("uses", "cafe\u0301") { Target = "caf\u00e9", Name = "e\u0301", Link = new FactLink("exact") { CollectionId = CollectionA, Key = "caf\u00e9" } },
            new("uses", new string('k', FactRules.MaxKeyLength)) { Target = new string('ط', FactRules.MaxKeyLength), Name = new string('N', FactRules.MaxKeyLength) },
            new("uses", "a") { Target = "nowhere", Link = new FactLink("external") },
            new("uses", "a") { Target = "nowhere", Link = new FactLink("external") },
            new("uses", "\U0001F35A rice") { Target = " spaces ", Name = "\uFFFD\uE000\U0001F35A" },
            new("minimal", "m"),
        ];
        await WriteAsync(store, Doc("a", "text") with { FactSets = [new FactSet(Reader, "1", facts)] });

        var stored = await FindAllAsync(store, new FactQuery(All()));
        Assert.Equal(facts.Select(Describe), stored.Select(fact => Describe(fact.Fact)));
        Assert.All(stored, fact =>
        {
            Assert.Equal((CollectionA, SourceA, "a", Reader), (fact.CollectionId, fact.SourceId, fact.DocumentKey, fact.Producer));
            Assert.False(fact.IsLinkHidden);
        });
        Assert.Equal(stored.Select(fact => fact.Id).Order().Distinct(), stored.Select(fact => fact.Id));
        foreach (var key in facts.Select(fact => fact.Key).Distinct())
        {
            // Compared ordinal: the composed and the decomposed form are two keys.
            Assert.Equal(facts.Count(fact => fact.Key == key), (await FindAllAsync(store, new FactQuery(All()) { Keys = [key] })).Count);
        }

        await using var reopened = CreateStore();
        await reopened.OpenAsync(StoreOpenMode.ReadOnly, cancellationToken: Ct);
        Assert.Equal(stored.Select(Describe), (await FindAllAsync(reopened, new FactQuery(All()))).Select(Describe));
    }

    [Fact]
    public async Task A_store_without_facts_answers_with_none()
    {
        if (await OpenFactStoreAsync() is not { } store)
        {
            return;
        }
        await WriteAsync(store, Doc("a"), Doc("b") with { FactSets = [] });
        var generation = await GenerationAsync(store);
        Assert.Empty((await store.FindFactsAsync(new FactQuery(All()), Ct)).Items);
        Assert.Empty(await store.GetFactSetStatesAsync(CollectionA, SourceA, Ct));
        Assert.Equal(0, await store.DeleteFactSetsAsync(CollectionA, Reader, Ct));
        Assert.Equal(0, await store.SetFactLinksAsync(CollectionA, [new FactLinkUpdate(1, new FactLink("exact"))], Ct));
        Assert.Equal(0, (await store.ReplaceFactSetsAsync(CollectionA, [], Ct)).Written);
        Assert.Equal(["a", "b"], (await store.GetPendingFactsPageAsync(CollectionA, Reader, "1", null, 10, Ct)).Items.Select(item => item.Key));
        Assert.Equal(generation, await GenerationAsync(store));
        if (store.Capabilities.IsCallable(StoreFeature.Statistics))
        {
            Assert.Equal(0, (await store.GetStatisticsAsync(CollectionA, Ct)).Facts);
        }
    }

    [Fact]
    public async Task A_producer_replaces_only_its_own_set()
    {
        if (await OpenFactStoreAsync() is not { } store)
        {
            return;
        }
        var document = Doc("a", "text");
        await WriteAsync(store, document with { FactSets = [Set(Reader, "1", "r1", "r2"), Set(Linker, "1", "l1")] });
        var before = await FindAllAsync(store, new FactQuery(All()));
        var generation = await GenerationAsync(store);

        var result = await store.ReplaceFactSetsAsync(CollectionA, [Write(document, Set(Reader, "2", "r3"))], Ct);

        Assert.Equal(1, result.Written);
        Assert.Empty(result.Rejected);
        Assert.Equal(["l1", "r3"], await KeysAsync(store));
        var after = await FindAllAsync(store, new FactQuery(All()));
        Assert.True(after.Single(fact => fact.Fact.Key == "r3").Id > before.Max(fact => fact.Id), "The id of a fact is used again.");
        Assert.NotEqual(generation, await GenerationAsync(store));
        Assert.Equal(
            [new FactSetState("a", Linker, "1", null), new FactSetState("a", Reader, "2", null)],
            await store.GetFactSetStatesAsync(CollectionA, SourceA, Ct));

        // An empty set says "read, found nothing"; a set with a problem says why there is nothing.
        var problem = EngineMessage.Create(EngineMessageCodes.FactsTooMany, ("Producer", Linker), ("Limit", 5));
        await store.ReplaceFactSetsAsync(
            CollectionA, [Write(document, Set(Reader, "3")), Write(document, new FactSet(Linker, "2", []) { Problem = problem })], Ct);
        Assert.Empty(await KeysAsync(store));
        Assert.Equal(
            [new FactSetState("a", Linker, "2", EngineMessageCodes.FactsTooMany), new FactSetState("a", Reader, "3", null)],
            await store.GetFactSetStatesAsync(CollectionA, SourceA, Ct));

        Assert.Equal(1, await store.DeleteFactSetsAsync(CollectionA, Linker, Ct));
        Assert.Equal(0, await store.DeleteFactSetsAsync(CollectionA, Linker, Ct));
        Assert.Equal([Reader], (await store.GetFactSetStatesAsync(CollectionA, SourceA, Ct)).Select(state => state.Producer));
        Assert.NotNull(await store.FindDocumentAsync(CollectionA, SourceA, "a", Ct));
    }

    [Fact]
    public async Task Facts_and_passages_change_together()
    {
        if (await OpenFactStoreAsync() is not { } store)
        {
            return;
        }
        var first = Doc("a", "first");
        await WriteAsync(store, first with { FactSets = [Set(Reader, "1", "r1"), Set(Linker, "1", "l1")] });
        await EmbedAllAsync(store);
        async Task<int> PendingPassagesAsync() => (await store.GetPendingEmbeddingsPageAsync(CollectionA, Model, null, 10, Ct)).Items.Count;

        // Unchanged content without sets: everything stays.
        await WriteAsync(store, first with { ChangeToken = "t2" });
        Assert.Equal(["l1", "r1"], await KeysAsync(store));

        // Unchanged content with a set: only that set changes, and the passages keep their vectors.
        await WriteAsync(store, first with { FactSets = [Set(Reader, "2", "r2")] });
        Assert.Equal(["l1", "r2"], await KeysAsync(store));
        Assert.Equal(0, await PendingPassagesAsync());

        // Another content: the sets of all producers go, only the new ones remain.
        var second = Doc("a", "second");
        await WriteAsync(store, second with { FactSets = [Set(Reader, "2", "r3")] });
        Assert.Equal(["r3"], await KeysAsync(store));

        // Another fingerprint of the analyzer: the passages may have moved.
        await WriteAsync(store, second with { AnalyzerFingerprint = "analyzer-2" });
        Assert.Empty(await KeysAsync(store));

        if (store.Capabilities.IsCallable(StoreFeature.StreamedWrite))
        {
            var streamed = Doc("s", "one") with { Chunks = [] };
            await store.UpsertStreamedDocumentAsync(streamed with { FactSets = [Set(Reader, "1", "s1")] }, AsyncChunks("one"), Ct);
            Assert.Equal(["s1"], await KeysAsync(store));
            var other = streamed with { ContentHash = ContentHash.Compute("two") };
            await store.UpsertStreamedDocumentAsync(other with { FactSets = [Set(Linker, "1", "s2")] }, AsyncChunks("two"), Ct);
            Assert.Equal(["s2"], await KeysAsync(store));
        }
    }

    [Fact]
    public async Task A_new_extractor_version_keeps_passages_and_vectors()
    {
        if (await OpenFactStoreAsync() is not { } store)
        {
            return;
        }
        var document = Doc("a", ["one", "two"]);
        await WriteAsync(store, document with { FactSets = [Set(Reader, "1", "old")] });
        await EmbedAllAsync(store);
        var stored = (await store.FindDocumentAsync(CollectionA, SourceA, "a", Ct))!;
        var chunks = (await ChunksOfAsync(store, stored.Id)).Select(chunk => (chunk.Id, chunk.Text)).ToList();

        await store.ReplaceFactSetsAsync(CollectionA, [Write(document, Set(Reader, "2", "new"))], Ct);

        Assert.Equal(["new"], await KeysAsync(store));
        Assert.Equal(chunks, (await ChunksOfAsync(store, stored.Id)).Select(chunk => (chunk.Id, chunk.Text)));
        Assert.Empty((await store.GetPendingEmbeddingsPageAsync(CollectionA, Model, null, 10, Ct)).Items);
    }

    [Fact]
    public async Task Facts_go_with_their_document()
    {
        if (await OpenFactStoreAsync() is not { } store)
        {
            return;
        }
        IndexDocument With(string key, string collectionId = CollectionA, Guid? source = null) =>
            Doc(key, ["text of " + key], collectionId, source) with { FactSets = [Set(Reader, "1", key)] };
        await WriteAsync(store,
            With("a"), With("b"), With("c"), With("d", source: SourceB), With("e", CollectionB), With("f", CollectionB, SourceB));
        var everywhere = new SearchFilter([CollectionA, CollectionB]);
        Assert.Equal(["a", "b", "c", "d", "e", "f"], await KeysAsync(store, everywhere));

        await store.DeleteDocumentsAsync(CollectionA, SourceA, ["a"], Ct);
        Assert.Equal(["b", "c", "d", "e", "f"], await KeysAsync(store, everywhere));

        if (store.Capabilities.IsCallable(StoreFeature.Sweep))
        {
            var run = await store.BeginRunAsync(CollectionA, SourceA, Ct);
            await store.MarkSeenAsync(run, ["c"], Ct);
            await store.RemoveUnseenAsync(run, Ct);
            Assert.Equal(["c", "d", "e", "f"], await KeysAsync(store, everywhere));
        }
        await store.DeleteSourceAsync(CollectionA, SourceB, Ct);
        await store.DeleteDocumentsAsync(CollectionA, SourceA, ["b"], Ct);
        Assert.Equal(["c", "e", "f"], await KeysAsync(store, everywhere));
        await store.DeleteCollectionAsync(CollectionB, Ct);
        Assert.Equal(["c"], await KeysAsync(store, everywhere));

        // A new document with an old key has no old facts.
        await WriteAsync(store, Doc("a", "text of a"));
        Assert.Equal(["c"], await KeysAsync(store, everywhere));
        Assert.Equal(["c"], (await store.GetFactSetStatesAsync(CollectionA, SourceA, Ct)).Select(state => state.Key));
        if (store.Capabilities.IsCallable(StoreFeature.Statistics))
        {
            Assert.Equal(1, (await store.GetStatisticsAsync(CollectionA, Ct)).Facts);
            Assert.Equal(0, (await store.GetStatisticsAsync(CollectionB, Ct)).Facts);
        }
    }

    [Fact]
    public async Task Work_that_is_not_about_facts_keeps_them()
    {
        if (await OpenFactStoreAsync() is not { } store)
        {
            return;
        }
        await WriteAsync(store, Doc("a", "text") with { FactSets = [Set(Reader, "1", "a")] });
        await EmbedAllAsync(store);
        var before = (await FindAllAsync(store, new FactQuery(All()))).Select(Describe).ToList();
        if (store.Capabilities.IsCallable(StoreFeature.PruneEmbeddings))
        {
            await store.PruneEmbeddingsAsync(["another-model"], Ct);
        }
        if (store.Capabilities.IsCallable(StoreFeature.InstanceId))
        {
            await store.RenewInstanceIdAsync(Ct);
        }
        await store.SetMetaAsync("host", "value", Ct);
        await store.UpdateRevisionsAsync(CollectionA, [new RevisionUpdate(SourceA, "a", "t9")], Ct);
        await WriteAsync(store, Doc("b"), Doc("c", ["x"], CollectionB));
        await store.DeleteDocumentsAsync(CollectionA, SourceA, ["b"], Ct);
        Assert.Equal(before, (await FindAllAsync(store, new FactQuery(All()))).Select(Describe));
    }

    [Fact]
    public async Task Facts_of_another_content_are_refused()
    {
        if (await OpenFactStoreAsync() is not { } store)
        {
            return;
        }
        var old = Doc("a", "old");
        var current = Doc("a", "new");
        await WriteAsync(store, current with { FactSets = [Set(Reader, "1", "kept")] }, Doc("b"));

        var result = await store.ReplaceFactSetsAsync(CollectionA,
        [
            Write(old, Set(Reader, "2", "stale")),
            Write(Doc("b"), Set(Reader, "2", "fits")),
            Write(Doc("missing"), Set(Reader, "2", "lost")),
            Write(Doc("b"), Set(Linker, "2", "other source")) with { SourceId = SourceB },
        ], Ct);

        Assert.Equal(1, result.Written);
        Assert.Equal(["a", "missing", "b"], result.Rejected.Select(rejection => rejection.Key));
        Assert.All(result.Rejected, rejection => Assert.Equal(EngineMessageCodes.FactsOutdated, rejection.Reason.Code));
        Assert.Equal(["fits", "kept"], await KeysAsync(store));
    }

    [Fact]
    public async Task Invalid_sets_leave_the_old_one()
    {
        if (await OpenFactStoreAsync() is not { } store)
        {
            return;
        }
        var document = Doc("a", "text");
        await WriteAsync(store, document with { FactSets = [Set(Reader, "1", "old")] });
        DocumentFact good = new("kind", "good");
        FactSet[] invalid =
        [
            new(Reader, "2", [good, new DocumentFact("kind", "")]),
            new(Reader, "2", [good, new DocumentFact("", "key")]),
            new(Reader, "2", [good, good with { Key = new string('k', FactRules.MaxKeyLength + 1) }]),
            new(Reader, "2", [good with { Key = "nul\0" }]),
            new(Reader, "2", [good with { Name = "\uD800" }]),
            new(Reader, "2", [good with { Certainty = 101 }]),
            new(Reader, "2", [good with { Link = new FactLink("exact") }]),
            new(Reader, "2", [good with { Attributes = Enumerable.Range(0, 33).ToDictionary(i => $"n{i}", _ => "v") }]),
            new(Reader, "2", [good]) { Problem = new EngineMessage(EngineMessageCodes.FactsFailed) },
            new(Reader, "", [good]),
            new("Not A Producer", "2", [good]),
        ];
        foreach (var set in invalid)
        {
            var result = await store.ReplaceFactSetsAsync(CollectionA, [Write(document, set)], Ct);
            Assert.Equal(0, result.Written);
            Assert.Equal(EngineMessageCodes.FactInvalid, Assert.Single(result.Rejected).Reason.Code);
            Assert.DoesNotContain("good", result.Rejected[0].Reason.ToString(), StringComparison.Ordinal);

            // With the document the whole document is refused: new text without its facts would look complete.
            var upsert = await store.UpsertDocumentsAsync([Doc("a", "newer") with { FactSets = [set] }, Doc("b")], Ct);
            Assert.Equal("a", Assert.Single(upsert.Rejected).Key);
        }
        var twice = await store.UpsertDocumentsAsync([Doc("a", "newer") with { FactSets = [Set(Reader, "2", "x"), Set(Reader, "3", "y")] }], Ct);
        Assert.Equal(EngineMessageCodes.FactInvalid, Assert.Single(twice.Rejected).Reason.Code);
        Assert.Equal(["old"], await KeysAsync(store));
        Assert.Equal(document.ContentHash, (await store.FindDocumentAsync(CollectionA, SourceA, "a", Ct))!.ContentHash);
    }

    [Fact]
    public async Task Kinds_with_the_engine_prefix_are_refused()
    {
        if (await OpenFactStoreAsync() is not { } store)
        {
            return;
        }
        var document = Doc("a", "text");
        await WriteAsync(store, document);
        var reserved = new FactSet(Reader, "1", [new DocumentFact(FactRules.ReservedKindPrefix + "section", "k")]);
        var result = await store.ReplaceFactSetsAsync(CollectionA, [Write(document, reserved)], Ct);
        Assert.Equal(EngineMessageCodes.FactInvalid, Assert.Single(result.Rejected).Reason.Code);
        Assert.Empty(await KeysAsync(store));

        // With the document they may come from the engine itself.
        await WriteAsync(store, document with { FactSets = [reserved] });
        Assert.Equal(["k"], await KeysAsync(store));
    }

    [Fact]
    public async Task A_cancelled_write_leaves_nothing()
    {
        if (await OpenFactStoreAsync() is not { } store)
        {
            return;
        }
        var document = Doc("a", "text");
        await WriteAsync(store, document with { FactSets = [Set(Reader, "1", "old")] });
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var facts = new CancellingFacts(5_000, 3_000, cancellation);
        // The first pass is the validation, the second one the write.
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await store.ReplaceFactSetsAsync(
            CollectionA, [Write(document, Set(Linker, "1", "first")), Write(document, new FactSet(Reader, "2", facts))], cancellation.Token));
        Assert.Equal(["old"], await KeysAsync(store));
        Assert.Equal([new FactSetState("a", Reader, "1", null)], await store.GetFactSetStatesAsync(CollectionA, SourceA, Ct));
    }

    // ---------------------------------------------------------------- pending

    [Fact]
    public async Task Pending_documents_are_those_without_the_asked_version()
    {
        if (await OpenFactStoreAsync() is not { } store)
        {
            return;
        }
        var documents = Enumerable.Range(0, 7).Select(i => Doc($"d{i}", $"text {i}")).ToArray();
        await WriteAsync(store, [.. documents, Doc("elsewhere", ["x"], CollectionB)]);
        await store.ReplaceFactSetsAsync(CollectionA,
        [
            Write(documents[1], Set(Reader, "2")),
            Write(documents[2], Set(Reader, "1", "old")),
            Write(documents[3], Set(Linker, "2", "other")),
            Write(documents[4], new FactSet(Reader, "2", []) { Problem = new EngineMessage(EngineMessageCodes.FactsFailed) }),
        ], Ct);

        var pending = new List<PendingFactDocument>();
        long? cursor = null;
        do
        {
            var page = await store.GetPendingFactsPageAsync(CollectionA, Reader, "2", cursor, 2, Ct);
            Assert.InRange(page.Items.Count, 1, 2);
            pending.AddRange(page.Items);
            cursor = page.NextCursor;
        }
        while (cursor is not null);
        Assert.Equal(["d0", "d2", "d3", "d5", "d6"], pending.Select(item => item.Key));
        Assert.All(pending, item => Assert.Equal((SourceA, DocumentKind.Text), (item.SourceId, item.Kind)));

        // What it returns is what a write needs.
        var result = await store.ReplaceFactSetsAsync(
            CollectionA, [.. pending.Select(item => new FactSetWrite(item.SourceId, item.Key, item.ContentHash, Set(Reader, "2")))], Ct);
        Assert.Equal(5, result.Written);
        Assert.Empty((await store.GetPendingFactsPageAsync(CollectionA, Reader, "2", null, 10, Ct)).Items);
    }

    // ---------------------------------------------------------------- queries

    /// <summary>With <see cref="SearchFilter.KeyPrefixRecursive"/> false, facts of a grandchild document are excluded.</summary>
    [Fact]
    public async Task A_non_recursive_key_prefix_excludes_facts_of_grandchild_documents()
    {
        if (await OpenFactStoreAsync() is not { } store)
        {
            return;
        }
        var direct = Doc("folder/1", "text");
        var nested = Doc("folder/sub/2", "text");
        await WriteAsync(store, direct, nested);
        await store.ReplaceFactSetsAsync(CollectionA, [Write(direct, Set(Reader, "1", "direct")), Write(nested, Set(Reader, "1", "nested"))], Ct);

        var recursive = new SearchFilter([CollectionA]) { KeyPrefix = "folder/" };
        Assert.Equal(["direct", "nested"], await KeysAsync(store, recursive));

        var nonRecursive = recursive with { KeyPrefixRecursive = false };
        Assert.Equal(["direct"], await KeysAsync(store, nonRecursive));
    }

    [Fact]
    public async Task Every_condition_alone_and_in_pairs_returns_what_a_filter_in_memory_returns()
    {
        if (await OpenFactStoreAsync() is not { } store)
        {
            return;
        }
        await WriteRandomFactsAsync(store);
        var everywhere = new SearchFilter([CollectionA, CollectionB]);
        // Every link is visible here; the expected answers of a query then follow from its own scope.
        var all = await FindAllAsync(store, new FactQuery(everywhere) { LinkScope = [CollectionA, CollectionB, "elsewhere"] });
        Assert.Equal(480, all.Count);
        var documents = new Dictionary<string, StoredDocument>(StringComparer.Ordinal);
        foreach (var collection in everywhere.CollectionIds)
        {
            foreach (var document in await ListAllAsync(store, new DocumentListQuery(collection)))
            {
                documents[document.Key] = document;
            }
        }
        (string Name, Func<FactQuery, FactQuery> Apply)[] conditions =
        [
            ("collection", q => q with { Filter = q.Filter with { CollectionIds = [CollectionA] } }),
            ("source", q => q with { Filter = q.Filter with { SourceIds = [SourceB] } }),
            ("document kinds", q => q with { Filter = q.Filter with { Kinds = [DocumentKind.Text, "other"] } }),
            ("language", q => q with { Filter = q.Filter with { Languages = ["ar"] } }),
            ("kind", q => q with { Kinds = ["uses"] }),
            ("kinds", q => q with { Kinds = ["uses", "made-by", "unknown"] }),
            ("producer", q => q with { Producers = [Linker] }),
            ("declarations", q => q with { Shape = FactShape.Declarations }),
            ("relations", q => q with { Shape = FactShape.Relations }),
            ("key", q => q with { Keys = ["thing-1"] }),
            ("keys", q => q with { Keys = ["thing-1", "Thing-1", "شيء-2"] }),
            ("target", q => q with { Targets = ["thing-2"] }),
            ("targets", q => q with { Targets = ["thing-2", "linked-1", "linked-2"] }),
            ("parent", q => q with { Parent = "group-1" }),
            ("exact name", q => q with { Name = "SAFFRON 100% رز" }),
            ("prefix", q => q with { Name = "saffron_1", NameMatch = FactNameMatch.Prefix }),
            ("prefix with a sign", q => q with { Name = "Saffron 100%", NameMatch = FactNameMatch.Prefix }),
            ("part", q => q with { Name = "FRON", NameMatch = FactNameMatch.Contains }),
            ("arabic part", q => q with { Name = "رز", NameMatch = FactNameMatch.Contains }),
            ("document", q => q with { Document = new FactDocumentRef(CollectionA, SourceA, "d0") }),
            ("certainty", q => q with { MinCertainty = 60 }),
            ("unlinked", q => q with { Unlinked = true }),
            ("linked", q => q with { LinkedCollectionIds = [CollectionB] }),
            ("linked and own", q => q with { LinkedCollectionIds = [CollectionA, "elsewhere"] }),
            ("scope", q => q with { LinkScope = [CollectionA] }),
            ("wide scope", q => q with { LinkScope = [CollectionA, "elsewhere"] }),
            // Protected keys have no prefix to search.
            .. store is ValueProtectingIndexStore { Options.ProtectDocumentKeys: true }
                ? Array.Empty<(string, Func<FactQuery, FactQuery>)>()
                : [("key prefix", q => q with { Filter = q.Filter with { KeyPrefix = "d1" } })],
        ];
        var hits = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < conditions.Length; i++)
        {
            for (var j = i; j < conditions.Length; j++)
            {
                var query = conditions[j].Apply(conditions[i].Apply(new FactQuery(everywhere))) with { Limit = 1_000 };
                var expected = all.Select(fact => Expect(fact, documents[fact.DocumentKey], query)).OfType<StoredFact>().Select(Describe).ToList();
                var page = await store.FindFactsAsync(query, Ct);
                Assert.True(
                    expected.SequenceEqual(page.Items.Select(Describe)),
                    $"{conditions[i].Name} + {conditions[j].Name}: expected {expected.Count} facts, got {page.Items.Count}.");
                Assert.Null(page.NextCursor);
                if (i == j && expected.Count > 0)
                {
                    hits.Add(conditions[i].Name);
                }
            }
        }
        // A condition that never matches proves nothing.
        Assert.Equal(conditions.Select(condition => condition.Name), conditions.Select(condition => condition.Name).Where(hits.Contains));
    }

    [Fact]
    public async Task Pages_are_complete_and_without_doubles_under_a_steady_writer()
    {
        if (await OpenFactStoreAsync() is not { } store)
        {
            return;
        }
        await WriteAsync(store, Doc("steady", "text") with
        {
            FactSets = [Set(Reader, "1", [.. Enumerable.Range(0, 500).Select(i => $"steady-{i:000}")])],
        });
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var writes = 0;
        var writer = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                var number = Interlocked.Increment(ref writes);
                await WriteAsync(store, Doc("busy", $"text {number}") with { FactSets = [Set(Reader, "1", "busy", "busy", "busy")] });
            }
        }, Ct);
        try
        {
            for (var round = 0; round < 5 || (Volatile.Read(ref writes) < 5 && !writer.IsCompleted); round++)
            {
                var found = await FindAllAsync(store, new FactQuery(All()) { Limit = 37 });
                Assert.Equal(found.Select(fact => fact.Id).Order().Distinct(), found.Select(fact => fact.Id));
                Assert.Equal(
                    Enumerable.Range(0, 500).Select(i => $"steady-{i:000}"),
                    found.Where(fact => fact.DocumentKey == "steady").Select(fact => fact.Fact.Key));
            }
        }
        finally
        {
            await stop.CancelAsync();
            await writer;
        }
    }

    [Fact]
    public async Task A_snapshot_keeps_its_facts()
    {
        if (await OpenFactStoreAsync() is not { } store || !store.Capabilities.IsCallable(StoreFeature.ReadSnapshot))
        {
            return;
        }
        var document = Doc("a", "text");
        await WriteAsync(store, document);
        // Begun before there are tables for facts.
        await using var empty = await store.BeginReadSnapshotAsync(CollectionA, Ct);
        await store.ReplaceFactSetsAsync(CollectionA, [Write(document, Set(Reader, "1", "old"))], Ct);
        Assert.False(await empty.IsCurrentAsync(Ct));

        await using var snapshot = await store.BeginReadSnapshotAsync(CollectionA, Ct);
        await store.ReplaceFactSetsAsync(CollectionA, [Write(document, Set(Reader, "2", "new"))], Ct);
        Assert.False(await snapshot.IsCurrentAsync(Ct));
        if (store.Capabilities.ReadSnapshot == CapabilityLevel.Native)
        {
            Assert.Empty(await KeysAsync(empty.Reader));
            Assert.Equal(["old"], await KeysAsync(snapshot.Reader));
            Assert.Equal("1", Assert.Single(await snapshot.Reader.GetFactSetStatesAsync(CollectionA, SourceA, Ct)).Version);
            Assert.Single((await snapshot.Reader.GetPendingFactsPageAsync(CollectionA, Reader, "2", null, 10, Ct)).Items);
            await Assert.ThrowsAsync<StoreReadOnlyException>(async () => await snapshot.Reader.ReplaceFactSetsAsync(
                CollectionA, [Write(document, Set(Reader, "3"))], Ct));
            await Assert.ThrowsAsync<StoreReadOnlyException>(async () => await snapshot.Reader.DeleteFactSetsAsync(CollectionA, Reader, Ct));
            await Assert.ThrowsAsync<StoreReadOnlyException>(async () => await snapshot.Reader.SetFactLinksAsync(
                CollectionA, [new FactLinkUpdate(1, null)], Ct));
        }
        Assert.Equal(["new"], await KeysAsync(store));
    }

    // ---------------------------------------------------------------- links

    [Fact]
    public async Task A_link_outside_the_scope_is_hidden_and_matches_nothing()
    {
        if (await OpenFactStoreAsync() is not { } store)
        {
            return;
        }
        DocumentFact Relation(string key, FactLink? link) => new("uses", key) { Target = "t", Link = link };
        await WriteAsync(store, Doc("a", "text") with
        {
            FactSets =
            [
                new FactSet(Reader, "1",
                [
                    Relation("own", new FactLink("exact") { Key = "goal" }),
                    Relation("same", new FactLink("exact") { CollectionId = CollectionA, Key = "goal" }),
                    Relation("secret", new FactLink("exact") { CollectionId = CollectionB, Key = "goal" }),
                    Relation("open", null),
                ]),
            ],
        });
        async Task<List<string>> FindAsync(FactQuery query) =>
            [.. (await FindAllAsync(store, query)).Select(fact => $"{fact.Fact.Key}:{fact.Fact.Link?.Key}:{fact.IsLinkHidden}")];
        var query = new FactQuery(All());
        var wide = query with { LinkScope = [CollectionA, CollectionB] };

        Assert.Equal(["own:goal:False", "same:goal:False", "secret::True", "open::False"], await FindAsync(query));
        Assert.Equal(["own:goal:False", "same:goal:False", "secret:goal:False", "open::False"], await FindAsync(wide));
        Assert.Equal(["own:goal:False", "same:goal:False"], await FindAsync(query with { Targets = ["goal"] }));
        Assert.Equal(["own:goal:False", "same:goal:False", "secret:goal:False"], await FindAsync(wide with { Targets = ["goal"] }));
        Assert.Empty(await FindAsync(query with { LinkedCollectionIds = [CollectionB] }));
        Assert.Equal(["secret:goal:False"], await FindAsync(wide with { LinkedCollectionIds = [CollectionB] }));
        // Undecided is not hidden, and hidden is not undecided.
        Assert.Equal(["open::False"], await FindAsync(query with { Unlinked = true }));
    }

    [Fact]
    public async Task Links_are_set_and_removed_by_id()
    {
        if (await OpenFactStoreAsync() is not { } store)
        {
            return;
        }
        DocumentFact[] facts = [new("uses", "a") { Target = "x" }, new("uses", "b") { Target = "y" }, new("thing", "c")];
        await WriteAsync(store,
            Doc("a", "text") with { FactSets = [new FactSet(Reader, "1", facts)] },
            Doc("b", ["text"], CollectionB) with { FactSets = [new FactSet(Reader, "1", [facts[0]])] });
        var ids = (await FindAllAsync(store, new FactQuery(All()))).ToDictionary(fact => fact.Fact.Key, fact => fact.Id);
        var foreign = Assert.Single(await FindAllAsync(store, new FactQuery(new SearchFilter([CollectionB])))).Id;
        var generation = await GenerationAsync(store);
        var link = new FactLink("by-name") { Key = "target" };

        // Counted is what was written: not an id that is gone, a fact of another collection or a declaration. The last update of a fact counts.
        Assert.Equal(2, await store.SetFactLinksAsync(CollectionA,
        [
            new FactLinkUpdate(ids["a"], new FactLink("first")),
            new FactLinkUpdate(ids["b"], new FactLink("external")),
            new FactLinkUpdate(ids["c"], link),
            new FactLinkUpdate(foreign, link),
            new FactLinkUpdate(long.MaxValue, link),
            new FactLinkUpdate(ids["a"], link),
        ], Ct));
        Assert.NotEqual(generation, await GenerationAsync(store));
        Assert.Equal(
            [link, new FactLink("external"), null],
            (await FindAllAsync(store, new FactQuery(All()))).Select(fact => fact.Fact.Link));
        Assert.Null(Assert.Single(await FindAllAsync(store, new FactQuery(new SearchFilter([CollectionB])))).Fact.Link);

        Assert.Equal(1, await store.SetFactLinksAsync(CollectionA, [new FactLinkUpdate(ids["a"], null)], Ct));
        Assert.Equal(["a"], (await FindAllAsync(store, new FactQuery(All()) { Unlinked = true })).Select(fact => fact.Fact.Key));
        generation = await GenerationAsync(store);
        Assert.Equal(0, await store.SetFactLinksAsync(CollectionA, [new FactLinkUpdate(long.MaxValue, link)], Ct));
        Assert.Equal(generation, await GenerationAsync(store));
    }

    // ---------------------------------------------------------------- transfer, arguments

    [Fact]
    public async Task Export_and_import_carry_the_facts()
    {
        if (await OpenFactStoreAsync() is not { } store || !store.Capabilities.IsCallable(StoreFeature.Transfer))
        {
            return;
        }
        var problem = EngineMessage.Create(EngineMessageCodes.FactsTooMany, ("Producer", Linker), ("Limit", 5));
        await WriteAsync(store,
            Doc("a", "text a") with
            {
                FactSets =
                [
                    new FactSet(Reader, "1",
                    [
                        new DocumentFact("uses", "k")
                        {
                            Target = "t", Name = "اسم", Attributes = new Dictionary<string, string> { ["n"] = "v" },
                            Link = new FactLink("exact") { CollectionId = CollectionB, Key = "secret" },
                        },
                        new DocumentFact("thing", "second"),
                    ]),
                    new FactSet(Linker, "2", []) { Problem = problem },
                ],
            },
            Doc("b", "text b"));
        var buffer = new Transfer();
        await store.ExportAsync(CollectionA, buffer, Ct);
        Assert.Null(buffer.Documents.Single(exported => exported.Document.Key == "b").Document.FactSets);

        var copy = await OpenStoreAsync("copy");
        var invalid = buffer.Documents[1] with { Document = Doc("bad") with { FactSets = [new FactSet(Reader, "1", [new DocumentFact("", "")])] } };
        buffer.Documents.Add(invalid);
        var result = await copy.ImportAsync(buffer, Ct);
        Assert.Equal("bad", Assert.Single(result.Rejected).Key);
        Assert.Equal(EngineMessageCodes.FactInvalid, result.Rejected[0].Reason.Code);

        var query = new FactQuery(All()) { LinkScope = [CollectionA, CollectionB] };
        Assert.Equal(
            (await FindAllAsync(store, query)).Select(fact => Describe(fact.Fact)), (await FindAllAsync(copy, query)).Select(fact => Describe(fact.Fact)));
        Assert.Equal(
            await store.GetFactSetStatesAsync(CollectionA, SourceA, Ct), await copy.GetFactSetStatesAsync(CollectionA, SourceA, Ct));
        var again = new Transfer();
        await copy.ExportAsync(CollectionA, again, Ct);
        var stored = again.Documents.Single(exported => exported.Document.Key == "a").Document.FactSets!.Single(set => set.Producer == Linker);
        Assert.Equal(problem.ToString(), stored.Problem!.ToString());
        Assert.Equal(problem.Args.OrderBy(pair => pair.Key), stored.Problem.Args.OrderBy(pair => pair.Key));
    }

    [Fact]
    public async Task Wrong_arguments_are_refused()
    {
        if (await OpenFactStoreAsync() is not { } store)
        {
            return;
        }
        var query = new FactQuery(All());
        FactQuery[] wrong =
        [
            new(new SearchFilter([])),
            query with { Limit = 0 },
            query with { Limit = IndexStoreBase.MaxListLimit + 1 },
            query with { MinCertainty = -1 },
            query with { MinCertainty = 101 },
            query with { Name = "" },
            query with { Parent = "nul\0" },
            query with { Kinds = [""] },
            query with { Producers = ["Not A Producer"] },
            query with { Keys = [.. Enumerable.Range(0, 1_001).Select(i => $"k{i}")] },
            query with { Targets = [new string('t', FactRules.MaxKeyLength + 1)] },
            query with { NameMatch = (FactNameMatch)9 },
            query with { Shape = (FactShape)9 },
        ];
        foreach (var item in wrong)
        {
            await Assert.ThrowsAnyAsync<ArgumentException>(async () => await store.FindFactsAsync(item, Ct));
        }
        await Assert.ThrowsAnyAsync<ArgumentException>(async () => await store.DeleteFactSetsAsync(CollectionA, "Not A Producer", Ct));
        await Assert.ThrowsAnyAsync<ArgumentException>(async () => await store.GetPendingFactsPageAsync(CollectionA, Reader, "", null, 1, Ct));
        await Assert.ThrowsAnyAsync<ArgumentException>(async () => await store.GetPendingFactsPageAsync(CollectionA, Reader, "1", null, 0, Ct));
        await Assert.ThrowsAnyAsync<ArgumentException>(async () => await store.SetFactLinksAsync(
            CollectionA, [new FactLinkUpdate(1, new FactLink(""))], Ct));

        await WriteAsync(store, Doc("a", "text") with { FactSets = [Set(Reader, "1", "k")] });
        // An empty list of alternatives matches nothing; it is not "no condition".
        Assert.Empty(await FindAllAsync(store, query with { Keys = [] }));
        Assert.Empty(await FindAllAsync(store, query with { Kinds = [] }));
        Assert.Empty(await FindAllAsync(store, query with { Producers = [] }));
        Assert.Empty(await FindAllAsync(store, query with { Targets = [] }));
    }

    // ---------------------------------------------------------------- helpers

    private async Task<IndexStoreBase?> OpenFactStoreAsync()
    {
        var store = await OpenStoreAsync();
        return store.Capabilities.IsCallable(StoreFeature.Facts) ? store : null;
    }

    private static SearchFilter All() => new([CollectionA]);

    private static FactSet Set(string producer, string version, params string[] keys) =>
        new(producer, version, [.. keys.Select(key => new DocumentFact("thing", key))]);

    private static FactSetWrite Write(IndexDocument document, FactSet set) => new(document.SourceId, document.Key, document.ContentHash, set);

    private static async Task<long> GenerationAsync(IndexStoreBase store) =>
        store.Capabilities.IsCallable(StoreFeature.Generation) ? await store.GetGenerationAsync(CollectionA, Ct) : -1;

    private static async Task<List<StoredFact>> FindAllAsync(IndexStoreBase store, FactQuery query)
    {
        var all = new List<StoredFact>();
        long? cursor = null;
        do
        {
            var page = await store.FindFactsAsync(query with { AfterId = cursor }, Ct);
            Assert.True(page.Items.Count <= query.Limit, "The page is larger than its limit.");
            all.AddRange(page.Items);
            cursor = page.NextCursor;
        }
        while (cursor is not null);
        return all;
    }

    private static async Task<List<string>> KeysAsync(IndexStoreBase store, SearchFilter? filter = null) =>
        [.. (await FindAllAsync(store, new FactQuery(filter ?? All()))).Select(fact => fact.Fact.Key).Order(StringComparer.Ordinal)];

    /// <summary>Everything a fact holds, as text: records compare a dictionary by reference.</summary>
    private static string Describe(DocumentFact fact) => string.Join('|',
        fact.Kind, fact.Key, fact.Target ?? "-", fact.Name ?? "-", fact.Parent ?? "-", fact.Certainty, fact.Lines?.ToString() ?? "-",
        fact.Page?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "-",
        fact.PassageOrdinal?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "-",
        fact.Link is { } link ? $"{link.State}>{link.CollectionId ?? "-"}>{link.Key ?? "-"}" : "-",
        string.Join(',', (fact.Attributes ?? new Dictionary<string, string>())
            .OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => $"{pair.Key}={pair.Value}")));

    private static string Describe(StoredFact fact) =>
        $"{fact.Id}|{fact.CollectionId}|{fact.SourceId}|{fact.DocumentKey}|{fact.Producer}|{fact.IsLinkHidden}|{Describe(fact.Fact)}";

    /// <summary>The fact as the query has to return it, or null when it does not match. The plain reading of <see cref="FactQuery"/>.</summary>
    private static StoredFact? Expect(StoredFact stored, StoredDocument document, FactQuery query)
    {
        var fact = stored.Fact;
        var scope = query.LinkScope ?? query.Filter.CollectionIds;
        var isHidden = fact.Link?.CollectionId is { } collection && !scope.Contains(collection);
        var link = isHidden ? null : fact.Link;
        static bool In<T>(IReadOnlyList<T>? values, T value) => values?.Contains(value) ?? true;
        var name = fact.Name?.ToLowerInvariant();
        var asked = query.Name?.ToLowerInvariant();
        var matches = query.Filter.CollectionIds.Contains(stored.CollectionId)
            && In(query.Filter.SourceIds, stored.SourceId)
            && (query.Filter.KeyPrefix is null || DocumentKey.MatchesPrefix(stored.DocumentKey, query.Filter.KeyPrefix, query.Filter.KeyPrefixRecursive))
            && In(query.Filter.Kinds, document.Kind)
            && (query.Filter.Languages is null || (document.Language is { } language && query.Filter.Languages.Contains(language)))
            && In(query.Kinds, fact.Kind)
            && In(query.Producers, stored.Producer)
            && (query.Shape == FactShape.All || (query.Shape == FactShape.Relations) == (fact.Target is not null))
            && In(query.Keys, fact.Key)
            && (query.Targets is null || (fact.Target is { } target && query.Targets.Contains(target))
                || (link?.Key is { } linkKey && query.Targets.Contains(linkKey)))
            && (query.Parent is null || fact.Parent == query.Parent)
            && (asked is null || (name is not null && query.NameMatch switch
            {
                FactNameMatch.Contains => name.Contains(asked, StringComparison.Ordinal),
                FactNameMatch.Prefix => name.StartsWith(asked, StringComparison.Ordinal),
                _ => name == asked,
            }))
            && (query.Document is not { } d || (d.CollectionId, d.SourceId, d.Key) == (stored.CollectionId, stored.SourceId, stored.DocumentKey))
            && fact.Certainty >= query.MinCertainty
            && (!query.Unlinked || (fact.Target is not null && fact.Link is null))
            && (query.LinkedCollectionIds is null || (link is not null && (link.Key ?? link.CollectionId) is not null
                && query.LinkedCollectionIds.Contains(link.CollectionId ?? stored.CollectionId)));
        return !matches ? null : stored with { Fact = fact with { Link = link }, IsLinkHidden = isHidden };
    }

    private static async Task WriteRandomFactsAsync(IndexStoreBase store)
    {
        var random = new Random(20261223);
        T Pick<T>(params T[] values) => values[random.Next(values.Length)];
        DocumentFact Create()
        {
            var target = Pick(null, "thing-1", "thing-2", "شيء-2", "linked-1");
            return new DocumentFact(Pick("uses", "made-by", "thing"), Pick("thing-1", "Thing-1", "thing-2", "شيء-2", "thing-3"))
            {
                Target = target,
                Name = Pick(null, "Saffron 100% رز", "saffron_1 A", "SAFFRON-1 b", "Saffron", "رز", "ÄPFEL"),
                Parent = Pick(null, "group-1", "Group-1", "group-2"),
                Certainty = Pick(0, 59, 60, 61, 100),
                Lines = Pick<LineRange?>(null, new LineRange(2, 5)),
                Link = target is null ? null : Pick(
                    null,
                    new FactLink("external"),
                    new FactLink("exact") { Key = "linked-1" },
                    new FactLink("exact") { CollectionId = CollectionA, Key = "linked-2" },
                    new FactLink("exact") { CollectionId = CollectionB, Key = "linked-1" },
                    new FactLink("exact") { CollectionId = "elsewhere", Key = "thing-2" },
                    new FactLink("ambiguous") { CollectionId = CollectionB }),
            };
        }
        await WriteAsync(store, [.. Enumerable.Range(0, 24).Select(i =>
            Doc($"d{i}", [$"text {i}"], i % 2 == 0 ? CollectionA : CollectionB, i % 3 == 0 ? SourceA : SourceB,
                Pick(DocumentKind.Text, DocumentKind.Markdown), language: Pick(null, "ar", "en")) with
            {
                FactSets =
                [
                    new FactSet(Reader, "1", [.. Enumerable.Range(0, 12).Select(_ => Create())]),
                    new FactSet(Linker, "1", [.. Enumerable.Range(0, 8).Select(_ => Create())]),
                ],
            })]);
    }

    /// <summary>Facts that cancel the write while it reads them for the second or a later time.</summary>
    private sealed class CancellingFacts(int count, int cancelAt, CancellationTokenSource cancellation) : IReadOnlyList<DocumentFact>
    {
        private int _passes;

        public int Count => count;

        public DocumentFact this[int index] => new("thing", $"new-{index}");

        public IEnumerator<DocumentFact> GetEnumerator()
        {
            // The rules of the facts and the reserved prefix are checked first, each in a pass of its own.
            var isWrite = Interlocked.Increment(ref _passes) > 2;
            for (var i = 0; i < count; i++)
            {
                if (isWrite && i == cancelAt)
                {
                    cancellation.Cancel();
                }
                yield return this[i];
            }
        }

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private sealed class Transfer : IStoreExportWriter, IStoreImportReader
    {
        public List<ExportedDocument> Documents { get; } = [];

        public ValueTask WriteAsync(ExportedDocument document, CancellationToken cancellationToken)
        {
            Documents.Add(document);
            return ValueTask.CompletedTask;
        }

        public async IAsyncEnumerable<ExportedDocument> ReadAsync([EnumeratorCancellation] CancellationToken cancellationToken)
        {
            foreach (var document in Documents)
            {
                await Task.Yield();
                yield return document;
            }
        }
    }
}
