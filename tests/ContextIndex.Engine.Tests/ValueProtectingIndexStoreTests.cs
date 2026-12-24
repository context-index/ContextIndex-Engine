// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Security.Cryptography;
using ContextIndex.Engine.Storage;
using ContextIndex.Engine.Testing;

namespace ContextIndex.Engine.Tests;

/// <summary>REQUIRED contract tests through the value protection decorator over the in-memory store.</summary>
public sealed class ProtectedInMemoryStoreRequiredContractTests : RequiredStoreContractTests<ProtectedStoreFactory<InMemoryStoreFactory>>;

/// <summary>OPTIONAL contract tests through the value protection decorator over the in-memory store.</summary>
public sealed class ProtectedInMemoryStoreOptionalContractTests : OptionalStoreContractTests<ProtectedStoreFactory<InMemoryStoreFactory>>;

/// <summary>Hybrid search over protected values.</summary>
public sealed class ProtectedInMemoryHybridSearchTests : HybridSearchTests<ProtectedStoreFactory<InMemoryStoreFactory>>;

/// <summary>Index runs (change detection, sweeps, embeddings) over protected values.</summary>
public sealed class ProtectedInMemoryIndexPipelineTests : IndexPipelineTests<ProtectedStoreFactory<InMemoryStoreFactory>>;

/// <summary><see cref="ValueProtectingIndexStore"/> and <see cref="AesGcmStoreValueCodec"/>.</summary>
public sealed class ValueProtectingIndexStoreTests : StoreTestBase<ProtectedStoreFactory<InMemoryStoreFactory>>
{
    private const string ProtectedPrefix = "ev1:";

    [Fact]
    public void The_decorator_forwards_every_member_of_the_store_contract() =>
        Assert.Empty(StoreCapabilityChecks.MissingOverrides(typeof(ValueProtectingIndexStore)));

    [Fact]
    public async Task The_inner_store_keeps_no_plain_text_title_heading_attribute_or_hash()
    {
        var store = await OpenStoreAsync();
        var document = SecretDocument();
        await WriteAsync(store, document);
        await using var plain = Factory.Inner.Create("main");
        await plain.OpenAsync(StoreOpenMode.ReadOnly, cancellationToken: Ct);

        var stored = await plain.FindDocumentAsync(CollectionA, SourceA, document.Key, Ct);
        Assert.NotNull(stored);
        Assert.Equal(document.Kind, stored.Kind);
        Assert.Equal(document.Language, stored.Language);
        Assert.Equal(document.ChangeToken, stored.ChangeToken);
        Assert.StartsWith(ProtectedPrefix, stored.Title, StringComparison.Ordinal);
        Assert.StartsWith(ProtectedPrefix, stored.ContentHash, StringComparison.Ordinal);
        Assert.StartsWith(ProtectedPrefix, stored.Attributes["owner"], StringComparison.Ordinal);
        var chunks = await ChunksOfAsync(plain, stored.Id);
        Assert.Equal(2, chunks.Count);
        foreach (var chunk in chunks)
        {
            Assert.StartsWith(ProtectedPrefix, chunk.Text, StringComparison.Ordinal);
            Assert.StartsWith(ProtectedPrefix, chunk.TextHash, StringComparison.Ordinal);
            Assert.All(chunk.HeadingPath!, heading => Assert.StartsWith(ProtectedPrefix, heading, StringComparison.Ordinal));
            Assert.NotNull(chunk.SearchText);
            Assert.All(chunk.SearchText, character => Assert.True(character is ' ' or >= 'a' and <= 'p'));
        }
        // Equal headings give equal cipher texts: the store compares them (sections, deduplication).
        Assert.Equal(chunks[0].HeadingPath![0], chunks[1].HeadingPath![0]);
        Assert.NotEqual(chunks[0].HeadingPath![1], chunks[1].HeadingPath![1]);
        var pending = (await plain.GetPendingEmbeddingsPageAsync(CollectionA, Model, null, 10, Ct)).Items;
        Assert.All(pending, item => Assert.StartsWith(ProtectedPrefix, item.Text, StringComparison.Ordinal));

        // Through the decorator every value is plain again.
        var read = await store.FindDocumentAsync(CollectionA, SourceA, document.Key, Ct);
        Assert.Equal(document.Title, read!.Title);
        Assert.Equal(document.ContentHash, read.ContentHash);
        Assert.Equal("Alice Example", read.Attributes["owner"]);
        var readPending = (await store.GetPendingEmbeddingsPageAsync(CollectionA, Model, null, 10, Ct)).Items;
        Assert.Equal(document.Chunks.Select(chunk => chunk.Text), readPending.Select(item => item.Text));
        Assert.Equal(document.Chunks.Select(chunk => chunk.TextHash), readPending.Select(item => item.TextHash));
        Assert.All(readPending, item => Assert.Equal(document.Title, item.Title));
        Assert.Equal(["Finance", "Zanzibar"], readPending[0].HeadingPath);
    }

    [Fact]
    public async Task Keyword_search_finds_whole_words_in_any_case_and_the_store_never_sees_a_word()
    {
        var recorder = new KeywordRecordingStore(new InMemoryIndexStore());
        await using var store = new ValueProtectingIndexStore(recorder, Factory.Codec);
        await store.OpenAsync(cancellationToken: Ct);
        await WriteAsync(store, SecretDocument(), Doc("other", "nothing to see here"));

        var query = new KeywordQuery("ZANZIBAR prices", ["ZANZIBAR", "pricing"], new SearchFilter([CollectionA]));
        var hits = await store.KeywordSearchAsync(query, Ct);
        Assert.Equal(["secret"], hits.Select(hit => hit.DocumentKey).Distinct());
        var sent = Assert.Single(recorder.Queries);
        Assert.Equal(2, sent.Terms.Count);
        Assert.All(sent.Terms.Append(sent.OriginalText), text => Assert.All(text, character => Assert.True(character is ' ' or >= 'a' and <= 'p')));
        // Only whole words match: the store's stemming does not apply to tokens.
        Assert.Empty(await store.KeywordSearchAsync(new KeywordQuery("zanzi", ["zanzi"], new SearchFilter([CollectionA])), Ct));
        Assert.Empty(await store.KeywordSearchAsync(new KeywordQuery("?!", ["?!"], new SearchFilter([CollectionA])), Ct));
        // A beginning is searched as a whole word, and it is not sent in plain text either.
        recorder.Queries.Clear();
        var typed = new KeywordQuery("zanzibar", [], new SearchFilter([CollectionA])) { PrefixTerms = ["zanzibar"] };
        Assert.NotEmpty(await store.KeywordSearchAsync(typed, Ct));
        Assert.Empty(await store.KeywordSearchAsync(typed with { PrefixTerms = ["zanzi"] }, Ct));
        Assert.All(recorder.Queries, stored => Assert.Empty(stored.PrefixTerms));
        Assert.DoesNotContain(recorder.Queries, stored => stored.Terms.Append(stored.OriginalText).Any(text => text.Contains("zanzi", StringComparison.OrdinalIgnoreCase)));
    }

    [Fact]
    public async Task Another_key_fails_at_open_with_a_clear_code()
    {
        var store = await OpenStoreAsync();
        await WriteAsync(store, SecretDocument());
        using var otherCodec = new AesGcmStoreValueCodec(ProtectedStoreFactory<InMemoryStoreFactory>.OtherKey);
        await using var other = Factory.Create("main", otherCodec);
        var error = await Assert.ThrowsAsync<StoreUnavailableException>(async () => await other.OpenAsync(cancellationToken: Ct));
        Assert.Equal(EngineMessageCodes.StoreKeyMismatch, error.ErrorCode);
        Assert.False(other.IsOpen);
        await using var readOnly = Factory.Create("main", otherCodec);
        error = await Assert.ThrowsAsync<StoreUnavailableException>(async () =>
            await readOnly.OpenAsync(StoreOpenMode.ReadOnly, cancellationToken: Ct));
        Assert.Equal(EngineMessageCodes.StoreKeyMismatch, error.ErrorCode);
    }

    [Fact]
    public async Task Values_written_without_protection_fail_clearly_when_read_through_the_decorator()
    {
        await using (var plain = Factory.Inner.Create("main"))
        {
            await plain.OpenAsync(cancellationToken: Ct);
            await WriteAsync(plain, SecretDocument());
        }
        var store = await OpenStoreAsync();
        var error = await Assert.ThrowsAsync<StoreUnavailableException>(async () =>
            await store.FindDocumentAsync(CollectionA, SourceA, "secret", Ct));
        Assert.Equal(EngineMessageCodes.StoreValueUnreadable, error.ErrorCode);
        Assert.DoesNotContain("Zanzibar", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Strings_that_utf8_cannot_carry_round_trip_exactly()
    {
        var store = await OpenStoreAsync();
        const string text = "lone \uD800 high and \uDC00 low surrogate";
        await WriteAsync(store, Doc("odd", [text]) with { Title = "\uDBFF" });
        var stored = await store.FindDocumentAsync(CollectionA, SourceA, "odd", Ct);
        Assert.Equal("\uDBFF", stored!.Title);
        Assert.Equal(text, Assert.Single(await ChunksOfAsync(store, stored.Id)).Text);
        Assert.Single(await store.KeywordSearchAsync(new KeywordQuery("surrogate", ["surrogate"], new SearchFilter([CollectionA])), Ct));
    }

    [Fact]
    public void The_codec_encrypts_deterministically_only_when_asked_and_rejects_another_key_or_a_change()
    {
        using var codec = new AesGcmStoreValueCodec(ProtectedStoreFactory<InMemoryStoreFactory>.TestKey);
        using var other = new AesGcmStoreValueCodec(ProtectedStoreFactory<InMemoryStoreFactory>.OtherKey);
        byte[] value = [1, 2, 3, 4, 5];
        Assert.Equal(codec.Protect(value, deterministic: true), codec.Protect(value, deterministic: true));
        Assert.NotEqual(codec.Protect(value, deterministic: false), codec.Protect(value, deterministic: false));
        Assert.NotEqual(codec.Protect(value, deterministic: true), other.Protect(value, deterministic: true));
        var protectedValue = codec.Protect(value, deterministic: false);
        Assert.Equal(value, codec.Unprotect(protectedValue));
        Assert.Equal(1 + 12 + value.Length + 16, protectedValue.Length);
        Assert.ThrowsAny<CryptographicException>(() => other.Unprotect(protectedValue));
        protectedValue[^1] ^= 1;
        Assert.ThrowsAny<CryptographicException>(() => codec.Unprotect(protectedValue));
        Assert.Throws<ArgumentException>(() => codec.Unprotect([1, 2, 3]));
        Assert.Equal(codec.KeywordToken("word"u8), codec.KeywordToken("word"u8));
        Assert.NotEqual(codec.KeywordToken("word"u8), other.KeywordToken("word"u8));
        Assert.True(codec.KeywordToken("word"u8).Length >= 12);
        Assert.Throws<ArgumentException>(() => new AesGcmStoreValueCodec(new byte[16]));
        var disposed = new AesGcmStoreValueCodec(ProtectedStoreFactory<InMemoryStoreFactory>.TestKey);
        disposed.Dispose();
        Assert.Throws<ObjectDisposedException>(() => disposed.Protect(value, deterministic: false));
    }

    private static IndexDocument SecretDocument() => Doc("secret", ["Zanzibar pricing for the next quarter", "Zanzibar"], language: "en") with
    {
        Title = "Quarterly Zanzibar ledger",
        ChangeToken = "token-1",
        Attributes = new Dictionary<string, string> { ["owner"] = "Alice Example" },
        Chunks =
        [
            new DocumentChunk(0, "Zanzibar pricing for the next quarter") { HeadingPath = ["Finance", "Zanzibar"] },
            new DocumentChunk(1, "ZANZIBAR, again", searchText: "zanzibar again") { HeadingPath = ["Finance", "Other"] },
        ],
    };

    /// <summary>Records the keyword queries that reach the store below the protection.</summary>
    private sealed class KeywordRecordingStore(IndexStoreBase inner) : DelegatingIndexStore(inner)
    {
        public List<KeywordQuery> Queries { get; } = [];

        protected override ValueTask<IReadOnlyList<KeywordHit>> KeywordSearchCoreAsync(KeywordQuery query, CancellationToken cancellationToken)
        {
            Queries.Add(query);
            return base.KeywordSearchCoreAsync(query, cancellationToken);
        }
    }
}
