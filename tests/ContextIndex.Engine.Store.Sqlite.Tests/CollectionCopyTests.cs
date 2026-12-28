// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Storage;
using ContextIndex.Engine.Stores;
using ContextIndex.Engine.Testing;

namespace ContextIndex.Engine.Store.Sqlite.Tests;

/// <summary><see cref="CollectionCopy"/>. The copy from PostgreSQL is in the tests of that store.</summary>
[RequiresNative("SQLite")]
public sealed class CollectionCopyTests : IAsyncDisposable
{
    private readonly EditionFixture _fixture = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_copy_has_the_documents_vectors_and_named_meta_and_can_be_signed()
    {
        await using var source = await _fixture.CreateStoreAsync("source");
        await source.SetMetaAsync("engine.vector-space.c", "space", Ct);
        await using var target = await OpenAsync("target");

        await CollectionCopy.CopyAsync(source, target, ["c", "c"], ["host"], Ct);

        Assert.Equal(await source.GetFormatFingerprintAsync(Ct), await target.GetFormatFingerprintAsync(Ct));
        Assert.Equal("space", await target.GetMetaAsync("engine.vector-space.c", Ct));
        Assert.Equal("value", await target.GetMetaAsync("host", Ct));
        var statistics = await target.GetStatisticsAsync("c", Ct);
        Assert.Equal((2, 2, 2), (statistics.Documents, statistics.Chunks, statistics.Vectors));
        var edition = _fixture.EditionPath("copy");
        await target.SealSignedAsync(edition, _fixture.Signing(), Ct);
        Assert.True((await EditionVerifier.VerifyAsync(edition, [_fixture.Trusted], cancellationToken: Ct)).IsValid);
    }

    [Fact]
    public async Task A_copy_into_documents_or_of_nothing_is_refused_before_the_first_write()
    {
        await using var source = await _fixture.CreateStoreAsync("source");
        await using var target = await OpenAsync("target");

        await Assert.ThrowsAsync<InvalidOperationException>(async () => await CollectionCopy.CopyAsync(source, target, ["c", "none"], null, Ct));
        Assert.Equal(0, (await target.GetStatisticsAsync("c", Ct)).Documents);
        await CollectionCopy.CopyAsync(source, target, ["c"], null, Ct);
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await CollectionCopy.CopyAsync(source, target, ["c"], null, Ct));
        await Assert.ThrowsAsync<ArgumentException>(async () => await CollectionCopy.CopyAsync(source, target, [], null, Ct));
    }

    [Fact]
    public async Task Protected_values_are_copied_only_through_the_decorator()
    {
        using var codec = new AesGcmStoreValueCodec(ProtectedStoreFactory<SqliteStoreFactory>.TestKey);
        await using var source = new ValueProtectingIndexStore(new SqliteIndexStore(_fixture.PathOf("protected")), codec);
        await source.OpenAsync(cancellationToken: Ct);
        await source.UpsertDocumentsAsync([EditionFixture.Document("a", "alpha")], Ct);
        await using var raw = new SqliteIndexStore(_fixture.PathOf("protected"));
        await raw.OpenAsync(StoreOpenMode.ReadOnly, cancellationToken: Ct);
        await using var target = await OpenAsync("target");

        await Assert.ThrowsAsync<InvalidOperationException>(async () => await CollectionCopy.CopyAsync(raw, target, ["c"], null, Ct));
        await CollectionCopy.CopyAsync(source, target, ["c"], null, Ct);

        var document = (await target.ListDocumentsAsync(new DocumentListQuery("c"), Ct)).Items.Single();
        Assert.Equal("alpha", await target.GetDocumentContentAsync(document.Id, Ct));
    }

    public ValueTask DisposeAsync() => _fixture.DisposeAsync();

    private async Task<SqliteIndexStore> OpenAsync(string name)
    {
        var store = new SqliteIndexStore(_fixture.PathOf(name));
        await store.OpenAsync(cancellationToken: Ct);
        return store;
    }
}
