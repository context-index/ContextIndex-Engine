// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Store.PostgreSql.Tests;

/// <summary>
/// Several collections of one schema: the write lock and the keyword-ranking totals (<c>corpus_2</c>) are per collection, not shared by
/// the whole schema.
/// </summary>
public sealed class PostgreSqlCollectionGranularityTests : IAsyncDisposable
{
    private static readonly Guid Source = Guid.Parse("f3b9e9a1-6b7a-4d9c-9b3a-9e9d9a2b6c01");
    private readonly PostgreSqlStoreFactory _factory = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Corpus_totals_of_one_collection_are_not_moved_by_writes_or_deletes_of_another_in_the_same_schema()
    {
        await using var store = await OpenAsync("totals");
        await store.UpsertDocumentsAsync([Document("a", "one", "word word word"), Document("a", "two", "more words here")], Ct);
        await store.UpsertDocumentsAsync([Document("b", "one", "a single word")], Ct);

        var (aChunks, aWords) = await TotalsAsync("totals", "a");
        var (bChunks, bWords) = await TotalsAsync("totals", "b");
        Assert.Equal((2L, 6L), (aChunks, aWords));
        Assert.Equal((1L, 3L), (bChunks, bWords));

        // Deleting every document of "a" must leave "b" exactly as it was.
        await store.DeleteCollectionAsync("a", Ct);
        Assert.Equal((0L, 0L), await TotalsAsync("totals", "a"));
        Assert.Equal((1L, 3L), await TotalsAsync("totals", "b"));
    }

    [Fact]
    public async Task A_write_to_one_collection_does_not_wait_for_another_collection_of_the_same_schema()
    {
        await using var first = await OpenAsync("parallel");
        await using var second = new PostgreSqlIndexStore(PostgreSqlTestServer.DataSource, _factory.SchemaOf("parallel"))
        {
            WriteLockTimeout = TimeSpan.FromMilliseconds(200),
        };
        await second.OpenAsync(cancellationToken: Ct);
        var written = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async IAsyncEnumerable<DocumentChunk> Chunks()
        {
            yield return new DocumentChunk(0, "first");
            written.SetResult();
            await release.Task;
            yield return new DocumentChunk(1, "second");
        }
        // Holds the write lock of collection "a" for as long as the stream is open.
        var streaming = first.UpsertStreamedDocumentAsync(Document("a", "long", "") with { Chunks = [] }, Chunks(), Ct).AsTask();
        await written.Task.WaitAsync(Ct);
        try
        {
            // A write to collection "b" of the same schema must not wait for it, unlike a second writer of the same collection
            // (PostgreSqlIndexStoreTests.A_write_waits_for_another_one_only_as_long_as_allowed).
            await second.UpsertDocumentsAsync([Document("b", "other", "text")], Ct).AsTask().WaitAsync(TimeSpan.FromSeconds(5), Ct);
        }
        finally
        {
            release.SetResult();
        }
        Assert.Equal(1, (await streaming).Written);
        Assert.NotNull(await second.FindDocumentAsync("b", Source, "other", Ct));
    }

    private async Task<PostgreSqlIndexStore> OpenAsync(string storage)
    {
        var store = (PostgreSqlIndexStore)_factory.Create(storage);
        await store.OpenAsync(cancellationToken: Ct);
        return store;
    }

    private async Task<(long Chunks, long Words)> TotalsAsync(string storage, string collectionId)
    {
        await using var command = PostgreSqlTestServer.DataSource.CreateCommand(
            $"SELECT chunks, words FROM {_factory.SchemaOf(storage)}.corpus_2 WHERE collection_id = $1");
        command.Parameters.AddWithValue(collectionId);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        return await reader.ReadAsync(Ct) ? (reader.GetInt64(0), reader.GetInt64(1)) : (0, 0);
    }

    private static IndexDocument Document(string collectionId, string key, string text) => new()
    {
        CollectionId = collectionId,
        SourceId = Source,
        Key = key,
        Kind = DocumentKind.Text,
        ContentHash = ContentHash.Compute(key + text),
        Chunks = [new DocumentChunk(0, text)],
    };

    public async ValueTask DisposeAsync() => await _factory.DisposeAsync();
}
