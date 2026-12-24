// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Searching;
using ContextIndex.Engine.Storage;
using ContextIndex.Engine.Store.Sqlite;
using ContextIndex.Engine.Testing;
using ContextIndex.Engine.Vectors;

namespace ContextIndex.Engine.Store.PostgreSql.Tests;

/// <summary>Keyword ranking: equal to the SQLite store without a query language, with word stems of one language when it is known.</summary>
public sealed class PostgreSqlKeywordSearchTests : IAsyncDisposable
{
    private static readonly Guid Source = Guid.Parse("c5a0f7a2-1d3b-4f0e-8b6c-2e9d4a7b1c02");
    private readonly PostgreSqlStoreFactory _factory = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Without_a_query_language_hits_order_and_scores_equal_those_of_the_sqlite_store()
    {
        string[] words =
        [
            "alpha", "Beta", "gamma", "Straße", "STRASSE", "Müller", "muller", "ΣΊΣΥΦΟΣ", "σίσυφος", "İstanbul", "istanbul", "ısı", "كتاب", "الكتاب",
            "\u0345", "\u00B5", "\u017Fo", "\u03D0", "\u1FBE",
            "customer_id", "System.Text.Json", "user@mail.com", "v1.2.3", "42", "x²", "नमस्ते", "文档", "don't", "e\u0301clair", "\u00E9clair", "ǅ", "𝒳",
        ];
        var random = new Random(11);
        var documents = Enumerable.Range(0, 120).Select(i => Document(
            $"d{i}",
            [.. Enumerable.Range(0, 1 + random.Next(3)).Select(_ =>
                string.Join(" - ", Enumerable.Range(0, 1 + random.Next(30)).Select(_ => words[random.Next(words.Length)])))],
            i % 3 == 0 ? "de" : null)).ToArray();
        var folder = Directory.CreateTempSubdirectory("contextindex-engine-tests");
        try
        {
            await using var sqlite = new SqliteIndexStore(Path.Combine(folder.FullName, "i.db"));
            await sqlite.OpenAsync(cancellationToken: Ct);
            await using var store = await OpenAsync("parity");
            foreach (var target in new IndexStoreBase[] { sqlite, store })
            {
                await target.UpsertDocumentsAsync(documents, Ct);
                // The corpus statistics follow deletions and rewrites.
                await target.DeleteDocumentsAsync("c", Source, ["d1", "d2", "d3"], Ct);
                await target.UpsertDocumentsAsync([documents[4] with { ContentHash = "other", Chunks = [new DocumentChunk(0, "alpha Beta")] }], Ct);
            }
            string[][] queries =
            [
                .. words.Select(word => new[] { word }),
                ["alpha", "beta", "gamma"], ["customer_id", "42", "كتاب"], ["missing", "alpha"], ["!", "alpha", "alpha"], ["System.Text.Json", "Json"],
            ];
            foreach (var terms in queries)
            {
                var query = new KeywordQuery(string.Join(' ', terms), terms, new SearchFilter(["c"])) { Limit = 50 };
                var expected = await sqlite.KeywordSearchAsync(query, Ct);
                var actual = await store.KeywordSearchAsync(query, Ct);
                Assert.True(
                    expected.Select(hit => (hit.DocumentKey, Math.Round(hit.Score, 9))).SequenceEqual(
                        actual.Select(hit => (hit.DocumentKey, Math.Round(hit.Score, 9)))),
                    $"The results for {string.Join(' ', terms)} differ.");
            }
            // "d" and "de" are also the beginning of the index terms of German stems, which a third of the documents have.
            string[] beginnings = ["al", "a", "d", "de", "str", "ΣΊΣ", "الك", "customer_i", "System.Te", "missing", "gamma - al", "!"];
            foreach (var beginning in beginnings)
            {
                var query = new KeywordQuery(beginning, ["beta"], new SearchFilter(["c"])) { PrefixTerms = [beginning], Limit = 200 };
                foreach (var asked in new[] { query, query with { Terms = [] }, query with { LeaveOutCommonTerms = true } })
                {
                    var expected = await sqlite.KeywordSearchAsync(asked, Ct);
                    var actual = await store.KeywordSearchAsync(asked, Ct);
                    Assert.True(
                        expected.Select(hit => (hit.DocumentKey, Math.Round(hit.Score, 9))).SequenceEqual(
                            actual.Select(hit => (hit.DocumentKey, Math.Round(hit.Score, 9)))),
                        $"The results for the beginning {beginning} differ.");
                }
            }
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            folder.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("de", "Die Häuser am See", "haus", "Haus am See")]
    [InlineData("de-AT", "Die Verträge", "vertrags", "Vertrag")]
    [InlineData("ar", "الكتاب المقدس", "كتاب", "كتاب")]
    [InlineData("en", "quick foxes", "fox", "fox")]
    [InlineData("tr", "kitaplar", "kitap", "kitap")]
    public async Task A_known_language_also_finds_other_forms_of_a_word(string language, string text, string term, string exactText)
    {
        await using var store = await OpenAsync("stems");
        await store.UpsertDocumentsAsync([Document("form", [text], language), Document("exact", [exactText], language)], Ct);
        var query = new KeywordQuery(term, [term], new SearchFilter(["c"]));
        Assert.DoesNotContain("form", Keys(await store.KeywordSearchAsync(query, Ct)));
        var found = await store.KeywordSearchAsync(query with { Language = language.Split('-')[0].ToUpperInvariant() }, Ct);
        Assert.Contains("form", Keys(found));
        Assert.Contains("exact", Keys(found));
    }

    [Fact]
    public async Task The_beginning_of_a_word_never_finds_the_language_of_a_stem()
    {
        await using var store = await OpenAsync("beginnings");
        await store.UpsertDocumentsAsync([Document("stems", ["Häuser am See"], "de"), Document("word", ["Dezember"], "de")], Ct);
        var query = new KeywordQuery("de", [], new SearchFilter(["c"])) { Language = "de" };
        Assert.Equal(["word"], Keys(await store.KeywordSearchAsync(query with { PrefixTerms = ["de"] }, Ct)));
        Assert.Equal(["stems"], Keys(await store.KeywordSearchAsync(query with { PrefixTerms = ["häus"] }, Ct)));
        Assert.Equal(["stems"], Keys(await store.KeywordSearchAsync(query with { PrefixTerms = ["am se"] }, Ct)));
    }

    [Fact]
    public async Task The_exact_word_ranks_before_another_form_of_it()
    {
        await using var store = await OpenAsync("order");
        await store.UpsertDocumentsAsync([Document("form", ["Häuser hier"], "de"), Document("exact", ["Haus hier"], "de")], Ct);
        var query = new KeywordQuery("Haus", ["Haus"], new SearchFilter(["c"])) { Language = "de" };
        Assert.Equal(["exact", "form"], Keys(await store.KeywordSearchAsync(query, Ct)));
    }

    [Fact]
    public async Task Stems_of_different_languages_never_meet()
    {
        await using var store = await OpenAsync("languages");
        await store.UpsertDocumentsAsync(
            [Document("german", ["Häuser"], "de"), Document("english", ["Häuser"], "en"), Document("unknown", ["Häuser"], "xx"), Document("none", ["Häuser"])], Ct);
        var query = new KeywordQuery("haus", ["haus"], new SearchFilter(["c"]));
        Assert.Equal(["german"], Keys(await store.KeywordSearchAsync(query with { Language = "de" }, Ct)));
        Assert.Empty(await store.KeywordSearchAsync(query with { Language = "en" }, Ct));
        Assert.Empty(await store.KeywordSearchAsync(query with { Language = "xx" }, Ct));
        // The exact word is found in every language.
        Assert.Equal(4, (await store.KeywordSearchAsync(query with { Terms = ["häuser"], Language = "de" }, Ct)).Count);
        // Words without a stem (stop words) still match exactly.
        await store.UpsertDocumentsAsync([Document("stop", ["der"], "de")], Ct);
        Assert.Equal(["stop"], Keys(await store.KeywordSearchAsync(query with { Terms = ["der"], Language = "de" }, Ct)));
    }

    [Fact]
    public async Task A_changed_language_of_an_unchanged_document_changes_its_stems_and_keeps_its_vectors()
    {
        await using var store = await OpenAsync("relabel");
        var document = Document("a", ["Häuser", "zwei Häuser"], "en");
        await store.UpsertDocumentsAsync([document], Ct);
        var ids = (await store.GetPendingEmbeddingsPageAsync("c", "m", null, 10, Ct)).Items.Select(p => p.ChunkId).ToArray();
        await store.StoreEmbeddingsAsync("c", "m", [.. ids.Select(id => new ChunkEmbedding(id, new float[] { 1, 0 }))], Ct);
        var query = new KeywordQuery("haus", ["haus"], new SearchFilter(["c"])) { Language = "de" };
        Assert.Empty(await store.KeywordSearchAsync(query, Ct));

        await store.UpsertDocumentsAsync([document with { Language = "de" }], Ct);
        Assert.Equal(ids, (await store.KeywordSearchAsync(query, Ct)).Select(hit => hit.ChunkId).Order());
        Assert.Empty((await store.GetPendingEmbeddingsPageAsync("c", "m", null, 10, Ct)).Items);
    }

    [Fact]
    public async Task The_language_of_a_query_does_not_touch_the_vector_search_or_the_vector_space()
    {
        await using var store = await OpenAsync("space");
        await store.UpsertDocumentsAsync([Document("de", ["Häuser"], "de"), Document("ar", ["الكتاب"], "ar")], Ct);
        var ids = (await store.GetPendingEmbeddingsPageAsync("c", "m", null, 10, Ct)).Items.Select(p => p.ChunkId).ToArray();
        await store.StoreEmbeddingsAsync("c", "m", [new(ids[0], new float[] { 1, 0 }), new(ids[1], new float[] { 0.6f, 0.8f })], Ct);
        var generation = await store.GetGenerationAsync("c", Ct);
        using var searcher = new HybridSearcher(store, new HybridSearchOptions
        {
            EmbedderFor = _ => new QueryEmbedder("m", (_, _) => ValueTask.FromResult<ReadOnlyMemory<float>>(new float[] { 1, 0 })),
        });
        var query = new SearchQuery("haus", ["c"], SearchMode.Semantic);
        var plain = await searcher.SearchAsync(query, Ct);
        Assert.Equal(["de", "ar"], plain.Hits.Select(hit => hit.Citation.Passage.DocumentKey));
        foreach (var language in new[] { "de", "ar", "en" })
        {
            Assert.Equal(plain.Hits, (await searcher.SearchAsync(query with { TextLanguage = language }, Ct)).Hits);
        }
        var hybrid = await searcher.SearchAsync(query with { Mode = SearchMode.Hybrid, TextLanguage = "de" }, Ct);
        Assert.Equal(SearchMode.Hybrid, hybrid.Hits[0].MatchedBy);
        Assert.Equal(generation, await store.GetGenerationAsync("c", Ct));
    }

    [Fact]
    public async Task Very_long_words_and_chunks_are_written_and_the_other_words_found()
    {
        await using var store = await OpenAsync("long");
        var many = string.Join(' ', Enumerable.Range(0, 200_000).Select(i => "w" + i));
        await store.UpsertDocumentsAsync([Document("long", [new string('x', 5_000) + " needle", many + " needle"], "en")], Ct);
        var query = new KeywordQuery("needle", ["needle"], new SearchFilter(["c"])) { Language = "en" };
        Assert.NotEmpty(await store.KeywordSearchAsync(query, Ct));
        Assert.Single(await store.KeywordSearchAsync(query with { Terms = ["w17"] }, Ct));
        Assert.Empty(await store.KeywordSearchAsync(query with { Terms = [new string('x', 5_000)] }, Ct));
    }

    public ValueTask DisposeAsync() => _factory.DisposeAsync();

    private async Task<IndexStoreBase> OpenAsync(string storage)
    {
        var store = _factory.Create(storage);
        await store.OpenAsync(cancellationToken: Ct);
        return store;
    }

    private static string[] Keys(IReadOnlyList<KeywordHit> hits) => [.. hits.Select(hit => hit.DocumentKey)];

    private static IndexDocument Document(string key, string[] texts, string? language = null) => new()
    {
        CollectionId = "c",
        SourceId = Source,
        Key = key,
        Kind = DocumentKind.Text,
        Language = language,
        ContentHash = ContentHash.Compute(string.Join('\n', texts)),
        Chunks = [.. texts.Select((text, i) => new DocumentChunk(i, text))],
    };
}
