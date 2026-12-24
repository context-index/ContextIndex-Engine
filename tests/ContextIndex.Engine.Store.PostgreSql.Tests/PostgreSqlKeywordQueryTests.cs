// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Text.RegularExpressions;

namespace ContextIndex.Engine.Store.PostgreSql.Tests;

/// <summary>How terms become a tsquery and a statement. These parts need no server.</summary>
public sealed partial class PostgreSqlKeywordQueryTests
{
    [Theory]
    [InlineData("ord", "'ord':*")]
    [InlineData("ORD", "'ord':*")]
    [InlineData("new ord", "'new' <-> 'ord':*")]
    [InlineData("ord*", "'ord':*")]
    [InlineData("ord:*", "'ord':*")]
    [InlineData("a' | 'b", "'a' <-> 'b':*")]
    [InlineData("a\\' & !b", "'a' <-> 'b':*")]
    [InlineData("de/haus", "'de' <-> 'haus':*")]
    [InlineData("الكت", "'الكت':*")]
    public void The_last_word_of_a_beginning_is_marked_and_nothing_else_is_syntax(string term, string expected)
    {
        Assert.Equal(expected, FullText.Phrase(FullText.Words(term), stems: null, prefix: true));
        // The same term as whole words.
        Assert.Equal(expected[..^2], FullText.Phrase(FullText.Words(term), stems: null));
    }

    [Theory]
    [InlineData("")]
    [InlineData("*")]
    [InlineData("':*")]
    [InlineData("\0")]
    public void A_term_without_a_word_is_no_query(string term) => Assert.Null(FullText.Phrase(FullText.Words(term), stems: null, prefix: true));

    /// <summary>Text of any shape gives quoted words with <c>&lt;-&gt;</c> between them and one mark at the end.</summary>
    [Fact]
    public void Random_text_never_becomes_syntax()
    {
        const string alphabet = "ab'\\\":*&|!<->() \0\n/\u0301\uFFFF";
        var random = new Random(3);
        for (var i = 0; i < 5_000; i++)
        {
            var term = new string([.. Enumerable.Range(0, random.Next(12)).Select(_ => alphabet[random.Next(alphabet.Length)])]);
            if (FullText.Phrase(FullText.Words(term), stems: null, prefix: true) is { } phrase)
            {
                Assert.Matches(PhraseShape(), phrase);
            }
        }
    }

    [GeneratedRegex(@"\A'[ab\u0301]+'( <-> '[ab\u0301]+')*:\*\z", RegexOptions.CultureInvariant)]
    private static partial Regex PhraseShape();

    /// <summary>The stems of a language are index terms that begin with its code: only these beginnings could find them.</summary>
    [Theory]
    [InlineData("d", true)]
    [InlineData("de", true)]
    [InlineData("a", true)]
    [InlineData("no", true)]
    [InlineData("der", false)]
    [InlineData("x", false)]
    [InlineData("zz", false)]
    public void Beginnings_of_a_language_code_are_known(string word, bool expected) => Assert.Equal(expected, TextLanguage.BeginsStems(word));

    [Fact]
    public void The_stems_are_hidden_only_from_a_statement_that_needs_it()
    {
        var plain = PostgreSqlIndexStore.KeywordSql("s.chunks", "s.corpus", "s.documents", leaveOutCommon: false, hidesStems: false, "true");
        Assert.DoesNotContain("$6", plain, StringComparison.Ordinal);
        Assert.DoesNotContain("ts_delete", plain, StringComparison.Ordinal);
        Assert.DoesNotContain("v.words", plain, StringComparison.Ordinal);

        var hidden = PostgreSqlIndexStore.KeywordSql("s.chunks", "s.corpus", "s.documents", leaveOutCommon: true, hidesStems: true, "true");
        Assert.Contains("unnest($1, $2, $3, $6) WITH ORDINALITY AS t(exact, stem, either, bare, no)", hidden, StringComparison.Ordinal);
        Assert.Contains("strpos(w.lexeme, '/')", hidden, StringComparison.Ordinal);
        // The index finds the chunks, the shorter vector decides and is ranked.
        Assert.Contains("ON c.words @@ t.either::tsquery", hidden, StringComparison.Ordinal);
        Assert.Contains("WHERE v.words @@ t.either::tsquery", hidden, StringComparison.Ordinal);
        Assert.Contains("ts_rank_cd('{1,1,1,1}', v.words, t.exact::tsquery, 0)", hidden, StringComparison.Ordinal);
        Assert.Contains("cardinality($1)", hidden, StringComparison.Ordinal);
        // Only the passages of the searched collections are counted, with and without the stems.
        Assert.All(new[] { plain, hidden }, sql => Assert.Contains("JOIN s.documents d ON d.id = c.document_id AND d.collection_id = ANY($5)", sql, StringComparison.Ordinal));
        Assert.All(new[] { plain, hidden }, sql => Assert.Contains("FROM s.corpus WHERE collection_id = ANY($5)", sql, StringComparison.Ordinal));
        // Equal scores are ordered by passage.
        Assert.All(new[] { plain, hidden }, sql => Assert.EndsWith("ORDER BY score DESC, f.id LIMIT $4", sql, StringComparison.Ordinal));
    }
}
