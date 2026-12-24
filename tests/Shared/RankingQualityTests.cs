// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Events;
using ContextIndex.Engine.Searching;
using ContextIndex.Engine.Storage;
using ContextIndex.Engine.Stores;

namespace ContextIndex.Engine.Testing;

/// <summary>
/// How often a hybrid search finds the right page, per kind of query, over one store and over several stores with the same pages. The
/// pages are invented words and the vectors are sums of one vector per word, so no model is needed and every run gives the same hits.
/// </summary>
public abstract class RankingQualityTests<TFactory> : StoreTestBase<TFactory>
    where TFactory : IStoreFactory, new()
{
    private const int Stores = 6;
    private const int PagesPerStore = 20;
    private const int WordsPerPage = 20;
    private const int Words = 240;
    private const int Dimensions = 8;
    private const int Queries = 25;
    private const int Shown = 5;

    private sealed record Page(string Key, string Marker, string[] Words)
    {
        public string Text => string.Join(' ', [Marker, .. Words]);
    }

    /// <summary>The kinds of queries: a word of one page only, words that follow each other in a page, and words of a page in no order.</summary>
    private static readonly (string Name, Func<Page, Random, string> Ask)[] Kinds =
    [
        ("marker", static (page, _) => page.Marker),
        ("phrase", static (page, random) => string.Join(' ', page.Words.Skip(random.Next(WordsPerPage - 8)).Take(8))),
        ("random words", static (page, random) => string.Join(' ', page.Words.OrderBy(_ => random.Next()).Take(3))),
    ];

    /// <summary>A word made of syllables: different numbers give different words.</summary>
    private static string Word(int number)
    {
        const string consonants = "bdfgklmnprstvz", vowels = "aeiou";
        var word = "";
        for (var i = 0; i < 3; i++, number /= consonants.Length * vowels.Length)
        {
            var syllable = number % (consonants.Length * vowels.Length);
            word += $"{consonants[syllable / vowels.Length]}{vowels[syllable % vowels.Length]}";
        }
        return word;
    }

    /// <summary>The sum of one fixed vector per word, with length 1: texts with the same words are similar.</summary>
    private static float[] Meaning(string text)
    {
        var sum = new double[Dimensions];
        foreach (var word in text.Split(' '))
        {
            var seed = word.Aggregate(2166136261u, (hash, letter) => (hash ^ letter) * 16777619);
            var random = new Random((int)seed);
            for (var i = 0; i < Dimensions; i++)
            {
                sum[i] += random.NextDouble() * 2 - 1;
            }
        }
        var length = Math.Sqrt(sum.Sum(value => value * value));
        return [.. sum.Select(value => (float)(value / length))];
    }

    private static Page[] Pages()
    {
        var random = new Random(14);
        return
        [
            .. Enumerable.Range(0, Stores * PagesPerStore).Select(i => new Page(
                $"p{i:000}", Word(Words + i),
                [.. Enumerable.Range(0, Words).OrderBy(_ => random.Next()).Take(WordsPerPage).Select(Word)])),
        ];
    }

    private async Task FillAsync(string storage, IEnumerable<Page> pages)
    {
        await using var store = Factory.Create(storage);
        await EngineStoreOpener.OpenAsync(store, cancellationToken: Ct);
        await WriteAsync(store, [.. pages.Select(page => Doc(page.Key, page.Text))]);
        var pending = (await store.GetPendingEmbeddingsPageAsync(CollectionA, Model, null, 1_000, Ct)).Items;
        await store.StoreEmbeddingsAsync(
            CollectionA, Model, [.. pending.Select(chunk => new ChunkEmbedding(chunk.ChunkId, Meaning(chunk.Text)))], Ct);
    }

    [Fact]
    public async Task Hybrid_search_over_several_stores_finds_the_right_page_as_often_as_over_one_store()
    {
        var pages = Pages();
        await FillAsync("all", pages);
        for (var i = 0; i < Stores; i++)
        {
            await FillAsync($"part{i}", pages.Skip(i * PagesPerStore).Take(PagesPerStore));
        }
        await using var set = new StoreSet(new StoreSetOptions
        {
            EmbedderFor = static (_, _) => new QueryEmbedder(Model, static (text, _) => ValueTask.FromResult<ReadOnlyMemory<float>>(Meaning(text))),
            IdleTimeout = Timeout.InfiniteTimeSpan,
        });
        foreach (var id in Enumerable.Range(0, Stores).Select(i => $"part{i}").Append("all"))
        {
            set.Register(new StoreRegistration(id, _ => Factory.Create(id)));
        }
        StoreTarget[] one = [new("all")];
        StoreTarget[] several = [.. Enumerable.Range(0, Stores).Select(i => new StoreTarget($"part{i}"))];

        var found = new Dictionary<string, (int One, int Several)>();
        foreach (var (kind, ask) in Kinds)
        {
            var random = new Random(25);
            var counts = (One: 0, Several: 0);
            for (var i = 0; i < Queries; i++)
            {
                // The right pages are spread over the stores.
                var page = pages[i * 29 % pages.Length];
                var query = new SearchQuery(ask(page, random), [CollectionA]) { Limit = Shown };
                async Task<int> HitAsync(StoreTarget[] targets) =>
                    (await set.SearchAsync(query, targets, Ct)).Hits.Any(hit => hit.Hit.Citation.Passage.DocumentKey == page.Key) ? 1 : 0;
                counts = (counts.One + await HitAsync(one), counts.Several + await HitAsync(several));
            }
            found[kind] = counts;
            TestContext.Current.TestOutputHelper?.WriteLine($"{kind}: {counts.One} of {Queries} in one store, {counts.Several} in {Stores} stores");
        }

        var all = string.Join("; ", found.Select(kind => $"{kind.Key}: {kind.Value.One} and {kind.Value.Several}"));
        // At least this many of the 25 right pages are among the first 5 hits, in one store and in several.
        foreach (var (kind, least) in new[] { ("marker", 24), ("phrase", 23), ("random words", 18) })
        {
            Assert.True(found[kind].One >= least && found[kind].Several >= least, $"{kind}: at least {least} expected. Found {all}");
        }
    }
}
