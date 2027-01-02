// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Security.Cryptography;
using ContextIndex.Engine.Storage;
using ContextIndex.Engine.Testing;
using ContextIndex.Engine.Vectors;

namespace ContextIndex.Engine.Tests;

/// <summary>REQUIRED contract tests with randomized titles and headings.</summary>
public sealed class RandomizedHeadingsInMemoryRequiredContractTests : RequiredStoreContractTests<RandomizedHeadingsStoreFactory<InMemoryStoreFactory>>;

/// <summary>Index runs with randomized titles and headings.</summary>
public sealed class RandomizedHeadingsInMemoryIndexPipelineTests : IndexPipelineTests<RandomizedHeadingsStoreFactory<InMemoryStoreFactory>>;

/// <summary>REQUIRED contract tests with every value protected, over the in-memory store.</summary>
public sealed class FullyProtectedInMemoryRequiredContractTests : RequiredStoreContractTests<FullyProtectedStoreFactory<InMemoryStoreFactory>>;

/// <summary>OPTIONAL contract tests with every value protected, over the in-memory store.</summary>
public sealed class FullyProtectedInMemoryOptionalContractTests : OptionalStoreContractTests<FullyProtectedStoreFactory<InMemoryStoreFactory>>;

/// <summary>Hybrid search over protected vectors.</summary>
public sealed class FullyProtectedInMemoryHybridSearchTests : HybridSearchTests<FullyProtectedStoreFactory<InMemoryStoreFactory>>;

/// <summary>Index runs over protected vectors, meta values and document keys.</summary>
public sealed class FullyProtectedInMemoryIndexPipelineTests : IndexPipelineTests<FullyProtectedStoreFactory<InMemoryStoreFactory>>;

/// <summary><see cref="ValueProtectionOptions"/>.</summary>
public sealed class ValueProtectionOptionsTests : StoreTestBase<FullyProtectedStoreFactory<InMemoryStoreFactory>>
{
    private const string ProtectedPrefix = "ev1:";

    [Fact]
    public async Task The_inner_store_keeps_opaque_finite_numbers_and_the_vectors_come_back_exactly()
    {
        var store = await OpenStoreAsync();
        await WriteAsync(store, Doc("a", ["one", "two", "three"]));
        // Also what a store may refuse: the numbers it gets are always finite.
        // None of these is an exact integer: the packed cipher text below is always an integer (0 to 2^24-1), so an integer-valued
        // plaintext entry could coincidentally recur in it (observed once on CI: 546 / 7f == 78f landed on a random packed byte).
        float[][] vectors =
        [
            [1.25f, -2.5f, float.Epsilon], [float.NaN, float.PositiveInfinity, -0f], [.. Enumerable.Range(0, 1_024).Select(i => i / 7f + 0.5f)]
        ];
        await KnownVectors.EmbedAsync(store, CollectionA, Model, vectors);

        await using var plain = await OpenPlainAsync();
        var stored = (await plain.ReadVectorsAsync(CollectionA, Model, null, 10, Ct)).Items;
        Assert.Equal(3, stored.Count);
        for (var i = 0; i < vectors.Length; i++)
        {
            Assert.All(stored[i].Vector.ToArray(), value => Assert.True(float.IsFinite(value)));
            Assert.InRange(stored[i].Vector.Length, vectors[i].Length + 1, vectors[i].Length * 4 / 3 + 12);
            // The first number is the length; the others look random.
            Assert.Empty(stored[i].Vector.ToArray().Skip(1).Intersect(vectors[i].Where(value => value != 0)));
        }

        var paged = (await store.ReadVectorsAsync(CollectionA, Model, null, 10, Ct)).Items;
        var byId = await store.GetVectorsAsync(CollectionA, Model, [.. paged.Select(vector => vector.ChunkId)], Ct);
        var loaded = new List<StoredVector>();
        await foreach (var vector in store.LoadVectorsAsync(CollectionA, Model, Ct))
        {
            loaded.Add(vector);
        }
        foreach (var read in new[] { paged, byId, loaded })
        {
            Assert.Equal(vectors.Select(Bits), read.Select(vector => Bits(vector.Vector.ToArray())));
        }
    }

    [Fact]
    public async Task Equal_vectors_have_different_cipher_texts_and_a_vector_of_another_model_is_refused()
    {
        var store = await OpenStoreAsync();
        await WriteAsync(store, Doc("a", ["one", "two"]));
        await KnownVectors.EmbedAsync(store, CollectionA, Model, [1, 2, 3], [1, 2, 3]);
        await using var plain = await OpenPlainAsync();
        var stored = (await plain.ReadVectorsAsync(CollectionA, Model, null, 10, Ct)).Items;
        Assert.NotEqual(stored[0].Vector.ToArray(), stored[1].Vector.ToArray());

        // The cipher text belongs to its model: somebody who can write to the store cannot pass it off as one of another model.
        await plain.StoreEmbeddingsAsync(CollectionA, "other", [new ChunkEmbedding(stored[0].ChunkId, stored[0].Vector)], Ct);
        await AssertUnreadableAsync(async () => await store.ReadVectorsAsync(CollectionA, "other", null, 10, Ct));
    }

    [Theory]
    [InlineData("changed")]
    [InlineData("shorter")]
    [InlineData("plain")]
    [InlineData("nan")]
    [InlineData("fraction")]
    public async Task A_damaged_or_plain_vector_is_an_error_not_a_wrong_vector(string damage)
    {
        var store = await OpenStoreAsync();
        await WriteAsync(store, Doc("a", "one"));
        await EmbedAllAsync(store);
        await using var plain = await OpenPlainAsync();
        var stored = Assert.Single((await plain.ReadVectorsAsync(CollectionA, Model, null, 10, Ct)).Items);
        var numbers = stored.Vector.ToArray();
        switch (damage)
        {
            case "changed":
                numbers[8] = numbers[8] == 5 ? 6 : 5;
                break;
            case "shorter":
                numbers = numbers[..^1];
                break;
            case "plain":
                numbers = Vector(1);
                break;
            case "nan":
                numbers[8] = float.NaN;
                break;
            default:
                numbers[0] += 0.5f;
                break;
        }
        await plain.StoreEmbeddingsAsync(CollectionA, Model, [new ChunkEmbedding(stored.ChunkId, numbers)], Ct);
        await AssertUnreadableAsync(async () => await store.GetVectorsAsync(CollectionA, Model, [stored.ChunkId], Ct));
        using var index = new InMemoryVectorIndex(store, CollectionA, Model);
        await AssertUnreadableAsync(async () => await index.SearchAsync(Vector(1), 5, cancellationToken: Ct));
    }

    [Fact]
    public async Task Vector_search_ranks_as_without_protection()
    {
        var store = await OpenStoreAsync();
        await using var plain = Factory.Inner.Create("unprotected");
        await plain.OpenAsync(cancellationToken: Ct);
        foreach (var target in new[] { store, plain })
        {
            await WriteAsync(target, [.. Enumerable.Range(0, 60).Select(i => Doc($"doc {i}", $"text {i}"))]);
            await EmbedAllAsync(target);
        }
        Assert.False(store.Capabilities.IsCallable(StoreFeature.VectorSearch));
        await Assert.ThrowsAsync<StoreFeatureNotSupportedException>(async () =>
            await store.SearchVectorsAsync(new VectorQuery(Model, Vector(7), 5, new SearchFilter([CollectionA])), Ct));
        using var index = new InMemoryVectorIndex(store, CollectionA, Model);
        using var expected = new InMemoryVectorIndex(plain, CollectionA, Model);
        for (var seed = 0; seed < 5; seed++)
        {
            Assert.Equal(await expected.SearchAsync(Vector(seed), 10, cancellationToken: Ct), await index.SearchAsync(Vector(seed), 10, cancellationToken: Ct));
        }
    }

    [Fact]
    public async Task Meta_values_are_protected_and_belong_to_their_name()
    {
        var store = await OpenStoreAsync();
        await store.SetMetaAsync("checkpoint", "documents/quokka.md", Ct);
        await WriteAsync(store, Doc("a", "one"));
        await using var plain = await OpenPlainAsync();
        var stored = await plain.GetMetaAsync("checkpoint", Ct);
        Assert.StartsWith(ProtectedPrefix, stored, StringComparison.Ordinal);
        Assert.Equal("documents/quokka.md", await store.GetMetaAsync("checkpoint", Ct));

        await plain.SetMetaAsync("other", stored, Ct);
        await AssertUnreadableAsync(async () => await store.GetMetaAsync("other", Ct));
        await plain.SetMetaAsync("other", "plain", Ct);
        await AssertUnreadableAsync(async () => await store.GetMetaAsync("other", Ct));
        await store.SetMetaAsync("checkpoint", null, Ct);
        Assert.Null(await store.GetMetaAsync("checkpoint", Ct));
        // The inner store's own default counts with it.
        Assert.Equal(await plain.GetGenerationAsync(CollectionA, Ct), await store.GetGenerationAsync(CollectionA, Ct));
        Assert.True(await store.GetGenerationAsync(CollectionA, Ct) > 0);
    }

    [Fact]
    public async Task Document_keys_are_protected_and_every_operation_takes_the_plain_key()
    {
        var store = await OpenStoreAsync();
        var longKey = new string('\u4E2D', DocumentKey.MaxLength);
        var result = await store.UpsertDocumentsAsync([Doc("first", "apple"), Doc("second", "apple pear"), Doc(longKey, "plum")], Ct);
        Assert.Equal(3, result.Written);
        await using (var plain = await OpenPlainAsync())
        {
            Assert.All(
                await plain.GetDocumentStatesAsync(CollectionA, SourceA, Ct),
                state => Assert.StartsWith(ProtectedPrefix, state.Key, StringComparison.Ordinal));
        }

        Assert.Equal(["first", "second", longKey], (await store.GetDocumentStatesAsync(CollectionA, SourceA, Ct)).Select(state => state.Key));
        Assert.Equal("first", (await store.FindDocumentAsync(CollectionA, SourceA, "first", Ct))!.Key);
        Assert.Equal(longKey, (await store.FindDocumentAsync(CollectionA, SourceA, longKey, Ct))!.Key);
        Assert.Equal(1, await store.UpdateRevisionsAsync(CollectionA, [new RevisionUpdate(SourceA, "second", "new")], Ct));
        Assert.Equal("new", (await store.FindDocumentAsync(CollectionA, SourceA, "second", Ct))!.ChangeToken);
        var hits = await store.KeywordSearchAsync(new KeywordQuery("pear", ["pear"], new SearchFilter([CollectionA])), Ct);
        Assert.Equal("second", Assert.Single(hits).DocumentKey);

        var run = await store.BeginRunAsync(CollectionA, SourceA, Ct);
        await store.MarkSeenAsync(run, ["first", longKey], Ct);
        Assert.Equal(1, await store.RemoveUnseenAsync(run, Ct));
        Assert.Null(await store.FindDocumentAsync(CollectionA, SourceA, "second", Ct));
        Assert.Equal(1, await store.DeleteDocumentsAsync(CollectionA, SourceA, ["first", "unknown"], Ct));
        Assert.Equal([longKey], (await store.GetDocumentStatesAsync(CollectionA, SourceA, Ct)).Select(state => state.Key));

        // A rejection names the plain key.
        static async IAsyncEnumerable<DocumentChunk> Wrong()
        {
            await Task.Yield();
            yield return new DocumentChunk(1, "b");
            yield return new DocumentChunk(0, "a");
        }
        var rejected = await store.UpsertStreamedDocumentAsync(Doc("streamed") with { Chunks = [] }, Wrong(), Ct);
        Assert.Equal("streamed", Assert.Single(rejected.Rejected).Key);
    }

    [Fact]
    public async Task Other_options_or_another_key_fail_at_open_with_their_own_code()
    {
        await (await OpenStoreAsync()).DisposeAsync();
        foreach (var options in new[]
        {
            ValueProtectionOptions.Default, FullyProtectedStoreFactory<InMemoryStoreFactory>.Everything with { ProtectVectors = false },
            FullyProtectedStoreFactory<InMemoryStoreFactory>.Everything with { ProtectMetaValues = false },
            FullyProtectedStoreFactory<InMemoryStoreFactory>.Everything with { ProtectDocumentKeys = false },
        })
        {
            await using var other = Factory.Create("main", Factory.Codec, options);
            Assert.Equal(EngineMessageCodes.StoreProtectionMismatch, await OpenErrorAsync(other));
            Assert.False(other.IsOpen);
        }
        using var otherCodec = new AesGcmStoreValueCodec(ProtectedStoreFactory<InMemoryStoreFactory>.OtherKey);
        await using var otherKey = Factory.Create("main", otherCodec);
        Assert.Equal(EngineMessageCodes.StoreKeyMismatch, await OpenErrorAsync(otherKey));

        // A store made without options is the one of an engine that has none, and is refused with options.
        await using (var without = Factory.Create("without", Factory.Codec, ValueProtectionOptions.Default))
        {
            await without.OpenAsync(cancellationToken: Ct);
        }
        await using var with = Factory.Create("without");
        Assert.Equal(EngineMessageCodes.StoreProtectionMismatch, await OpenErrorAsync(with));
    }

    [Fact]
    public async Task A_codec_that_does_not_know_contexts_still_works()
    {
        await using var store = Factory.Create("old-codec", new OldCodec(Factory.Codec), FullyProtectedStoreFactory<InMemoryStoreFactory>.Everything);
        await store.OpenAsync(cancellationToken: Ct);
        await store.SetMetaAsync("name", "value", Ct);
        await WriteAsync(store, Doc("a", "one"));
        await KnownVectors.EmbedAsync(store, CollectionA, Model, [1, 2]);
        Assert.Equal("value", await store.GetMetaAsync("name", Ct));
        Assert.Equal("a", (await store.FindDocumentAsync(CollectionA, SourceA, "a", Ct))!.Key);
        var vectors = await store.ReadVectorsAsync(CollectionA, Model, null, 10, Ct);
        Assert.Equal([1f, 2f], Assert.Single(vectors.Items).Vector.ToArray());
    }

    [Fact]
    public void The_codec_binds_the_context()
    {
        using var codec = new AesGcmStoreValueCodec(ProtectedStoreFactory<InMemoryStoreFactory>.TestKey);
        byte[] value = [1, 2, 3];
        var first = codec.Protect(value, deterministic: true, "a");
        Assert.Equal(first, codec.Protect(value, deterministic: true, "a"));
        Assert.NotEqual(first, codec.Protect(value, deterministic: true, "b"));
        Assert.NotEqual(codec.Protect(value, deterministic: false, "a"), codec.Protect(value, deterministic: false, "a"));
        Assert.Equal(value, codec.Unprotect(first, "a"));
        Assert.ThrowsAny<CryptographicException>(() => codec.Unprotect(first, "b"));
        // A value with a context and one without are two formats.
        Assert.Throws<ArgumentException>(() => codec.Unprotect(first));
        Assert.Throws<ArgumentException>(() => codec.Unprotect(codec.Protect(value, deterministic: true), "a"));
        // The border between context and value counts for the nonce.
        Assert.NotEqual(
            codec.Protect("bc"u8, deterministic: true, "a").AsSpan(1, 12).ToArray(), codec.Protect("c"u8, deterministic: true, "ab").AsSpan(1, 12).ToArray());
    }

    private async Task<IndexStoreBase> OpenPlainAsync()
    {
        var plain = Factory.Inner.Create("main");
        await plain.OpenAsync(cancellationToken: Ct);
        return plain;
    }

    private static int[] Bits(float[] vector) => [.. vector.Select(BitConverter.SingleToInt32Bits)];

    private static async Task AssertUnreadableAsync(Func<Task> read) =>
        Assert.Equal(EngineMessageCodes.StoreValueUnreadable, (await Assert.ThrowsAsync<StoreUnavailableException>(read)).ErrorCode);

    private static async Task<string> OpenErrorAsync(IndexStoreBase store) =>
        (await Assert.ThrowsAsync<StoreUnavailableException>(async () => await store.OpenAsync(cancellationToken: Ct))).ErrorCode;

    [Fact]
    public async Task Equal_titles_and_headings_give_different_cipher_texts_when_they_are_randomized()
    {
        var options = new ValueProtectionOptions { RandomizeTitlesAndHeadings = true };
        await using var store = Factory.Create("random", Factory.Codec, options);
        await store.OpenAsync(cancellationToken: Ct);
        static IndexDocument Titled(string key) => Doc(key) with
        {
            Title = "Same title",
            Chunks =
            [
                new DocumentChunk(0, "one") { HeadingPath = ["Same heading"], Lines = new LineRange(1, 2) },
                new DocumentChunk(1, "two") { HeadingPath = ["Same heading", "Below"], Lines = new LineRange(3, 4) },
                new DocumentChunk(2, "three") { HeadingPath = ["Same heading"], Lines = new LineRange(5, 6) },
            ],
        };
        await WriteAsync(store, Titled("a"), Titled("b"));

        await using var plain = Factory.Inner.Create("random");
        await plain.OpenAsync(StoreOpenMode.ReadOnly, cancellationToken: Ct);
        var first = (await plain.FindDocumentAsync(CollectionA, SourceA, "a", Ct))!;
        var second = (await plain.FindDocumentAsync(CollectionA, SourceA, "b", Ct))!;
        Assert.NotEqual(first.Title, second.Title);
        var headings = new List<string>();
        foreach (var document in new[] { first, second })
        {
            headings.AddRange((await ChunksOfAsync(plain, document.Id)).Select(chunk => chunk.HeadingPath![0]));
        }
        Assert.Equal(6, headings.Distinct(StringComparer.Ordinal).Count());

        // The same title written again is another cipher text again.
        await WriteAsync(store, Titled("a"));
        Assert.NotEqual(first.Title, (await plain.FindDocumentAsync(CollectionA, SourceA, "a", Ct))!.Title);

        var read = (await store.FindDocumentAsync(CollectionA, SourceA, "a", Ct))!;
        Assert.Equal("Same title", read.Title);
        Assert.Equal(["Same heading"], (await ChunksOfAsync(store, read.Id))[0].HeadingPath);
        var sections = await store.GetSectionsAsync(read.Id, Ct);
        Assert.Equal(["Same heading", "Same heading>Below"], sections.Select(section => string.Join('>', section.HeadingPath)));
        Assert.Equal(new LineRange(1, 6), sections[0].Lines);

        await using var without = Factory.Create("random", Factory.Codec, ValueProtectionOptions.Default);
        Assert.Equal(EngineMessageCodes.StoreProtectionMismatch, await OpenErrorAsync(without));
    }

    /// <summary>A codec written before contexts existed: it has only the members without one.</summary>
    private sealed class OldCodec(IStoreValueCodec codec) : IStoreValueCodec
    {
        public byte[] Protect(ReadOnlySpan<byte> value, bool deterministic) => codec.Protect(value, deterministic);

        public byte[] Unprotect(ReadOnlySpan<byte> protectedValue) => codec.Unprotect(protectedValue);

        public byte[] KeywordToken(ReadOnlySpan<byte> word) => codec.KeywordToken(word);
    }
}
