// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using ContextIndex.Engine.Embeddings;
using ContextIndex.Engine.Storage;
using ContextIndex.Engine.Testing;

namespace ContextIndex.Engine.Store.Sqlite.Tests;

/// <summary>What the manifest of a signed edition says about its embedding models and its parts.</summary>
[RequiresNative("SQLite")]
public sealed class EditionManifestTests : IAsyncDisposable
{
    private readonly EditionFixture _fixture = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private Task<EditionVerification> VerifyAsync(string path) =>
        EditionVerifier.VerifyAsync(path, [_fixture.Trusted], cancellationToken: Ct);

    [Fact]
    public async Task The_manifest_names_the_embedding_models_and_their_revisions()
    {
        var first = new VectorSpace("intfloat/multilingual-e5-small", "761b726d", 4, EmbeddingPooling.Mean, EmbeddingNormalization.L2);
        var second = new VectorSpace("BAAI/bge-m3", "5617a9f6", 2, EmbeddingPooling.Cls, EmbeddingNormalization.L2);
        await using var store = await _fixture.CreateStoreAsync("source");
        // The fixture has vectors of a name of its own, "m".
        var chunks = (await store.GetPendingEmbeddingsPageAsync("c", first.Id, null, 100, Ct)).Items;
        await store.StoreEmbeddingsAsync(
            "c", first.Id, [.. chunks.Select(chunk => new ChunkEmbedding(chunk.ChunkId, new float[] { 0, 1, 0, 0 }))], Ct);
        await store.UpsertDocumentsAsync([EditionFixture.Document("z", "zeta") with { CollectionId = "d" }], Ct);
        var other = (await store.GetPendingEmbeddingsPageAsync("d", second.Id, null, 100, Ct)).Items;
        await store.StoreEmbeddingsAsync("d", second.Id, [new ChunkEmbedding(other[0].ChunkId, new float[] { 1, 0 })], Ct);
        var path = _fixture.EditionPath("models");
        await store.SealSignedAsync(path, _fixture.Signing(), Ct);

        var result = await VerifyAsync(path);

        Assert.Equal((EditionStatus.Valid, null), (result.Status, result.Detail));
        var models = result.Manifest!.EmbeddingModels!;
        Assert.Equal(
            [(second.Id, 2, 1L, "d"), (first.Id, 4, 2L, "c"), ("m", 4, 2L, "c")],
            models.Select(model => (model.Id, model.Dimensions, model.Vectors, string.Join(',', model.Collections))));
        Assert.Equal([second, first, null], models.Select(model => model.Space));
        Assert.Equal(("intfloat/multilingual-e5-small", "761b726d"), (models[1].Space!.ModelId, models[1].Space!.Revision));
        Assert.Equal(result.Manifest.Vectors, models.Sum(model => model.Vectors));
    }

    [Fact]
    public async Task Every_part_has_a_hash_and_a_size_and_the_manifest_is_measured_by_the_verifier()
    {
        var path = await _fixture.SignAsync("parts");
        var result = await VerifyAsync(path);

        var parts = result.Manifest!.Parts!;
        Assert.Equal(
            ["schema", "metadata", "documents", "keyword-index", "vectors", "graph", "statistics"],
            parts.Select(part => part.Role).Where(role => role != "statistics").Append("statistics"));
        Assert.Equal(result.Manifest.SchemaHash, parts[0].Sha256);
        Assert.All(parts, part => Assert.True(part.Sha256.Length == 64 && part.SizeBytes > 0, part.Role));
        Assert.Empty(result.ChangedParts);
        var manifest = await ManifestAsync(path);
        Assert.Equal(
            (Convert.ToHexStringLower(SHA256.HashData(manifest)), (long)manifest.Length), (result.ManifestSha256, result.ManifestSizeBytes!.Value));
    }

    [Theory]
    [InlineData("UPDATE chunks SET text = text || ' changed' WHERE id = (SELECT MIN(id) FROM chunks);", "documents")]
    // Two vectors change places: every value is one that was signed.
    [InlineData(
        "CREATE TEMP TABLE kept AS SELECT chunk_id, vector FROM embeddings;"
        + "UPDATE embeddings SET vector = (SELECT vector FROM kept WHERE kept.chunk_id <> embeddings.chunk_id);", "vectors")]
    [InlineData("INSERT INTO graph_nodes(collection_id, node_id, kind, label) VALUES('c', 'x', 'class', 'X');", "graph")]
    [InlineData("UPDATE meta SET value = 'other' WHERE key = 'host';", "metadata")]
    public async Task The_part_that_was_changed_is_named(string sql, string role)
    {
        var path = await _fixture.SignAsync("changed " + role);
        await EditionFixture.ExecuteAsync(path, sql);

        var result = await VerifyAsync(path);

        Assert.Equal(EditionStatus.ContentChanged, result.Status);
        Assert.Equal([role], result.ChangedParts);
        Assert.Null(result.ManifestSha256);
    }

    [Theory]
    [InlineData("sha256")]
    [InlineData("sizeBytes")]
    [InlineData("missing")]
    public async Task A_part_that_does_not_fit_is_found_although_the_hash_of_the_whole_content_fits(string what)
    {
        var path = await _fixture.SignAsync("wrong " + what);
        // Signed with the key of the publisher, with the content hash untouched: only the comparison of the parts can find it.
        await SignAgainAsync(path, manifest =>
        {
            var parts = manifest["parts"]!.AsArray();
            var vectors = parts.Single(part => part!["role"]!.GetValue<string>() == "vectors")!.AsObject();
            switch (what)
            {
                case "sha256":
                    vectors["sha256"] = new string('0', 64);
                    break;
                case "sizeBytes":
                    vectors["sizeBytes"] = 1;
                    break;
                default:
                    parts.Remove(vectors);
                    break;
            }
        });

        var result = await VerifyAsync(path);

        Assert.Equal((EditionStatus.ContentChanged, "The parts are not those that were signed."), (result.Status, result.Detail));
        Assert.Equal(["vectors"], result.ChangedParts);
    }

    [Fact]
    public async Task A_manifest_without_models_and_parts_is_still_valid()
    {
        var path = await _fixture.SignAsync("earlier");
        // What an earlier engine signed.
        await SignAgainAsync(path, manifest =>
        {
            Assert.True(manifest.Remove("embeddingModels"));
            Assert.True(manifest.Remove("parts"));
        });

        var result = await VerifyAsync(path);

        Assert.Equal((EditionStatus.Valid, null), (result.Status, result.Detail));
        Assert.Null(result.Manifest!.EmbeddingModels);
        Assert.Null(result.Manifest.Parts);
        Assert.Empty(result.ChangedParts);
    }

    [Theory]
    [InlineData("parts")]
    [InlineData("embeddingModels")]
    public async Task A_manifest_with_an_empty_entry_cannot_be_read(string list)
    {
        var path = await _fixture.SignAsync("null " + list);
        await SignAgainAsync(path, manifest => manifest[list]!.AsArray().Add(null));
        Assert.Equal(EditionStatus.SignatureInvalid, (await VerifyAsync(path)).Status);
    }

    private static async Task<byte[]> ManifestAsync(string path)
    {
        await using var connection = await EditionFixture.OpenAsync(path);
        var rows = await EditionFixture.ReadAsync(connection, "SELECT manifest FROM edition_manifest;");
        return Convert.FromHexString(rows[0][0]);
    }

    private async Task SignAgainAsync(string path, Action<JsonObject> change)
    {
        var manifest = JsonNode.Parse(await ManifestAsync(path))!.AsObject();
        change(manifest);
        var bytes = Encoding.UTF8.GetBytes(manifest.ToJsonString());
        var signature = await new EcdsaEditionSigner(_fixture.Key).SignAsync(EditionManifestFormat.SignedBytes(bytes), Ct);
        await EditionFixture.ExecuteAsync(path, "UPDATE edition_manifest SET manifest = @manifest, signature = @signature;",
            ("@manifest", bytes), ("@signature", signature.ToArray()));
    }

    public ValueTask DisposeAsync() => _fixture.DisposeAsync();
}
