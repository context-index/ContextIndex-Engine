// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Storage;
using ContextIndex.Engine.Testing;

namespace ContextIndex.Engine.Store.Sqlite.Tests;

/// <summary>How terms become an FTS5 query. These parts need no database.</summary>
public sealed class SqliteKeywordPhraseTests
{
    [Theory]
    [InlineData("ord", "\"ord\"*")]
    [InlineData("new ord", "\"new ord\"*")]
    [InlineData("ord*", "\"ord*\"*")]
    [InlineData("a\" OR \"b", "\"a\"\" OR \"\"b\"*")]
    [InlineData("a\0b", "\"a b\"*")]
    public void A_beginning_is_a_quoted_phrase_with_a_star_after_it(string term, string expected)
    {
        Assert.Equal([expected], SqliteIndexStore.BuildPhrases([term], prefix: true));
        // The same term as whole words has no star outside the quotation marks.
        Assert.Equal([expected[..^1]], SqliteIndexStore.BuildPhrases([term], prefix: false));
    }

    [Fact]
    public void Terms_without_a_word_are_left_out_and_repeated_ones_searched_once() =>
        Assert.Equal(["\"ord\"*", "\"or\"*"], SqliteIndexStore.BuildPhrases(["ord", "", " ", "*", "\"", "\0", null!, "ord", "or"], prefix: true));

    [Fact]
    public void Only_the_last_word_of_the_whole_term_is_a_beginning()
    {
        var words = Enumerable.Range(0, 64).Select(i => "w" + i).ToArray();
        Assert.EndsWith("w63\"*", Assert.Single(SqliteIndexStore.BuildPhrases([string.Join(' ', words)], prefix: true)), StringComparison.Ordinal);
        // Words after the 64th are not searched; the 64th was a whole word.
        var cut = Assert.Single(SqliteIndexStore.BuildPhrases([string.Join(' ', words) + " last"], prefix: true));
        Assert.DoesNotContain("last", cut, StringComparison.Ordinal);
        Assert.EndsWith("\"", cut, StringComparison.Ordinal);
    }
}

/// <summary>Terms with several words, other letter cases and other scripts, which only a full-text index compares.</summary>
[RequiresNative("SQLite")]
public sealed class SqliteKeywordSearchTests : StoreTestBase<SqliteStoreFactory>
{
    [Fact]
    public async Task The_beginning_of_a_word_is_found_in_any_case_and_script_and_after_whole_words()
    {
        var store = await OpenStoreAsync();
        await WriteAsync(
            store, Doc("new", "the new Orders of today"), Doc("old", "old orders"), Doc("newest", "newest orders"), Doc("arabic", "الكتاب المقدس"), Doc("name", "customer_id"));
        async Task<string[]> FindAsync(string prefix) =>
            [.. (await store.KeywordSearchAsync(new KeywordQuery(prefix, [], new SearchFilter([CollectionA])) { PrefixTerms = [prefix] }, Ct))
                .Select(hit => hit.DocumentKey).Order(StringComparer.Ordinal)];

        Assert.Equal((string[])["new", "newest", "old"], await FindAsync("ORD"));
        Assert.Equal((string[])["new"], await FindAsync("new ord"));
        Assert.Equal((string[])["new", "newest"], await FindAsync("new"));
        Assert.Equal((string[])["new", "newest", "old"], await FindAsync("ord*"));
        Assert.Equal((string[])["arabic"], await FindAsync("الكت"));
        Assert.Equal((string[])["name"], await FindAsync("customer_i"));
    }
}
