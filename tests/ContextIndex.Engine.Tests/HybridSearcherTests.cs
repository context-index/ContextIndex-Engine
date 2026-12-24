// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Searching;
using ContextIndex.Engine.Testing;
using ContextIndex.Engine.Vectors;

namespace ContextIndex.Engine.Tests;

/// <summary>Hybrid search with the engine's in-memory vector ranking.</summary>
public sealed class InMemoryHybridSearchTests : HybridSearchTests<InMemoryStoreFactory>
{
    [Fact]
    public async Task Vector_indexes_unload_through_the_trimmer_and_after_dispose_the_searcher_is_unusable()
    {
        var store = await OpenStoreAsync();
        await WriteAsync(store, Doc("d0", "alpha"));
        await EmbedAllAsync(store);
        using var trimmer = new VectorIndexTrimmer();
        var searcher = new HybridSearcher(store, new HybridSearchOptions
        {
            EmbedderFor = static _ => new QueryEmbedder(Model, static (_, _) => ValueTask.FromResult<ReadOnlyMemory<float>>(Vector(1))),
            Trimmer = trimmer,
        });
        var query = new SearchQuery("alpha", [CollectionA]);
        await searcher.SearchAsync(query, Ct);
        Assert.Equal(1, trimmer.Trim(VectorIndexTrimReason.MemoryPressure));
        Assert.Single((await searcher.SearchAsync(query, Ct)).Hits);

        searcher.Dispose();
        Assert.Equal(0, trimmer.Trim(VectorIndexTrimReason.MemoryPressure));
        await Assert.ThrowsAsync<ObjectDisposedException>(async () => await searcher.SearchAsync(query, Ct));
    }
}

/// <summary>The fusion formula and the word splitter.</summary>
public sealed class RankFusionTests
{
    private static KeywordHit Keyword(long chunk, long document) => new(chunk, document, Guid.Empty, "k", "text", 1);

    private static VectorHit Semantic(long chunk, long document) => new(chunk, document, Guid.Empty, "text", 1);

    [Fact]
    public void Scores_add_up_over_all_rankings_and_ties_are_ordered_by_document_then_chunk()
    {
        var fused = RankFusion.Fuse(
            [(0, Keyword(9, 3)), (0, Keyword(5, 1))],
            [[(0, Semantic(7, 2)), (0, Semantic(5, 1))], [(0, Semantic(4, 2))]]);
        Assert.Equal([5L, 4L, 7L, 9L], fused.Select(hit => hit.ChunkId));
        Assert.Equal(2.0 / (RankFusion.K + 2), fused[0].Score, 15);
        Assert.All(fused[1..], hit => Assert.Equal(1.0 / (RankFusion.K + 1), hit.Score, 15));

        var grouped = RankFusion.GroupByDocument(fused);
        Assert.Equal([5L, 4L, 9L], grouped.Select(hit => hit.ChunkId));
        Assert.Equal([0, 1, 0], grouped.Select(hit => hit.OtherMatches));
        Assert.Empty(RankFusion.Fuse([], []));
    }

    [Fact]
    public void Queries_are_split_into_distinct_words_in_every_script()
    {
        Assert.Equal(["Order", "id", "42", "قاعدة", "数据", "𝒜b"], QueryTerms.Split("Order-id, 42 id؟ قاعدة (数据) 𝒜b"));
        Assert.Empty(QueryTerms.Split("?! 😀"));
    }
}
