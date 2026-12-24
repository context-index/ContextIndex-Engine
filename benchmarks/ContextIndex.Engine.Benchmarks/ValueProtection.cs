// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using ContextIndex.Engine.Storage;
using ContextIndex.Engine.Store.Sqlite;
using Microsoft.Data.Sqlite;

namespace ContextIndex.Engine.Benchmarks;

/// <summary>
/// The cost of <see cref="ValueProtectingIndexStore"/> over a SQLite file: the same passages written, embedded, read and searched by keyword
/// with and without the decorator (docs/MEASUREMENTS.md, "Value protection").
/// </summary>
internal static class ValueProtection
{
    private const string Collection = "benchmark";
    private const string Model = "benchmark-model";
    private const int Dimensions = 384;
    private const int DocumentsPerWrite = 50;
    private const int Searches = 200;
    private static readonly Guid Source = Guid.Parse("5b7e0c1a-3d2f-4a6b-8c9d-0e1f2a3b4c01");

    public static async Task RunAsync(int passages, int repetitions)
    {
        var documents = Enumerable.Range(0, passages / PassageConnector.PassagesPerDocument).Select(Document).ToList();
        var queries = Queries(documents);
        var key = RandomNumberGenerator.GetBytes(AesGcmStoreValueCodec.KeySize);
        using var codec = new AesGcmStoreValueCodec(key);
        CryptographicOperations.ZeroMemory(key);
        var rows = new List<(string Mode, string Metric, double Value)>();
        for (var repetition = 0; repetition < repetitions; repetition++)
        {
            foreach (var mode in new[] { "plain", "protected" })
            {
                var folder = Path.Combine(Path.GetTempPath(), "contextindex-value-protection", Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(folder);
                try
                {
                    rows.AddRange((await MeasureAsync(Path.Combine(folder, "index.db"), mode == "protected" ? codec : null, documents, queries))
                        .Select(row => (mode, row.Metric, row.Value)));
                }
                finally
                {
                    SqliteConnection.ClearAllPools();
                    await DeleteAsync(folder);
                }
            }
        }
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"{documents.Count * PassageConnector.PassagesPerDocument} passages, {repetitions} repetitions, median (min-max)"));
        Console.WriteLine("| Metric | Plain | Protected | Ratio |\n|---|---:|---:|---:|");
        foreach (var metric in rows.Select(row => row.Metric).Distinct())
        {
            var plain = rows.Where(row => row.Mode == "plain" && row.Metric == metric).Select(row => row.Value).Order().ToList();
            var protectedValues = rows.Where(row => row.Mode == "protected" && row.Metric == metric).Select(row => row.Value).Order().ToList();
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"| {metric} | {Format(plain)} | {Format(protectedValues)} | {protectedValues[protectedValues.Count / 2] / plain[plain.Count / 2]:0.00} |"));
        }
    }

    /// <summary>
    /// The cost of the keyword index in memory: the time of an open that builds it, the memory SQLite holds for it, and the searches, beside the
    /// same passages with the index in the file (docs/MEASUREMENTS.md, "Keyword index in memory").
    /// </summary>
    public static async Task RunMemoryKeywordsAsync(int passages, int repetitions)
    {
        var count = passages / PassageConnector.PassagesPerDocument;
        var queries = Queries([.. Enumerable.Range(0, Math.Min(count, 1_000)).Select(Document)]);
        var key = RandomNumberGenerator.GetBytes(AesGcmStoreValueCodec.KeySize);
        using var codec = new AesGcmStoreValueCodec(key);
        CryptographicOperations.ZeroMemory(key);
        Console.WriteLine("| Passages | Index | Open (ms) | SQLite memory (MiB) | Search p50 (ms) | Search p95 (ms) | Hits, checksum | File (MiB) |\n|---:|---|---:|---:|---:|---:|---|---:|");
        foreach (var (mode, location, cipher) in new (string, SqliteKeywordIndexLocation, IStoreValueCodec?)[]
        {
            ("file", SqliteKeywordIndexLocation.File, null),
            ("memory", SqliteKeywordIndexLocation.Memory, null),
            ("file, protected", SqliteKeywordIndexLocation.File, codec),
            ("memory, protected", SqliteKeywordIndexLocation.Memory, codec),
        })
        {
            var folder = Path.Combine(Path.GetTempPath(), "contextindex-memory-keywords", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            var path = Path.Combine(folder, "index.db");
            try
            {
                await using (var store = Open(path, cipher, location))
                {
                    await store.OpenAsync();
                    foreach (var batch in Enumerable.Range(0, count).Chunk(DocumentsPerWrite))
                    {
                        await store.UpsertDocumentsAsync([.. batch.Select(Document)]);
                    }
                }
                SqliteConnection.ClearAllPools();
                var (opens, times, memory, hits, checksum) = (new List<double>(), new List<double>(), new List<double>(), 0L, 17L);
                for (var repetition = 0; repetition < repetitions; repetition++)
                {
                    var before = SQLitePCL.raw.sqlite3_memory_used();
                    await using var store = Open(path, cipher, location);
                    var watch = Stopwatch.StartNew();
                    await store.OpenAsync();
                    opens.Add(watch.Elapsed.TotalMilliseconds);
                    memory.Add((SQLitePCL.raw.sqlite3_memory_used() - before) / 1_048_576.0);
                    (hits, checksum) = (0, 17);
                    foreach (var query in queries)
                    {
                        watch.Restart();
                        var found = await store.KeywordSearchAsync(Query(query, new SearchFilter([Collection])));
                        times.Add(watch.Elapsed.TotalMilliseconds);
                        hits += found.Count;
                        foreach (var hit in found)
                        {
                            checksum = unchecked(checksum * 31 + hit.ChunkId) % 1_000_000_007;
                        }
                    }
                }
                opens.Sort();
                times.Sort();
                memory.Sort();
                SqliteConnection.ClearAllPools();
                Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"| {count * PassageConnector.PassagesPerDocument} | {mode} | {Format(opens)} | {Format(memory)} | {times[times.Count / 2]:0.##} | {times[(int)(times.Count * 0.95)]:0.##} | {hits}, {checksum} | {new FileInfo(path).Length / 1_048_576.0:0.#} |"));
            }
            finally
            {
                SqliteConnection.ClearAllPools();
                await DeleteAsync(folder);
            }
        }
    }

    private static async Task<List<(string Metric, double Value)>> MeasureAsync(
        string path, IStoreValueCodec? codec, List<IndexDocument> documents, List<string> queries)
    {
        var results = new List<(string, double)>();
        var watch = Stopwatch.StartNew();
        await using (var store = Open(path, codec))
        {
            await store.OpenAsync();
            watch.Restart();
            foreach (var batch in documents.Chunk(DocumentsPerWrite))
            {
                await store.UpsertDocumentsAsync(batch);
            }
            results.Add(("write_ms", watch.Elapsed.TotalMilliseconds));

            watch.Restart();
            long? cursor = null;
            do
            {
                var page = await store.GetPendingEmbeddingsPageAsync(Collection, Model, cursor, 500);
                await store.StoreEmbeddingsAsync(Collection, Model, [.. page.Items.Select(item => new ChunkEmbedding(item.ChunkId, VectorOf(item.ChunkId)))]);
                cursor = page.NextCursor;
            }
            while (cursor is not null);
            results.Add(("embed_pages_ms", watch.Elapsed.TotalMilliseconds));

            watch.Restart();
            var characters = 0L;
            long? after = null;
            do
            {
                var page = await store.ListDocumentsAsync(new DocumentListQuery(Collection) { AfterId = after, Limit = 500 });
                foreach (var document in page.Items)
                {
                    foreach (var chunk in await store.GetDocumentChunkPageAsync(document.Id, 0, IndexStoreBase.MaxListLimit))
                    {
                        characters += chunk.Text.Length;
                    }
                }
                after = page.NextCursor;
            }
            while (after is not null);
            results.Add(("read_all_passages_ms", watch.Elapsed.TotalMilliseconds));

            var filter = new SearchFilter([Collection]);
            foreach (var query in queries.Take(20))
            {
                await store.KeywordSearchAsync(Query(query, filter));
            }
            var times = new List<double>();
            var hits = 0;
            // The ids and the order of every hit list: equal checksums mean equal results with and without the decorator.
            var checksum = 17L;
            foreach (var query in queries)
            {
                watch.Restart();
                var found = await store.KeywordSearchAsync(Query(query, filter));
                times.Add(watch.Elapsed.TotalMilliseconds);
                hits += found.Count;
                foreach (var hit in found)
                {
                    checksum = unchecked(checksum * 31 + hit.ChunkId) % 1_000_000_007;
                }
            }
            times.Sort();
            results.Add(("keyword_search_p50_ms", times[times.Count / 2]));
            results.Add(("keyword_search_p95_ms", times[(int)(times.Count * 0.95)]));
            results.Add(("keyword_hits", hits));
            results.Add(("keyword_hits_checksum", checksum));
            results.Add(("text_characters_read", characters));
        }
        SqliteConnection.ClearAllPools();
        var bytes = new[] { path, path + "-wal" }.Where(File.Exists).Sum(file => new FileInfo(file).Length);
        results.Add(("file_mb", bytes / 1_048_576.0));
        return results;
    }

    /// <summary>Deletes the work folder; Windows may still hold a file of a closed connection for a moment.</summary>
    private static async Task DeleteAsync(string folder)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                Directory.Delete(folder, recursive: true);
                return;
            }
            catch (IOException) when (attempt < 10)
            {
                await Task.Delay(200);
            }
        }
    }

    private static IndexStoreBase Open(string path, IStoreValueCodec? codec, SqliteKeywordIndexLocation location = SqliteKeywordIndexLocation.File)
    {
        var store = new SqliteIndexStore(path) { KeywordIndex = location };
        return codec is null ? store : new ValueProtectingIndexStore(store, codec);
    }

    private static IndexDocument Document(int number)
    {
        var passages = PassageConnector.TextOf(number).Split("\n\n");
        return new IndexDocument
        {
            CollectionId = Collection,
            SourceId = Source,
            Key = number.ToString("D7", CultureInfo.InvariantCulture),
            Kind = DocumentKind.Text,
            ContentHash = ContentHash.Compute(string.Join('\n', passages)),
            Title = "Document " + number.ToString(CultureInfo.InvariantCulture),
            Language = "en",
            Attributes = new Dictionary<string, string> { ["number"] = number.ToString(CultureInfo.InvariantCulture) },
            Chunks = [.. passages.Select((text, i) => new DocumentChunk(i, text) { HeadingPath = ["Part " + (i / 5).ToString(CultureInfo.InvariantCulture)] })],
        };
    }

    /// <summary>Two words of a random passage per query, from fixed seeds.</summary>
    private static List<string> Queries(List<IndexDocument> documents)
    {
        var random = new Random(7);
        return [.. Enumerable.Range(0, Searches).Select(_ =>
        {
            var chunks = documents[random.Next(documents.Count)].Chunks;
            var words = chunks[random.Next(chunks.Count)].Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            return words[random.Next(words.Length)] + " " + words[random.Next(words.Length)];
        })];
    }

    private static KeywordQuery Query(string text, SearchFilter filter) =>
        new(text, [.. text.Split(' ').Select(word => word.Trim('.', ',', ';', ':').ToLowerInvariant())], filter) { LeaveOutCommonTerms = true };

    private static float[] VectorOf(long chunkId)
    {
        var random = new Random((int)chunkId);
        return [.. Enumerable.Range(0, Dimensions).Select(_ => (float)(random.NextDouble() * 2 - 1))];
    }

    private static string Format(List<double> values) => string.Create(CultureInfo.InvariantCulture,
        $"{values[values.Count / 2]:0.##} ({values[0]:0.##}-{values[^1]:0.##})");
}
