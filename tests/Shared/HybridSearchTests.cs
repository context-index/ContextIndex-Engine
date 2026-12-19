// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Events;
using ContextIndex.Engine.Searching;
using ContextIndex.Engine.Storage;

namespace ContextIndex.Engine.Testing;

/// <summary>Hybrid search over a store: run with native vector search (SQLite) and with the engine's in-memory ranking.</summary>
public abstract class HybridSearchTests<TFactory> : StoreTestBase<TFactory>
    where TFactory : IStoreFactory, new()
{
    private const string OtherModel = "other-model";

    /// <summary>An embedder that gives every query the vector (1, 0).</summary>
    private static QueryEmbedder Embedder(string model = Model) =>
        new(model, static (_, _) => ValueTask.FromResult<ReadOnlyMemory<float>>(new float[] { 1, 0 }));

    private static HybridSearcher Searcher(IndexStoreBase store, HybridSearchOptions? options = null) =>
        new(store, options ?? new HybridSearchOptions { EmbedderFor = static _ => Embedder() });

    /// <summary>A two-dimensional vector with the given cosine similarity to the query.</summary>
    private static float[] Similar(double cosine) => [(float)cosine, (float)Math.Sqrt(1 - cosine * cosine)];

    /// <summary>Stores vectors for the chunks whose text is a key of <paramref name="cosines"/>; the others stay pending.</summary>
    private static async Task EmbedAsync(
        IndexStoreBase store, Dictionary<string, double> cosines, string collectionId = CollectionA, string model = Model)
    {
        var pending = (await store.GetPendingEmbeddingsPageAsync(collectionId, model, null, 1_000, Ct)).Items;
        await store.StoreEmbeddingsAsync(
            collectionId, model,
            [.. pending.Where(p => cosines.ContainsKey(p.Text)).Select(p => new ChunkEmbedding(p.ChunkId, Similar(cosines[p.Text])))], Ct);
    }

    private static string[] Keys(SearchResult result) => [.. result.Hits.Select(hit => hit.Citation.Passage.DocumentKey)];

    [Fact]
    public async Task A_passage_found_by_both_searches_comes_first_and_ties_follow_the_document_order()
    {
        var store = await OpenStoreAsync();
        await WriteAsync(store, Doc("words", "alpha alpha"), Doc("both", "alpha beta"), Doc("meaning", "gamma delta"));
        await EmbedAsync(store, new() { ["alpha beta"] = 0.6, ["gamma delta"] = 0.8 });
        using var searcher = Searcher(store);

        var result = await searcher.SearchAsync(new SearchQuery("alpha", [CollectionA]), Ct);

        // both: 1/62 + 1/62; words and meaning: 1/61 each.
        Assert.Equal(["both", "words", "meaning"], Keys(result));
        Assert.Equal([SearchMode.Hybrid, SearchMode.Keyword, SearchMode.Semantic], result.Hits.Select(hit => hit.MatchedBy));
        Assert.Equal(1, result.Hits[0].Score);
        Assert.Equal(31.0 / 61, result.Hits[1].Score, 12);
        Assert.Equal(result.Hits[1].Score, result.Hits[2].Score);
        Assert.Equal(0.6, result.Hits[0].VectorScore!.Value, 5);
        Assert.Null(result.Hits[1].VectorScore);
        Assert.Null(result.Hits[2].KeywordScore);
        Assert.Equal(SearchMode.Hybrid, result.ModeUsed);
        Assert.Empty(result.Warnings);
        Assert.False(result.HasMore);
    }

    [Fact]
    public async Task Keyword_and_semantic_mode_use_one_search()
    {
        var store = await OpenStoreAsync();
        await WriteAsync(store, Doc("words", "alpha"), Doc("meaning", "gamma"));
        await EmbedAsync(store, new() { ["gamma"] = 0.8 });
        var embedded = 0;
        using var searcher = Searcher(store, new HybridSearchOptions
        {
            EmbedderFor = _ => new QueryEmbedder(Model, (_, _) =>
            {
                embedded++;
                return ValueTask.FromResult<ReadOnlyMemory<float>>(new float[] { 1, 0 });
            }),
        });

        Assert.Equal((string[])["words"], Keys(await searcher.SearchAsync(new SearchQuery("alpha", [CollectionA], SearchMode.Keyword), Ct)));
        Assert.Equal(0, embedded);
        var semantic = await searcher.SearchAsync(new SearchQuery("alpha", [CollectionA], SearchMode.Semantic), Ct);
        Assert.Equal(["meaning"], Keys(semantic));
        Assert.Equal(SearchMode.Semantic, semantic.ModeUsed);
    }

    [Fact]
    public async Task The_order_does_not_depend_on_the_order_of_the_collections_or_on_repetition()
    {
        var store = await OpenStoreAsync();
        for (var i = 0; i < 6; i++)
        {
            await WriteAsync(store, Doc($"a{i}", "alpha"), Doc($"b{i}", ["alpha"], CollectionB));
        }
        await EmbedAsync(store, new() { ["alpha"] = 0.5 });
        await EmbedAsync(store, new() { ["alpha"] = 0.5 }, CollectionB);
        using var searcher = Searcher(store);

        var first = await searcher.SearchAsync(new SearchQuery("alpha", [CollectionA, CollectionB]), Ct);
        Assert.Equal(12, first.Hits.Count);
        for (var i = 0; i < 5; i++)
        {
            var again = await searcher.SearchAsync(new SearchQuery("alpha", [CollectionB, CollectionA, CollectionB]), Ct);
            Assert.Equal(first.Hits, again.Hits);
        }
    }

    [Theory]
    [InlineData(SearchMode.Hybrid)]
    [InlineData(SearchMode.Keyword)]
    [InlineData(SearchMode.Semantic)]
    public async Task Filters_apply_to_every_mode(SearchMode mode)
    {
        var store = await OpenStoreAsync();
        await WriteAsync(
            store,
            Doc("plain", ["alpha"], language: "en"),
            Doc("row", ["alpha"], kind: "row-sample", language: "ar"),
            Doc("other-source", ["alpha"], sourceId: SourceB),
            Doc("other-collection", ["alpha"], CollectionB));
        await EmbedAsync(store, new() { ["alpha"] = 0.5 });
        await EmbedAsync(store, new() { ["alpha"] = 0.5 }, CollectionB);
        using var searcher = Searcher(store);
        var query = new SearchQuery("alpha", [CollectionA], mode);

        async Task<string[]> FindAsync(SearchQuery filtered) => Keys(await searcher.SearchAsync(filtered, Ct));
        Assert.Equal((string[])["plain", "row", "other-source"], await FindAsync(query));
        Assert.Equal((string[])["row"], await FindAsync(query with { Kinds = ["row-sample"] }));
        Assert.Empty(await FindAsync(query with { Kinds = ["ROW-SAMPLE"] }));
        Assert.Equal((string[])["plain"], await FindAsync(query with { Languages = ["en"] }));
        Assert.Equal((string[])["other-source"], await FindAsync(query with { SourceIds = [SourceB] }));
        Assert.Empty(await FindAsync(query with { SourceIds = [SourceB], Languages = ["en"] }));
        Assert.Equal((string[])["other-collection"], await FindAsync(query with { CollectionIds = [CollectionB] }));
    }

    [Fact]
    public async Task Citations_carry_the_kind_and_only_the_positions_the_document_has()
    {
        var store = await OpenStoreAsync();
        const string key = "كتاب\u0001 [1].md";
        await WriteAsync(
            store,
            Doc(key, "alpha one") with
            {
                Title = "Book",
                Kind = "row-sample",
                Chunks = [new DocumentChunk(4, "alpha one") { Lines = new LineRange(12, 20), HeadingPath = ["Part", "Chapter"], Page = 3 }],
            },
            Doc("scan", "alpha two") with { Chunks = [new DocumentChunk(0, "alpha two") { Page = 7 }] },
            Doc("dbo.Orders", "alpha three"));
        using var searcher = Searcher(store);
        var result = await searcher.SearchAsync(new SearchQuery("alpha", [CollectionA], SearchMode.Keyword), Ct);
        var citations = result.Hits.ToDictionary(hit => hit.Citation.Passage.DocumentKey, hit => hit.Citation);

        var book = citations[key];
        Assert.Equal(new PassageRef(CollectionA, SourceA, key, 4, ContentHash.Compute("alpha one")), book.Passage);
        Assert.Equal("row-sample", book.Kind);
        Assert.Equal("Book", book.Title);
        Assert.Equal(["Part", "Chapter"], book.HeadingPath);
        Assert.Equal(new LineRange(12, 20), book.Lines);
        Assert.Equal(3, book.Page);
        Assert.Equal(key + ":12-20", book.Location);
        Assert.Equal("scan#page=7", citations["scan"].Location);
        Assert.Equal("dbo.Orders", citations["dbo.Orders"].Location);
        Assert.Null(citations["dbo.Orders"].Lines);
        Assert.Null(citations["dbo.Orders"].Page);
        Assert.Equal("alpha one", result.Hits.Single(hit => hit.Citation == book).Text);
    }

    [Fact]
    public async Task Passages_are_grouped_by_document_and_paged_without_gaps_or_repetition()
    {
        var store = await OpenStoreAsync();
        for (var i = 0; i < 7; i++)
        {
            await WriteAsync(store, Doc($"d{i}", [$"alpha x{i}", $"alpha y{i}"]));
        }
        using var searcher = Searcher(store);
        var query = new SearchQuery("alpha", [CollectionA], SearchMode.Keyword) { Limit = 3 };

        var pages = new List<SearchResult>();
        do
        {
            pages.Add(await searcher.SearchAsync(query with { Offset = pages.Count * 3 }, Ct));
        }
        while (pages[^1].HasMore);
        Assert.Equal([3, 3, 1], pages.Select(page => page.Hits.Count));
        Assert.Equal(Enumerable.Range(0, 7).Select(i => $"d{i}"), pages.SelectMany(Keys));
        Assert.All(pages.SelectMany(page => page.Hits), hit => Assert.Equal(1, hit.OtherMatchesInDocument));

        var ungrouped = await searcher.SearchAsync(query with { GroupByDocument = false, Limit = 20 }, Ct);
        Assert.Equal(14, ungrouped.Hits.Count);
        Assert.All(ungrouped.Hits, hit => Assert.Equal(0, hit.OtherMatchesInDocument));
    }

    [Fact]
    public async Task Without_a_model_hybrid_search_uses_keywords_and_semantic_search_finds_nothing()
    {
        var store = await OpenStoreAsync();
        await WriteAsync(store, Doc("words", "alpha"));
        using var searcher = Searcher(store, new HybridSearchOptions());

        var hybrid = await searcher.SearchAsync(new SearchQuery("alpha", [CollectionA]), Ct);
        Assert.Equal(["words"], Keys(hybrid));
        Assert.Equal(SearchMode.Keyword, hybrid.ModeUsed);
        Assert.Equal(EngineMessageCodes.SemanticSearchUnavailable, Assert.Single(hybrid.Warnings).Code);

        var semantic = await searcher.SearchAsync(new SearchQuery("alpha", [CollectionA], SearchMode.Semantic), Ct);
        Assert.Empty(semantic.Hits);
        Assert.Equal(SearchMode.Semantic, semantic.ModeUsed);
        Assert.Single(semantic.Warnings);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_failing_embedder_gives_a_warning_without_the_exception_text(bool wrongDimensions)
    {
        var store = await OpenStoreAsync();
        await WriteAsync(store, Doc("words", "alpha"));
        await EmbedAsync(store, new() { ["alpha"] = 0.5 });
        using var searcher = Searcher(store, new HybridSearchOptions
        {
            EmbedderFor = _ => new QueryEmbedder(Model, (_, _) => wrongDimensions
                ? ValueTask.FromResult<ReadOnlyMemory<float>>(new float[] { 1, 0, 0 })
                : throw new OperationCanceledException("secret path")),
        });

        var result = await searcher.SearchAsync(new SearchQuery("alpha", [CollectionA]), Ct);
        Assert.Equal(["words"], Keys(result));
        Assert.Equal(SearchMode.Keyword, result.ModeUsed);
        var warning = Assert.Single(result.Warnings);
        Assert.Equal(EngineMessageCodes.SemanticSearchFailed, warning.Code);
        Assert.Contains(Model, warning.EnglishText, StringComparison.Ordinal);
        Assert.DoesNotContain("secret", warning.EnglishText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Collections_with_different_models_are_ranked_per_model()
    {
        var store = await OpenStoreAsync();
        await WriteAsync(store, Doc("a1", "one"), Doc("a2", "two"), Doc("b1", ["one"], CollectionB), Doc("b2", ["two"], CollectionB));
        await EmbedAsync(store, new() { ["one"] = 0.9, ["two"] = 0.8 });
        await EmbedAsync(store, new() { ["one"] = 0.2, ["two"] = 0.1 }, CollectionB, OtherModel);
        using var searcher = Searcher(store, new HybridSearchOptions
        {
            EmbedderFor = collection => Embedder(collection == CollectionA ? Model : OtherModel),
        });

        var result = await searcher.SearchAsync(new SearchQuery("alpha", [CollectionB, CollectionA], SearchMode.Semantic), Ct);
        Assert.Equal(["a1", "b1", "a2", "b2"], Keys(result));
    }

    [Fact]
    public async Task Cancellation_stops_the_search()
    {
        var store = await OpenStoreAsync();
        await WriteAsync(store, Doc("words", "alpha"));
        using var cancellation = new CancellationTokenSource();
        using var searcher = Searcher(store, new HybridSearchOptions
        {
            EmbedderFor = _ => new QueryEmbedder(Model, (_, token) =>
            {
                cancellation.Cancel();
                return ValueTask.FromCanceled<ReadOnlyMemory<float>>(token);
            }),
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            async () => await searcher.SearchAsync(new SearchQuery("alpha", [CollectionA]), cancellation.Token));
    }

    [Fact]
    public async Task A_document_deleted_during_the_search_is_replaced_by_the_next_one()
    {
        await using var store = new DeletingStore(CreateStore(), "d0");
        await store.OpenAsync(StoreOpenMode.ReadWrite, StoreUpgradePolicy.AllowUpgrades, Ct);
        await WriteAsync(store, Doc("d0", "alpha"), Doc("d1", "alpha"), Doc("d2", "alpha"), Doc("d3", "alpha"));
        using var searcher = Searcher(store);

        var result = await searcher.SearchAsync(new SearchQuery("alpha", [CollectionA], SearchMode.Keyword) { Limit = 2 }, Ct);
        Assert.Equal(["d1", "d2"], Keys(result));
        Assert.True(result.HasMore);
    }

    [Fact]
    public async Task Query_terms_are_normalised_like_the_indexed_text()
    {
        var store = await OpenStoreAsync();
        await WriteAsync(store, Doc("book", "x") with { Chunks = [new DocumentChunk(0, "كَتَبَ الولد", "كتب الولد")] });
        var query = new SearchQuery("كَتَبَ؟", [CollectionA], SearchMode.Keyword);
        using var searcher = Searcher(store);
        Assert.Equal((string[])["book"], Keys(await searcher.SearchAsync(query, Ct)));
        using var own = Searcher(store, new HybridSearchOptions { KeywordTerms = static _ => ["كَتَبَ"] });
        Assert.Empty((await own.SearchAsync(query, Ct)).Hits);
    }

    [Fact]
    public async Task Every_answered_search_reports_one_measurement()
    {
        var store = await OpenStoreAsync();
        await WriteAsync(store, Doc("d0", "alpha"), Doc("d1", "alpha"));
        var events = new RecordingEventSink();
        using var searcher = Searcher(store, new HybridSearchOptions { Events = events });
        await searcher.SearchAsync(new SearchQuery("alpha", [CollectionA]), Ct);
        var measured = Assert.IsType<StageMeasured>(Assert.Single(events.Events));
        Assert.Equal(EngineStage.Search, measured.Stage);
        Assert.Equal(2, measured.Count);
        Assert.Equal(MeasuredUnit.Results, measured.Unit);
        Assert.True(measured.Duration > TimeSpan.Zero);
        Assert.Null(measured.RunId);
    }

    [Fact]
    public async Task Invalid_queries_are_rejected()
    {
        var store = await OpenStoreAsync();
        using var searcher = Searcher(store);
        var valid = new SearchQuery("alpha", [CollectionA]);
        SearchQuery[] invalid =
        [
            valid with { Text = "  " },
            valid with { Text = new string('a', SearchQuery.MaxTextLength + 1) },
            valid with { CollectionIds = [] },
            valid with { CollectionIds = [""] },
            valid with { Kinds = [""] },
            valid with { Mode = (SearchMode)9 },
            valid with { Offset = -1 },
            valid with { Limit = 0 },
            valid with { Offset = int.MaxValue, Limit = int.MaxValue },
        ];
        foreach (var query in invalid)
        {
            await Assert.ThrowsAnyAsync<ArgumentException>(async () => await searcher.SearchAsync(query, Ct));
        }
        Assert.Empty((await searcher.SearchAsync(valid with { Text = "؟!" }, Ct)).Hits);
    }

    /// <summary>Deletes a document after the search found it and before its passage is read.</summary>
    private sealed class DeletingStore(IndexStoreBase inner, string key) : DelegatingIndexStore(inner)
    {
        private bool _deleted;

        protected override async ValueTask<IReadOnlyList<StoredChunk>> GetChunksCoreAsync(
            IReadOnlyList<long> chunkIds, CancellationToken cancellationToken)
        {
            if (!_deleted)
            {
                _deleted = true;
                await DeleteDocumentsAsync(CollectionA, SourceA, [key], cancellationToken);
            }
            return await base.GetChunksCoreAsync(chunkIds, cancellationToken);
        }
    }
}
