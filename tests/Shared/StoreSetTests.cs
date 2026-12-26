// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Events;
using ContextIndex.Engine.Searching;
using ContextIndex.Engine.Storage;
using ContextIndex.Engine.Stores;
using ContextIndex.Engine.Vectors;

namespace ContextIndex.Engine.Testing;

/// <summary>Search over several stores, on stores with native and with in-memory vector search.</summary>
public abstract class StoreSetTests<TFactory> : StoreTestBase<TFactory>
    where TFactory : IStoreFactory, new()
{
    /// <summary>The store a registration creates; a test class of a store that ranks itself passes <paramref name="options"/> on.</summary>
    protected virtual IndexStoreBase CreateFor(string storage, InMemoryVectorIndexOptions options) => Factory.Create(storage);

    /// <summary>Whether a vector search loads the vectors into this process; false for a store whose server ranks them.</summary>
    protected virtual bool RanksVectorsInMemory => true;

    private static QueryEmbedder Embedder(Action? called = null, string model = Model) => new(model, (_, _) =>
    {
        called?.Invoke();
        return ValueTask.FromResult<ReadOnlyMemory<float>>(new float[] { 1, 0 });
    });

    private static StoreSetOptions Options(Action? embedded = null) => new()
    {
        EmbedderFor = (_, _) => Embedder(embedded),
        IdleTimeout = Timeout.InfiniteTimeSpan,
        OpenWaitTimeout = TimeSpan.FromMinutes(1),
    };

    private StoreRegistration Registration(string storeId, Func<IndexStoreBase, IndexStoreBase>? decorate = null) =>
        new(storeId, options => decorate is null ? CreateFor(storeId, options) : decorate(CreateFor(storeId, options)));

    private static async Task FillAsync(IndexStoreBase store, params (string Key, string Text, double Cosine)[] documents)
    {
        foreach (var (key, text, cosine) in documents)
        {
            await WriteAsync(store, Doc(key, text));
            var pending = Assert.Single((await store.GetPendingEmbeddingsPageAsync(CollectionA, Model, null, 10, Ct)).Items);
            float[] vector = [(float)cosine, (float)Math.Sqrt(1 - cosine * cosine)];
            await store.StoreEmbeddingsAsync(CollectionA, Model, [new ChunkEmbedding(pending.ChunkId, vector)], Ct);
        }
    }

    private async Task FillAsync(string storage, params (string Key, string Text, double Cosine)[] documents)
    {
        await using var store = Factory.Create(storage);
        await EngineStoreOpener.OpenAsync(store, cancellationToken: Ct);
        await FillAsync(store, documents);
    }

    private static string[] Found(StoreSetSearchResult result) =>
        [.. result.Hits.Select(hit => hit.StoreId + "/" + hit.Hit.Citation.Passage.DocumentKey)];

    [Fact]
    public async Task Semantic_results_of_several_stores_are_the_results_of_one_store_with_the_same_documents()
    {
        var random = new Random(7);
        var all = Enumerable.Range(0, 90).Select(i => (Key: $"d{i}", Text: $"text {i}", Cosine: random.NextDouble())).ToArray();
        await FillAsync("one", all);
        await FillAsync("a", [.. all.Where((_, i) => i % 3 == 0)]);
        await FillAsync("b", [.. all.Where((_, i) => i % 3 == 1)]);
        await FillAsync("c", [.. all.Where((_, i) => i % 3 == 2)]);
        await using var set = new StoreSet(Options());
        foreach (var id in new[] { "one", "c", "a", "b" })
        {
            set.Register(Registration(id));
        }
        var query = new SearchQuery("question", [CollectionA], SearchMode.Semantic) { Limit = 25, Offset = 5 };

        var one = await set.SearchAsync(query, [new StoreTarget("one")], Ct);
        var several = await set.SearchAsync(query, [new StoreTarget("b"), new StoreTarget("a"), new StoreTarget("c")], Ct);

        Assert.Equal(all.OrderByDescending(d => d.Cosine).Skip(5).Take(25).Select(d => d.Key), several.Hits.Select(h => h.Hit.Citation.Passage.DocumentKey));
        Assert.Equal(one.Hits.Select(h => h.Hit.Citation), several.Hits.Select(h => h.Hit.Citation));
        Assert.Equal(one.Hits.Select(h => h.Hit.Score), several.Hits.Select(h => h.Hit.Score));
        Assert.True(several.HasMore);
        Assert.Empty(several.Failures);
        Assert.Equal(SearchMode.Semantic, several.ModeUsed);
    }

    [Fact]
    public async Task Keyword_results_are_merged_by_rank_and_do_not_depend_on_the_order_of_the_targets()
    {
        await FillAsync("a", ("best", "alpha alpha alpha", 0), ("second", "alpha beta gamma delta epsilon", 0));
        await FillAsync("b", ("only", "some longer text with alpha in it", 0));
        await using var set = new StoreSet(Options());
        set.Register(Registration("b"));
        set.Register(Registration("a"));
        var query = new SearchQuery("alpha", [CollectionA], SearchMode.Keyword);

        Assert.Equal(["a/best", "b/only", "a/second"], Found(await set.SearchAsync(query, cancellationToken: Ct)));
        Assert.Equal(
            ["a/best", "b/only", "a/second"], Found(await set.SearchAsync(query, [new StoreTarget("b"), new StoreTarget("a")], Ct)));
    }

    [Fact]
    public async Task The_options_for_common_words_and_beginnings_apply_to_every_store()
    {
        await FillAsync("a", ("rare", "kelvano", 0), ("common", "the", 0));
        await FillAsync("b", ("both", "the kelvano", 0), ("other", "the text", 0));
        async Task<string[]> FindAsync(StoreSetOptions options)
        {
            await using var set = new StoreSet(options);
            set.Register(Registration("a"));
            set.Register(Registration("b"));
            var result = await set.SearchAsync(new SearchQuery("the kelvano", [CollectionA], SearchMode.Keyword), cancellationToken: Ct);
            Assert.Empty(result.Failures);
            return [.. Found(result).Order(StringComparer.Ordinal)];
        }
        var options = Options() with { IsCommonTerm = static term => term == "the" };

        Assert.Equal((string[])["a/rare", "b/both"], await FindAsync(options));
        Assert.Equal((string[])["a/common", "a/rare", "b/both", "b/other"], await FindAsync(options with { LeaveOutCommonTerms = false }));
        Assert.Equal((string[])["a/rare", "b/both"], await FindAsync(options with { KeywordTerms = static _ => ["the"], KeywordPrefixTerms = static _ => ["kelvano"] }));
    }

    [Fact]
    public async Task Hybrid_results_fuse_both_rankings_and_pages_have_no_gaps_or_repetition()
    {
        await FillAsync("a", ("both", "alpha", 0.9), ("words", "alpha beta", 0.1));
        await FillAsync("b", ("meaning", "gamma", 0.8), ("nothing", "delta", 0.05));
        var embedded = 0;
        await using var set = new StoreSet(Options(() => Interlocked.Increment(ref embedded)));
        set.Register(Registration("a"));
        set.Register(Registration("b"));
        var query = new SearchQuery("alpha", [CollectionA]) { Limit = 10 };

        var all = await set.SearchAsync(query, cancellationToken: Ct);
        Assert.Equal(1, embedded);
        Assert.Equal("a/both", Found(all)[0]);
        Assert.Equal(1, all.Hits[0].Hit.Score);
        Assert.Equal(SearchMode.Hybrid, all.Hits[0].Hit.MatchedBy);
        Assert.Equal(4, all.Hits.Count);

        var paged = new List<string>();
        StoreSetSearchResult page;
        do
        {
            page = await set.SearchAsync(query with { Limit = 1, Offset = paged.Count }, cancellationToken: Ct);
            paged.AddRange(Found(page));
        }
        while (page.HasMore);
        Assert.Equal(Found(all), paged);
    }

    [Fact]
    public async Task Equal_document_and_chunk_ids_of_two_stores_stay_two_hits_and_targets_choose_collections()
    {
        await FillAsync("a", ("same", "alpha", 0.5));
        await FillAsync("b", ("same", "alpha", 0.5));
        await using (var store = Factory.Create("b"))
        {
            await store.OpenAsync(cancellationToken: Ct);
            await WriteAsync(store, Doc("other", ["alpha"], CollectionB));
        }
        await using var set = new StoreSet(Options());
        set.Register(Registration("a"));
        set.Register(Registration("b"));
        var query = new SearchQuery("alpha", [CollectionA], SearchMode.Keyword);

        Assert.Equal(["a/same", "b/same"], Found(await set.SearchAsync(query, cancellationToken: Ct)));
        Assert.Equal(["b/same"], Found(await set.SearchAsync(query, [new StoreTarget("b")], Ct)));
        Assert.Equal(
            ["a/same", "b/other"],
            Found(await set.SearchAsync(query, [new StoreTarget("a"), new StoreTarget("b") { CollectionIds = [CollectionB] }], Ct)));
    }

    [Fact]
    public async Task Ties_are_ordered_before_the_limit_cuts_however_the_stores_are_given()
    {
        // Two stores hold equal passages; one near-tied passage is in the store that comes last.
        await FillAsync("a", ("first", "text one", 0.5), ("second", "text two", 0.5));
        await FillAsync("b", ("first", "text one", 0.5), ("near", "text three", 0.501));
        var query = new SearchQuery("question", [CollectionA], SearchMode.Semantic) { Limit = 2 };
        foreach (var order in new[] { new[] { "a", "b" }, ["b", "a"] })
        {
            await using var set = new StoreSet(Options());
            foreach (var id in order)
            {
                set.Register(Registration(id));
            }
            var targets = order.Select(id => new StoreTarget(id)).ToArray();

            var page = await set.SearchAsync(query, targets, Ct);
            var next = await set.SearchAsync(query with { Offset = 2 }, targets, Ct);

            Assert.Equal(["b/near", "a/first"], Found(page));
            Assert.True(page.HasMore);
            Assert.Equal(["a/second", "b/first"], Found(next));
            Assert.Equal([Model], page.VectorModels);
        }
    }

    [Fact]
    public async Task Vector_hits_of_different_models_are_fused_by_rank_and_the_result_names_the_models()
    {
        const string other = "other-model";
        await FillAsync("a", ("high", "text one", 0.9), ("low", "text two", 0.8));
        await using (var store = Factory.Create("b"))
        {
            await EngineStoreOpener.OpenAsync(store, cancellationToken: Ct);
            foreach (var (key, cosine) in new[] { ("high", 0.2), ("low", 0.1) })
            {
                await WriteAsync(store, Doc(key, "text " + key));
                var pending = Assert.Single((await store.GetPendingEmbeddingsPageAsync(CollectionA, other, null, 10, Ct)).Items);
                float[] vector = [(float)cosine, (float)Math.Sqrt(1 - cosine * cosine)];
                await store.StoreEmbeddingsAsync(CollectionA, other, [new ChunkEmbedding(pending.ChunkId, vector)], Ct);
            }
        }
        await using var set = new StoreSet(Options() with { EmbedderFor = (id, _) => Embedder(model: id == "a" ? Model : other) });
        set.Register(Registration("a"));
        set.Register(Registration("b"));
        var query = new SearchQuery("question", [CollectionA], SearchMode.Semantic);

        var result = await set.SearchAsync(query, cancellationToken: Ct);

        // By score both hits of "a" would come first; the scores of two models say nothing about each other.
        Assert.Equal(["a/high", "b/high", "a/low", "b/low"], Found(result));
        Assert.Equal([other, Model], result.VectorModels);
        Assert.Empty((await set.SearchAsync(query with { Mode = SearchMode.Keyword }, cancellationToken: Ct)).VectorModels);
    }

    [Fact]
    public async Task A_store_that_fails_is_reported_without_its_exception_text_and_the_others_answer()
    {
        await FillAsync("good", ("d1", "alpha", 0.5), ("d2", "alpha", 0.4));
        await FillAsync("late", ("d3", "alpha", 0.9));
        await FillAsync("search", ("d4", "alpha", 0.9));
        await using var set = new StoreSet(Options());
        set.Register(Registration("good"));
        set.Register(Registration("late", inner => new FailingStore(inner, failRead: true)));
        set.Register(Registration("search", inner => new FailingStore(inner, failSearch: true)));
        set.Register(Registration("missing") with { Mode = StoreOpenMode.ReadOnly });
        set.Register(new StoreRegistration("broken", _ => throw new IOException("secret path")));

        var result = await set.SearchAsync(
            new SearchQuery("alpha", [CollectionA], SearchMode.Keyword) { Limit = 2 },
            [.. new[] { "good", "late", "search", "missing", "broken", "unknown" }.Select(id => new StoreTarget(id))],
            Ct);

        Assert.Equal(["good/d1", "good/d2"], Found(result));
        Assert.Equal(
            [
                ("broken", EngineMessageCodes.StoreFailed),
                ("late", EngineMessageCodes.StoreFailed),
                ("missing", EngineMessageCodes.StoreSchemaMissing),
                ("search", EngineMessageCodes.StoreFailed),
                ("unknown", EngineMessageCodes.StoreNotRegistered),
            ],
            result.Failures.Select(failure => (failure.StoreId, failure.Reason.Code)));
        Assert.All(result.Failures, failure => Assert.DoesNotContain("secret", failure.Reason.ToString(), StringComparison.Ordinal));
        Assert.False(set.Stores.Single(store => store.StoreId == "broken").IsOpen);

        await Assert.ThrowsAsync<IOException>(async () => await set.OpenAsync("broken", Ct));
    }

    [Fact]
    public async Task A_failing_embedder_gives_one_warning_and_collections_without_a_model_are_counted()
    {
        await FillAsync("a", ("d1", "alpha", 0.5));
        await FillAsync("b", ("d2", "alpha", 0.5));
        await FillAsync("c", ("d3", "alpha", 0.5));
        await using var set = new StoreSet(Options() with
        {
            EmbedderFor = (store, _) => store == "c" ? null : new QueryEmbedder(Model, (_, _) => throw new IOException("secret path")),
        });
        foreach (var id in new[] { "a", "b", "c" })
        {
            set.Register(Registration(id));
        }
        var result = await set.SearchAsync(new SearchQuery("alpha", [CollectionA]), cancellationToken: Ct);
        Assert.Equal(3, result.Hits.Count);
        Assert.Equal(SearchMode.Keyword, result.ModeUsed);
        Assert.Equal(
            [EngineMessageCodes.SemanticSearchUnavailable, EngineMessageCodes.SemanticSearchFailed], result.Warnings.Select(w => w.Code));
        Assert.Equal("1", result.Warnings[0].Args["Count"]);
        Assert.DoesNotContain("secret", result.Warnings[1].ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task One_search_reports_one_measurement_whatever_the_number_of_stores()
    {
        await FillAsync("a", ("d1", "alpha", 0.5));
        await FillAsync("b", ("d2", "alpha", 0.5));
        var events = new RecordingEventSink();
        await using var set = new StoreSet(Options() with { Events = events });
        set.Register(Registration("a"));
        set.Register(Registration("b"));
        await set.SearchAsync(new SearchQuery("alpha", [CollectionA]), cancellationToken: Ct);
        var measured = Assert.Single(events.OfType<StageMeasured>());
        Assert.Equal((EngineStage.Search, 2L, MeasuredUnit.Results), (measured.Stage, measured.Count, measured.Unit));
    }

    [Fact]
    public async Task Fifty_stores_answer_one_search_with_few_open_stores()
    {
        var created = 0;
        await using var set = new StoreSet(Options() with { MaxOpenStores = 3 });
        for (var i = 0; i < 50; i++)
        {
            await FillAsync($"s{i:00}", ($"d{i}", "alpha", i / 100.0));
            set.Register(Registration($"s{i:00}", store =>
            {
                Interlocked.Increment(ref created);
                return store;
            }));
        }
        var most = 0;
        var searches = Task.WhenAll(Enumerable.Range(0, 3).Select(_ => Task.Run(async () =>
            await set.SearchAsync(new SearchQuery("alpha", [CollectionA], SearchMode.Semantic) { Limit = 5 }, cancellationToken: Ct), Ct)));
        while (!searches.IsCompleted)
        {
            most = Math.Max(most, set.Stores.Count(store => store.IsOpen));
            await Task.Delay(1, Ct);
        }
        foreach (var result in await searches)
        {
            Assert.Empty(result.Failures);
            Assert.Equal(["s49/d49", "s48/d48", "s47/d47", "s46/d46", "s45/d45"], Found(result));
        }
        Assert.InRange(most, 0, 3);
        Assert.InRange(created, 50, int.MaxValue);
    }

    [Fact]
    public async Task The_least_recently_used_store_is_closed_for_another_one_but_never_one_in_use()
    {
        await using var set = new StoreSet(Options() with { MaxOpenStores = 2, OpenWaitTimeout = TimeSpan.FromMilliseconds(50) });
        foreach (var id in new[] { "a", "b", "c" })
        {
            set.Register(Registration(id));
        }
        string[] Open() => [.. set.Stores.Where(store => store.IsOpen).Select(store => store.StoreId)];

        (await set.OpenAsync("a", Ct)).Dispose();
        (await set.OpenAsync("b", Ct)).Dispose();
        (await set.OpenAsync("a", Ct)).Dispose();
        (await set.OpenAsync("c", Ct)).Dispose();
        Assert.Equal(["a", "c"], Open());

        using var a = await set.OpenAsync("a", Ct);
        (await set.OpenAsync("b", Ct)).Dispose();
        Assert.Equal(["a", "b"], Open());
        using (var b = await set.OpenAsync("b", Ct))
        {
            var error = await Assert.ThrowsAsync<StoreUnavailableException>(async () => await set.OpenAsync("c", Ct));
            Assert.Equal(EngineMessageCodes.StoreSetBusy, error.ErrorCode);
            Assert.True(a.Store.IsOpen && b.Store.IsOpen);
        }
        (await set.OpenAsync("c", Ct)).Dispose();
        Assert.Equal(["a", "c"], Open());
    }

    [Fact]
    public async Task Idle_stores_close_and_open_again_but_not_while_a_lease_or_snapshot_is_held()
    {
        await FillAsync("a", ("d1", "alpha", 0.5));
        var time = new SetTime();
        await using var set = new StoreSet(Options() with { IdleTimeout = TimeSpan.FromMinutes(5), TimeProvider = time });
        set.Register(Registration("a"));
        var query = new SearchQuery("alpha", [CollectionA]);
        bool IsOpen() => set.Stores.Single().IsOpen;

        Assert.Single((await set.SearchAsync(query, cancellationToken: Ct)).Hits);
        time.Advance(TimeSpan.FromMinutes(4));
        Assert.Equal(0, await set.CloseIdleAsync());
        Assert.True(IsOpen());
        time.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(1, await set.CloseIdleAsync());
        Assert.False(IsOpen());
        Assert.Single((await set.SearchAsync(query, cancellationToken: Ct)).Hits);

        await using (var snapshot = await set.BeginReadSnapshotAsync("a", CollectionA, Ct))
        {
            time.Advance(TimeSpan.FromHours(1));
            Assert.Equal(0, await set.CloseIdleAsync());
            Assert.NotNull(await snapshot.Reader.FindDocumentAsync(CollectionA, SourceA, "d1", Ct));
            Assert.True(await snapshot.IsCurrentAsync(Ct));
        }
        using (await set.OpenAsync("a", Ct))
        {
            time.Advance(TimeSpan.FromHours(1));
            Assert.Equal(0, await set.CloseIdleAsync());
        }
        // The idle time starts when the last use ends.
        Assert.Equal(0, await set.CloseIdleAsync());
        time.Advance(TimeSpan.FromHours(1));
        Assert.Equal(1, await set.CloseIdleAsync());
    }

    [Fact]
    public async Task Close_waits_for_the_last_lease_and_new_leases_wait_for_the_close()
    {
        await using var set = new StoreSet(Options());
        set.Register(Registration("a"));
        Assert.False(await set.CloseAsync("a", Ct));
        Assert.False(await set.CloseAsync("unknown", Ct));
        var lease = await set.OpenAsync("a", Ct);
        var close = set.CloseAsync("a", Ct).AsTask();
        var next = set.OpenAsync("a", Ct).AsTask();
        await Task.Delay(50, Ct);
        Assert.False(close.IsCompleted || next.IsCompleted);
        Assert.True(lease.Store.IsOpen);
        lease.Dispose();
        lease.Dispose();
        Assert.True(await close);
        using (var reopened = await next)
        {
            Assert.NotSame(lease.Store, reopened.Store);
        }

        using (await set.OpenAsync("a", Ct))
        {
            using var cancellation = new CancellationTokenSource();
            var cancelled = set.UnregisterAsync("a", cancellation.Token).AsTask();
            await cancellation.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled);
            using var stillUsable = await set.OpenAsync("a", Ct);
        }
        Assert.True(await set.UnregisterAsync("a", Ct));
        Assert.Empty(set.Stores);
        var error = await Assert.ThrowsAsync<StoreUnavailableException>(async () => await set.OpenAsync("a", Ct));
        Assert.Equal(EngineMessageCodes.StoreNotRegistered, error.ErrorCode);
    }

    [Fact]
    public async Task Two_writable_stores_with_the_same_id_are_refused_until_the_copy_gets_a_new_one()
    {
        await FillAsync("a", ("d1", "alpha", 0.5));
        await using var set = new StoreSet(Options());
        set.Register(Registration("original"));
        set.Register(new StoreRegistration("a", options => CreateFor("a", options)));
        set.Register(new StoreRegistration("a-again", options => CreateFor("a", options)));
        set.Register(new StoreRegistration("a-read-only", options => CreateFor("a", options)) { Mode = StoreOpenMode.ReadOnly });
        (await set.OpenAsync("original", Ct)).Dispose();
        (await set.OpenAsync("a", Ct)).Dispose();
        await set.CloseAsync("a", Ct);
        (await set.OpenAsync("a", Ct)).Dispose();

        var error = await Assert.ThrowsAsync<StoreUnavailableException>(async () => await set.OpenAsync("a-again", Ct));
        Assert.Equal(EngineMessageCodes.StoreIdInUse, error.ErrorCode);
        (await set.OpenAsync("a-read-only", Ct)).Dispose();

        await using (var copy = Factory.Create("a"))
        {
            await copy.OpenAsync(cancellationToken: Ct);
            await copy.RenewInstanceIdAsync(Ct);
        }
        (await set.OpenAsync("a-again", Ct)).Dispose();
        var ids = set.Stores.ToDictionary(store => store.StoreId, store => store.InstanceId);
        Assert.NotEqual(ids["a"], ids["a-again"]);
    }

    [Fact]
    public async Task Opening_a_store_of_another_format_reports_it_and_it_still_answers()
    {
        await using (var old = Factory.Create("old"))
        {
            await EngineStoreOpener.OpenAsync(old, new EngineStoreOpenOptions { EngineFormat = "older-format" }, cancellationToken: Ct);
            await FillAsync(old, ("d1", "alpha", 0.5));
        }
        var events = new RecordingEventSink();
        await using var set = new StoreSet(Options() with { Events = events });
        set.Register(Registration("old"));
        var result = await set.SearchAsync(new SearchQuery("alpha", [CollectionA]), cancellationToken: Ct);
        Assert.Single(result.Hits);
        var state = Assert.Single(set.Stores);
        Assert.True(state.RebuildRequired);
        Assert.NotNull(state.InstanceId);
        Assert.Equal(state.InstanceId, Assert.Single(events.OfType<RebuildRequired>()).InstanceId);
    }

    [Fact]
    public async Task Cancellation_and_dispose_stop_a_search_instead_of_giving_an_incomplete_answer()
    {
        await FillAsync("a", ("d1", "alpha", 0.5));
        using var cancellation = new CancellationTokenSource();
        var set = new StoreSet(Options(cancellation.Cancel));
        set.Register(Registration("a"));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await set.SearchAsync(new SearchQuery("alpha", [CollectionA]), cancellationToken: cancellation.Token));

        var lease = await set.OpenAsync("a", Ct);
        var dispose = set.DisposeAsync().AsTask();
        await Assert.ThrowsAsync<ObjectDisposedException>(async () => await set.OpenAsync("a", Ct));
        await Assert.ThrowsAsync<ObjectDisposedException>(async () =>
            await set.SearchAsync(new SearchQuery("alpha", [CollectionA]), cancellationToken: Ct));
        Assert.False(dispose.IsCompleted);
        Assert.NotNull(await lease.Store.FindDocumentAsync(CollectionA, SourceA, "d1", Ct));
        lease.Dispose();
        await dispose;
        await set.DisposeAsync();
    }

    [Fact]
    public async Task The_loaded_vectors_of_all_stores_stay_within_the_budget()
    {
        for (var i = 0; i < 6; i++)
        {
            await FillAsync($"s{i}", [.. Enumerable.Range(0, 20).Select(d => ($"d{d}", $"text {d}", d / 40.0))]);
        }
        long one;
        await using (var measure = new StoreSet(Options()))
        {
            measure.Register(Registration("s0"));
            await measure.SearchAsync(new SearchQuery("x", [CollectionA], SearchMode.Semantic), cancellationToken: Ct);
            one = measure.VectorMemory.LoadedBytes;
            if (!RanksVectorsInMemory)
            {
                Assert.Equal(0, one);
                return;
            }
            Assert.True(one > 0);
            Assert.Equal(1, measure.VectorMemory.UnloadAll());
            Assert.Equal(0, measure.VectorMemory.LoadedBytes);
        }
        await using var set = new StoreSet(Options() with { MaxVectorBytes = one * 5 / 2 });
        for (var i = 0; i < 6; i++)
        {
            set.Register(Registration($"s{i}"));
        }
        for (var round = 0; round < 3; round++)
        {
            var result = await set.SearchAsync(new SearchQuery("x", [CollectionA], SearchMode.Semantic), cancellationToken: Ct);
            Assert.Empty(result.Failures);
            Assert.Equal(20, result.Hits.Count);
            Assert.Equal(one * 2, set.VectorMemory.LoadedBytes);
        }
        // Closing a store releases its vectors.
        for (var i = 0; i < 6; i++)
        {
            await set.CloseAsync($"s{i}", Ct);
        }
        Assert.Equal(0, set.VectorMemory.LoadedBytes);
    }

    [Fact]
    public async Task Invalid_registrations_and_searches_are_rejected()
    {
        await using var set = new StoreSet(Options());
        set.Register(Registration("a"));
        Assert.Throws<ArgumentException>(() => set.Register(Registration("a")));
        Assert.Throws<ArgumentException>(() => set.Register(Registration("")));
        Assert.Throws<ArgumentOutOfRangeException>(() => new StoreSet(new StoreSetOptions { MaxOpenStores = 0 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new StoreSet(new StoreSetOptions { IdleTimeout = TimeSpan.Zero }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new StoreSet(new StoreSetOptions { MaxVectorBytes = 0 }));
        var query = new SearchQuery("alpha", [CollectionA]);
        foreach (StoreTarget[] targets in (StoreTarget[][])
        [
            [new StoreTarget("a"), new StoreTarget("a")],
            [new StoreTarget("a") { CollectionIds = [] }],
            [new StoreTarget("a") { CollectionIds = [""] }],
            [new StoreTarget("")],
        ])
        {
            await Assert.ThrowsAnyAsync<ArgumentException>(async () => await set.SearchAsync(query, targets, Ct));
        }
        await Assert.ThrowsAnyAsync<ArgumentException>(async () => await set.SearchAsync(query with { Text = " " }, cancellationToken: Ct));
        Assert.Empty((await set.SearchAsync(query, [], Ct)).Hits);
    }

    /// <summary>Fails at the keyword search, or later when the passages are read.</summary>
    private sealed class FailingStore(IndexStoreBase inner, bool failSearch = false, bool failRead = false) : DelegatingIndexStore(inner)
    {
        protected override ValueTask<IReadOnlyList<KeywordHit>> KeywordSearchCoreAsync(KeywordQuery query, CancellationToken cancellationToken) =>
            failSearch ? throw new IOException("secret path") : base.KeywordSearchCoreAsync(query, cancellationToken);

        protected override ValueTask<IReadOnlyList<StoredChunk>> GetChunksCoreAsync(
            IReadOnlyList<long> chunkIds, CancellationToken cancellationToken) =>
            failRead ? throw new IOException("secret path") : base.GetChunksCoreAsync(chunkIds, cancellationToken);
    }

    /// <summary>A clock that moves only by <see cref="Advance"/>; timers never fire.</summary>
    private sealed class SetTime : TimeProvider
    {
        private long _ticks;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => Interlocked.Read(ref _ticks);

        public void Advance(TimeSpan by) => Interlocked.Add(ref _ticks, by.Ticks);

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
            System.CreateTimer(static _ => { }, null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }
}
