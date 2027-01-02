// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Runtime.CompilerServices;

namespace ContextIndex.Engine.Store.PostgreSql.Tests;

/// <summary>
/// A document's row (its "meta": kind, title, <c>chunk_count</c>) and its chunks (its "content") are written in one transaction, so an
/// interruption between them never leaves one without the other: either both are visible, or neither is.
/// </summary>
public sealed class PostgreSqlWriteAtomicityTests : IAsyncDisposable
{
    private static readonly Guid Source = Guid.Parse("a7c5e3d2-4f6b-4a8e-9c1d-7b2e5f9a3c02");
    private readonly PostgreSqlStoreFactory _factory = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_streamed_write_interrupted_after_its_first_chunk_leaves_neither_the_document_row_nor_any_chunk()
    {
        await using var store = await OpenAsync("atomic");
        using var cancel = new CancellationTokenSource();
        async IAsyncEnumerable<DocumentChunk> InterruptedChunks([EnumeratorCancellation] CancellationToken ct = default)
        {
            // The document row ("meta", with chunk_count written only at the end) already exists in the open transaction here.
            yield return new DocumentChunk(0, "first chunk");
            cancel.Cancel();
            // Simulates a crash before the rest of the content, and before chunk_count and the commit, arrive.
            await Task.Delay(Timeout.Infinite, ct);
            yield return new DocumentChunk(1, "never reached");
        }
        var document = Document("interrupted") with { Chunks = [] };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            async () => await store.UpsertStreamedDocumentAsync(document, InterruptedChunks(), cancel.Token));

        Assert.Null(await store.FindDocumentAsync("c", Source, "interrupted", Ct));
        var schema = _factory.SchemaOf("atomic");
        Assert.Equal(0L, await PostgreSqlStoreFactory.ScalarAsync<long>(
            $"SELECT count(*) FROM {schema}.documents_2 WHERE doc_key = 'interrupted'", Ct));
        Assert.Equal(0L, await PostgreSqlStoreFactory.ScalarAsync<long>(
            $"SELECT count(*) FROM {schema}.chunks_2 c JOIN {schema}.documents_2 d ON d.id = c.document_id WHERE d.doc_key = 'interrupted'",
            Ct));

        // The store still works afterward: the rolled-back write left no lock and no half-written row behind.
        await store.UpsertStreamedDocumentAsync(document, Chunks(), Ct);
        Assert.NotNull(await store.FindDocumentAsync("c", Source, "interrupted", Ct));
    }

    private static async IAsyncEnumerable<DocumentChunk> Chunks()
    {
        yield return new DocumentChunk(0, "first chunk");
        await Task.Yield();
        yield return new DocumentChunk(1, "second chunk");
    }

    private async Task<PostgreSqlIndexStore> OpenAsync(string storage)
    {
        var store = (PostgreSqlIndexStore)_factory.Create(storage);
        await store.OpenAsync(cancellationToken: Ct);
        return store;
    }

    private static IndexDocument Document(string key) => new()
    {
        CollectionId = "c",
        SourceId = Source,
        Key = key,
        Kind = DocumentKind.Text,
        ContentHash = ContentHash.Compute(key),
        Chunks = [new DocumentChunk(0, "text of " + key)],
    };

    public async ValueTask DisposeAsync() => await _factory.DisposeAsync();
}
