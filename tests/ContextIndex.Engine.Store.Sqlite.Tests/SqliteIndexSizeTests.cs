// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Globalization;
using System.Text;
using ContextIndex.Engine.Storage;
using ContextIndex.Engine.Testing;
using ContextIndex.Engine.Text;
using Microsoft.Data.Sqlite;

namespace ContextIndex.Engine.Store.Sqlite.Tests;

/// <summary>
/// The room an index takes, and what the compact layout must not change. "Earlier" is an index written by the published package
/// 0.1.0-preview.3: it keeps its layout, so the same content is written to it as to a new file.
/// </summary>
[RequiresNative("SQLite")]
public sealed class SqliteIndexSizeTests : IAsyncDisposable
{
    private const string Collection = "size";
    private const string Model = "example/embedding-model|1|384|Mean|L2";
    private const int Documents = 150;
    private static readonly Guid Source = Guid.Parse("7f3c1f0a-2d55-4c43-8a59-0b6a5d7e9c11");
    private readonly SqliteStoreFactory _factory = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // A vector of 1,024 numbers is larger than a page in either layout, so only the text is stored more compactly there.
    [Theory]
    [InlineData(384, 0.65)]
    [InlineData(768, 0.85)]
    [InlineData(1024, 0.90)]
    public async Task A_new_index_is_smaller_than_one_of_the_earlier_layout(int dimensions, double atMost)
    {
        var earlier = await WriteAsync(await EarlierLayoutAsync("earlier"), dimensions, StoreUpgradePolicy.NoUpgrades);
        var compact = await WriteAsync(_factory.PathOf("compact"), dimensions);

        var ratio = (double)compact.Bytes / earlier.Bytes;
        TestContext.Current.TestOutputHelper?.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"{dimensions} dimensions, {compact.Chunks} passages, {compact.TextBytes:N0} bytes of text: earlier layout {earlier.Bytes:N0} bytes, compact {compact.Bytes:N0} bytes, ratio {ratio:F3}"));
        Assert.Equal(earlier.Chunks, compact.Chunks);
        Assert.True(ratio <= atMost, string.Create(CultureInfo.InvariantCulture, $"{compact.Bytes} of {earlier.Bytes} bytes: {ratio:F3}"));
    }

    [Fact]
    public async Task Both_layouts_find_the_same_passages_with_the_same_scores_after_changes_and_deletions()
    {
        var paths = new[] { await EarlierLayoutAsync("earlier"), _factory.PathOf("compact") };
        var results = new List<string>[2];
        for (var i = 0; i < paths.Length; i++)
        {
            // The first file keeps the earlier layout only for a store that may not upgrade it.
            var policy = i == 0 ? StoreUpgradePolicy.NoUpgrades : StoreUpgradePolicy.AllowUpgrades;
            await WriteAsync(paths[i], dimensions: 8, policy);
            await using var store = new SqliteIndexStore(paths[i]);
            await store.OpenAsync(policy: policy, cancellationToken: Ct);
            // Other text for some documents, without search text for one, and others gone.
            var random = new Random(11);
            await store.UpsertDocumentsAsync([.. Enumerable.Range(0, 30).Select(d => Document(d, Text(random)))], Ct);
            await store.UpsertDocumentsAsync(
                [Document(30, "w1 w2") with { Chunks = [new DocumentChunk(0, "w1 w2 only the text"), new DocumentChunk(1, "w3", "w3 w4")] }], Ct);
            await store.DeleteDocumentsAsync(Collection, Source, [.. Enumerable.Range(40, 60).Select(Key)], Ct);

            results[i] = [];
            foreach (var term in new[] { "w1", "w2", "w3", "w40", "w700", "only", "title" })
            {
                var hits = await store.KeywordSearchAsync(new KeywordQuery(term, [term], new SearchFilter([Collection])) { Limit = 50 }, Ct);
                var passages = await store.GetChunksAsync([.. hits.Select(hit => hit.ChunkId)], Ct);
                results[i].AddRange(hits.Zip(passages, (hit, passage) => string.Create(CultureInfo.InvariantCulture,
                    $"{term} {hit.DocumentKey} {passage.Ordinal} {hit.Score:R}")));
            }
        }

        Assert.NotEmpty(results[0]);
        Assert.Equal(results[0], results[1]);
        // FTS5 compares every entry of the keyword index with the text it reads through the view.
        await ExecuteAsync(paths[1], "INSERT INTO chunks_fts(chunks_fts, rank) VALUES('integrity-check', 1);");
    }

    public ValueTask DisposeAsync() => _factory.DisposeAsync();

    // ---------------------------------------------------------------- helpers

    /// <summary>A copy of the index of preview.3 without its two documents.</summary>
    private async Task<string> EarlierLayoutAsync(string name)
    {
        var path = _factory.PathOf(name);
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Preview3", "index.db"), path);
        File.SetAttributes(path, FileAttributes.Normal);
        await using var store = new SqliteIndexStore(path);
        await store.OpenAsync(policy: StoreUpgradePolicy.NoUpgrades, cancellationToken: Ct);
        await store.DeleteCollectionAsync("c", Ct);
        return path;
    }

    /// <summary>The same generated documents, cut and prepared as the index pipeline does it, each passage with a vector.</summary>
    private static async Task<(long Bytes, int Chunks, long TextBytes)> WriteAsync(
        string path, int dimensions, StoreUpgradePolicy policy = StoreUpgradePolicy.AllowUpgrades)
    {
        var chunks = 0;
        var textBytes = 0L;
        var random = new Random(7);
        await using (var store = new SqliteIndexStore(path))
        {
            await store.OpenAsync(policy: policy, cancellationToken: Ct);
            var documents = Enumerable.Range(0, Documents).Select(d => Document(d, Text(random))).ToList();
            await store.UpsertDocumentsAsync(documents, Ct);
            chunks = documents.Sum(document => document.Chunks.Count);
            textBytes = documents.Sum(document => document.Chunks.Sum(chunk => (long)Encoding.UTF8.GetByteCount(chunk.Text)));
            long? cursor = null;
            do
            {
                var page = await store.GetPendingEmbeddingsPageAsync(Collection, Model, cursor, 500, Ct);
                await store.StoreEmbeddingsAsync(
                    Collection, Model, [.. page.Items.Select(item => new ChunkEmbedding(item.ChunkId, Vector(random, dimensions)))], Ct);
                cursor = page.NextCursor;
            }
            while (cursor is not null);
        }
        // The last connection has closed, so the log is in the file.
        var log = new FileInfo(path + "-wal");
        return (new FileInfo(path).Length + (log.Exists ? log.Length : 0), chunks, textBytes);
    }

    private static string Key(int document) => string.Create(CultureInfo.InvariantCulture, $"folder/document-{document}.md");

    private static IndexDocument Document(int number, string text)
    {
        var title = string.Create(CultureInfo.InvariantCulture, $"title of document {number}");
        return new IndexDocument
        {
            CollectionId = Collection,
            SourceId = Source,
            Key = Key(number),
            Kind = DocumentKind.Text,
            ContentHash = ContentHash.Compute(text),
            Title = title,
            Chunks = [.. ChunkSearchText.Apply(TextChunker.Chunk(text), title, Key(number))],
        };
    }

    /// <summary>About 7,000 characters of paragraphs of made-up words; some are far more frequent than others.</summary>
    private static string Text(Random random)
    {
        var text = new StringBuilder();
        while (text.Length < 7_000)
        {
            for (var words = random.Next(20, 90); words > 0; words--)
            {
                var number = (int)(Math.Pow(random.NextDouble(), 3) * 3_000);
                text.Append('w').Append(number.ToString(CultureInfo.InvariantCulture)).Append(words % 12 == 0 ? ". " : " ");
            }
            text.Append("\n\n");
        }
        return text.ToString();
    }

    private static float[] Vector(Random random, int dimensions) =>
        [.. Enumerable.Range(0, dimensions).Select(_ => (float)(random.NextDouble() - 0.5))];

    private static async Task ExecuteAsync(string path, string sql)
    {
        await using var connection = new SqliteConnection($"Data Source={path};Pooling=False");
        await connection.OpenAsync(Ct);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(Ct);
    }
}
