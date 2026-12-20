// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Runs;
using ContextIndex.Engine.Storage;
using ContextIndex.Engine.Testing;
using Microsoft.Data.Sqlite;

namespace ContextIndex.Engine.Store.Sqlite.Tests;

/// <summary>
/// Damaged index files and editions from elsewhere: whatever stands in them, every read answers or fails with a coded exception of the engine.
/// </summary>
[RequiresNative("SQLite")]
[Collection(nameof(Robustness))]
public sealed class SqliteRobustnessTests : IAsyncDisposable
{
    private static readonly Guid Source = Guid.Parse("5b0c8f0e-77a1-4d52-9d3e-1c0a9b8f7e01");
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(120);

    private readonly SqliteStoreFactory _factory = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ValueTask DisposeAsync() => _factory.DisposeAsync();

    private static IndexDocument Document(string key, string text) => new()
    {
        CollectionId = "c",
        SourceId = Source,
        Key = key,
        Kind = DocumentKind.Text,
        ContentHash = ContentHash.Compute(text),
        Title = "Title",
        Attributes = new Dictionary<string, string>(StringComparer.Ordinal) { ["a"] = "b" },
        Chunks = [new DocumentChunk(0, text) { HeadingPath = ["One", "Two"], Lines = new LineRange(1, 2), Page = 3 }, new DocumentChunk(1, "second")],
    };

    private async Task<string> CreateAsync(string name)
    {
        await using var store = new SqliteIndexStore(_factory.PathOf(name));
        await store.OpenAsync(cancellationToken: Ct);
        await store.UpsertDocumentsAsync([.. Enumerable.Range(0, 40).Select(i => Document($"k{i}", $"alpha text {i} " + new string('x', 300)))], Ct);
        var pending = (await store.GetPendingEmbeddingsPageAsync("c", "m", null, 100, Ct)).Items;
        await store.StoreEmbeddingsAsync("c", "m", [.. pending.Select((p, i) => new ChunkEmbedding(p.ChunkId, new float[] { 1, i, 0, 0 }))], Ct);
        await store.ReplaceGraphAsync("c", new GraphData([new GraphNode("n", "k", "l") { SourceId = Source }], [new GraphEdge("n", "n", "e")]), Ct);
        return store.DatabasePath;
    }

    /// <summary>Every read of the store, each on its own: a failed one does not hide the next one.</summary>
    private static async Task ReadEverythingAsync(IndexStoreBase store, List<Exception> failures, CancellationToken cancellationToken)
    {
        var filter = new SearchFilter(["c"]);
        Func<Task>[] reads =
        [
            async () => await store.ListDocumentsAsync(new DocumentListQuery("c"), cancellationToken),
            async () => await store.GetDocumentsAsync([1, 2, 3], cancellationToken),
            async () => await store.FindDocumentAsync("c", Source, "k1", cancellationToken),
            async () => await store.GetDocumentStatesAsync("c", Source, cancellationToken),
            async () => await store.GetChunksAsync([1, 2, 3], cancellationToken),
            async () => await store.GetDocumentChunkPageAsync(1, 0, 10, cancellationToken),
            async () => await store.GetSectionsAsync(1, cancellationToken),
            async () => await store.GetDocumentContentAsync(1, cancellationToken),
            async () => await store.KeywordSearchAsync(new KeywordQuery("alpha", ["alpha"], filter), cancellationToken),
            async () => await store.GetPendingEmbeddingsPageAsync("c", "other", null, 100, cancellationToken),
            async () => await store.ReadVectorsAsync("c", "m", null, 100, cancellationToken),
            async () => await store.GetVectorsAsync("c", "m", [1, 2, 3], cancellationToken),
            async () => await store.SearchVectorsAsync(new VectorQuery("m", new float[] { 1, 0, 0, 0 }, 10, filter), cancellationToken),
            async () => await store.GetGenerationAsync("c", cancellationToken),
            async () => await store.GetStatisticsAsync("c", cancellationToken),
            async () => await store.GetGraphAsync("c", cancellationToken),
            async () => await store.GetMetaAsync("host", cancellationToken),
            async () => await store.GetFormatFingerprintAsync(cancellationToken),
            async () =>
            {
                await using var snapshot = await store.BeginReadSnapshotAsync("c", cancellationToken);
                await snapshot.Reader.ListDocumentsAsync(new DocumentListQuery("c"), cancellationToken);
            },
        ];
        foreach (var read in reads)
        {
            try
            {
                await read();
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
            {
                failures.Add(exception);
            }
        }
    }

    private static void ThrowUncoded(List<Exception> failures)
    {
        if ((failures.Find(failure => failure is not IEngineMessageException) ?? failures.FirstOrDefault()) is { } first)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(first);
        }
    }

    private static async Task ExecuteAsync(string path, string sql)
    {
        await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        await connection.OpenAsync(Ct);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(Ct);
    }

    /// <summary>Well-formed files whose values are not what the engine writes.</summary>
    [Theory]
    [InlineData("UPDATE documents SET source_id = 'no id'")]
    [InlineData("UPDATE documents SET source_id = X'00FF'")]
    [InlineData("UPDATE documents SET attributes = 'no json'")]
    [InlineData("UPDATE documents SET attributes = '[1]'")]
    [InlineData("UPDATE documents SET chunk_count = 'many'")]
    [InlineData("UPDATE documents SET chunk_count = 9223372036854775807")]
    [InlineData("UPDATE documents SET doc_key = '' WHERE id = 1")]
    [InlineData("UPDATE chunks SET heading_path = '{'")]
    [InlineData("UPDATE chunks SET heading_path = '[null]'")]
    [InlineData("UPDATE chunks SET heading_path = printf('%.*c', 100000, '[')")]
    [InlineData("UPDATE chunks SET ordinal = -ordinal - 9000000000")]
    [InlineData("UPDATE chunks SET line_start = 9000000000, page = 'x'")]
    [InlineData("UPDATE chunks SET line_start = 9, line_end = 1")]
    [InlineData("UPDATE chunks SET text = X'C328A0A1FF'")]
    [InlineData("UPDATE embeddings SET vector = X'00'")]
    [InlineData("UPDATE embeddings SET vector = X''")]
    [InlineData("UPDATE embeddings SET vector = 'text'")]
    [InlineData("UPDATE embeddings SET vector = 5")]
    [InlineData("UPDATE embeddings SET vector = X'0000C07F0000C07F0000807F000080FF'")]
    [InlineData("UPDATE embeddings SET vector = X'0000803F' WHERE chunk_id > 3")]
    [InlineData("UPDATE embeddings SET dimensions = 2000000000")]
    [InlineData("UPDATE embeddings SET dimensions = 'x'")]
    [InlineData("UPDATE graph_nodes SET source_id = '-'")]
    [InlineData("UPDATE generations SET generation = 'x'")]
    [InlineData("DELETE FROM chunks WHERE id % 2 = 0")]
    [InlineData("DROP TABLE chunks_fts")]
    [InlineData("DROP TABLE embeddings")]
    public async Task Wrong_values_fail_with_a_code(string sql)
    {
        var path = await CreateAsync("values");
        await ExecuteAsync(path, sql + ";");
        var failures = new List<Exception>();
        var result = await HostileInput.MeasureAsync($"sqlite, {sql}", async token =>
        {
            await using var store = new SqliteIndexStore(path);
            await store.OpenAsync(StoreOpenMode.ReadOnly, cancellationToken: token);
            await ReadEverythingAsync(store, failures, token);
            ThrowUncoded(failures);
        }, Limit);
        Assert.True(result.Failure is null or IEngineMessageException, result.Failure?.ToString());
        Assert.InRange(result.PeakGrowthBytes, long.MinValue, 300L << 20);
        Assert.All(failures, failure => Assert.IsAssignableFrom<IEngineMessageException>(failure));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Damaged_files_fail_with_a_code(bool isEdition)
    {
        var path = await CreateAsync("bytes");
        byte[] valid;
        if (isEdition)
        {
            var sealedPath = _factory.PathOf("sealed");
            await using (var store = new SqliteIndexStore(path))
            {
                await store.OpenAsync(cancellationToken: Ct);
                await store.SealAsync(sealedPath, Ct);
            }
            valid = await File.ReadAllBytesAsync(sealedPath, Ct);
        }
        else
        {
            await ExecuteAsync(path, "PRAGMA journal_mode = DELETE;");
            valid = await File.ReadAllBytesAsync(path, Ct);
        }
        var number = 0;
        await HostileInput.ReadAllAsync(
            isEdition ? "sqlite, damaged editions from a stream" : "sqlite, damaged index files",
            HostileInput.Damaged(valid, HostileInput.Rounds(150)),
            async (bytes, token) =>
            {
                var failures = new List<Exception>();
                var file = _factory.PathOf($"damaged{number++}");
                if (!isEdition)
                {
                    await File.WriteAllBytesAsync(file, bytes, token);
                }
                await using (var store = isEdition ? new SqliteIndexStore(_ => ValueTask.FromResult<Stream>(new MemoryStream(bytes))) : new SqliteIndexStore(file))
                {
                    await store.OpenAsync(isEdition ? StoreOpenMode.ReadOnly : StoreOpenMode.ReadWrite, cancellationToken: token);
                    await ReadEverythingAsync(store, failures, token);
                    if (!isEdition)
                    {
                        try
                        {
                            await store.UpsertDocumentsAsync([Document("k1", "changed"), Document("new", "new")], token);
                            await store.DeleteSourceAsync("c", Source, token);
                        }
                        catch (Exception exception) when (!token.IsCancellationRequested)
                        {
                            failures.Add(exception);
                        }
                    }
                }
                ThrowUncoded(failures);
            },
            exception => exception is IEngineMessageException, Limit);
    }

    [Theory]
    [InlineData("UPDATE run_journal_1 SET state = 'Nonsense'")]
    [InlineData("UPDATE run_journal_1 SET counts = '{'")]
    [InlineData("UPDATE run_journal_1 SET stages = 'x'")]
    [InlineData("UPDATE run_journal_1 SET started_ticks = -1")]
    [InlineData("UPDATE run_journal_1 SET started_ticks = 'x'")]
    [InlineData("UPDATE run_journal_1 SET source_id = 'x'")]
    public async Task A_damaged_run_journal_fails_with_a_code(string sql)
    {
        var path = _factory.PathOf("journal");
        await using var journal = new SqliteRunJournal(path);
        await journal.StartAsync(new IndexRun { Id = Guid.NewGuid(), CollectionId = "c", StartedAt = DateTimeOffset.UtcNow }, Ct);
        await ExecuteAsync(path, sql + ";");
        var result = await HostileInput.MeasureAsync(
            $"sqlite journal, {sql}", async token => await journal.ListAsync(new RunListQuery(), token), Limit);
        Assert.IsAssignableFrom<IEngineMessageException>(result.Failure);
    }

    /// <summary>Text of strangers as it comes out of an analyzer.</summary>
    [Fact]
    public async Task Any_text_is_stored_and_searched()
    {
        await using var store = new SqliteIndexStore(_factory.PathOf("text"));
        await store.OpenAsync(cancellationToken: Ct);
        string[] texts =
        [
            "a\0b", "\uD800 alone", "\uDC00", "\uFFFF\uFEFF\u202E", new string('a', 5_000_000), HostileInput.Repeat("a ", 5_000_000), HostileInput.Repeat("\u0301", 2_000_000),
            "\" OR 1=1 --", "NEAR(a b) AND * ^ :",
        ];
        for (var i = 0; i < texts.Length; i++)
        {
            var text = texts[i];
            var result = await HostileInput.MeasureAsync($"sqlite, text {i} of {text.Length} characters", async token =>
            {
                await store.UpsertDocumentsAsync([Document($"t{i}", text)], token);
                var query = text.Length > 20_000 ? text[..20_000] : text;
                await store.KeywordSearchAsync(new KeywordQuery(query, [query], new SearchFilter(["c"])), token);
            }, Limit);
            Assert.True(result.Failure is null or IEngineMessageException or ArgumentException, result.Failure?.ToString());
            Assert.InRange(result.PeakGrowthBytes, long.MinValue, 1500L << 20);
        }
    }
}
