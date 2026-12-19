// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Indexing;

namespace ContextIndex.Engine.Tests;

public sealed class DocumentChangeDetectorTests
{
    private static readonly DocumentState Stored = new(Guid.Empty, "k", "token-1", "hash-1", "analyzer-1");

    [Fact]
    public void Equal_token_and_analyzer_skip_without_reading() =>
        Assert.True(DocumentChangeDetector.CanSkipWithoutReading(Stored, "token-1", "analyzer-1"));

    [Theory]
    [InlineData("token-2", "analyzer-1", false)]
    [InlineData("TOKEN-1", "analyzer-1", false)]
    [InlineData(null, "analyzer-1", false)]
    [InlineData("token-1", "analyzer-2", false)]
    [InlineData("token-1", null, false)]
    public void Anything_else_reads_the_document(string? token, string? analyzer, bool skip) =>
        Assert.Equal(skip, DocumentChangeDetector.CanSkipWithoutReading(Stored, token, analyzer));

    [Fact]
    public void New_documents_and_stored_null_tokens_are_read()
    {
        Assert.False(DocumentChangeDetector.CanSkipWithoutReading(null, "token-1", "analyzer-1"));
        Assert.False(DocumentChangeDetector.CanSkipWithoutReading(Stored with { ChangeToken = null }, "token-1", "analyzer-1"));
    }

    [Fact]
    public void Ignore_change_tokens_never_skips() =>
        Assert.False(DocumentChangeDetector.CanSkipWithoutReading(Stored, "token-1", "analyzer-1", ignoreChangeTokens: true));

    [Theory]
    [InlineData("token-1", "hash-1", "analyzer-1", ContentDecision.Unchanged)]
    [InlineData("token-2", "hash-1", "analyzer-1", ContentDecision.UpdateRevision)]
    [InlineData(null, "hash-1", "analyzer-1", ContentDecision.UpdateRevision)]
    [InlineData("token-2", "hash-2", "analyzer-1", ContentDecision.Reindex)]
    [InlineData("token-1", "hash-1", "analyzer-2", ContentDecision.Reindex)]
    public void After_extraction_the_content_hash_decides(string? token, string hash, string analyzer, ContentDecision expected) =>
        Assert.Equal(expected, DocumentChangeDetector.DecideAfterExtraction(Stored, token, hash, analyzer));

    [Fact]
    public void New_documents_are_indexed() =>
        Assert.Equal(ContentDecision.Reindex, DocumentChangeDetector.DecideAfterExtraction(null, null, "hash", null));

    [Fact]
    public void Null_tokens_on_both_sides_with_equal_hash_are_unchanged() =>
        Assert.Equal(ContentDecision.Unchanged,
            DocumentChangeDetector.DecideAfterExtraction(Stored with { ChangeToken = null }, null, "hash-1", "analyzer-1"));
}
