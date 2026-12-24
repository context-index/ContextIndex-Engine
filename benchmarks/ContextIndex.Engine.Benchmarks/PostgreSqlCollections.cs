// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Diagnostics;
using System.Globalization;
using ContextIndex.Engine.Storage;
using ContextIndex.Engine.Store.PostgreSql;
using Npgsql;

namespace ContextIndex.Engine.Benchmarks;

/// <summary>
/// Many collections in PostgreSQL: the same documents written into one schema by one writer, into one schema by a writer for each
/// collection, and into a schema for each collection (docs/MEASUREMENTS.md, "Many collections in PostgreSQL"). Works in a database of its own.
/// </summary>
internal static class PostgreSqlCollections
{
    private const int DocumentsPerWrite = 10;
    private const int Searches = 100;
    private static readonly Guid Source = Guid.Parse("5b7e0c1a-3d2f-4a6b-8c9d-0e1f2a3b4c02");

    public static async Task RunAsync(int collections, int documents, int repetitions)
    {
        var server = Environment.GetEnvironmentVariable(Cases.PostgresVariable)
            ?? throw new InvalidOperationException(Cases.PostgresVariable + " is not set.");
        var database = "contextindex_benchmark_" + Guid.NewGuid().ToString("N");
        await using var admin = NpgsqlDataSource.Create(server);
        await ExecuteAsync(admin, $"CREATE DATABASE {database} ENCODING 'UTF8' TEMPLATE template0");
        try
        {
            await using var source = NpgsqlDataSource.Create(
                new NpgsqlConnectionStringBuilder(server) { Database = database, MaxPoolSize = 80, Timeout = 120, CommandTimeout = 300 });
            await ExecuteAsync(source, "CREATE EXTENSION vector");
            var content = Enumerable.Range(0, collections).Select(c => Enumerable.Range(0, documents).Select(d => Document(c, d)).ToArray()).ToArray();
            var rows = new List<(string Mode, string Metric, double Value)>();
            for (var repetition = 0; repetition < repetitions; repetition++)
            {
                foreach (var (mode, schemas, writers) in new[]
                    { ("one schema, one writer", 1, 1), ("one schema, all at once", 1, collections), ("a schema each, all at once", collections, collections) })
                {
                    rows.AddRange((await MeasureAsync(source, database, content, schemas, writers)).Select(row => (mode, row.Metric, row.Value)));
                }
            }
            var modes = rows.Select(row => row.Mode).Distinct().ToArray();
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"{collections} collections, {documents} documents of {content[0][0].Chunks.Count} passages each, {repetitions} repetitions, median (min-max)"));
            Console.WriteLine($"| | {string.Join(" | ", modes)} |\n|---|{string.Concat(modes.Select(_ => "---:|"))}");
            foreach (var metric in rows.Select(row => row.Metric).Distinct())
            {
                Console.WriteLine($"| {metric} | {string.Join(" | ", modes.Select(mode =>
                {
                    var values = rows.Where(row => row.Mode == mode && row.Metric == metric).Select(row => row.Value).Order().ToList();
                    return string.Create(CultureInfo.InvariantCulture, $"{values[values.Count / 2]:#,0.##} ({values[0]:#,0.##}-{values[^1]:#,0.##})");
                }))} |");
            }
        }
        finally
        {
            await ExecuteAsync(admin, $"DROP DATABASE {database} WITH (FORCE)");
        }
    }

    private static async Task<List<(string Metric, double Value)>> MeasureAsync(
        NpgsqlDataSource source, string database, IndexDocument[][] content, int schemas, int writers)
    {
        var names = Enumerable.Range(0, schemas).Select(i => string.Create(CultureInfo.InvariantCulture, $"index_{i}")).ToArray();
        // Long enough for the slowest writer: the time of the longest write shows who would have failed after the default of 30 seconds.
        var stores = names.Select(name => new PostgreSqlIndexStore(source, name) { WriteLockTimeout = TimeSpan.FromMinutes(10) }).ToArray();
        var results = new List<(string, double)>();
        try
        {
            var watch = Stopwatch.StartNew();
            foreach (var store in stores)
            {
                await store.OpenAsync();
            }
            results.Add(("create the schemas (ms)", watch.Elapsed.TotalMilliseconds));

            // The server starts a process for every new connection: they are there before the clock starts, for every way of writing.
            var open = await Task.WhenAll(Enumerable.Range(0, writers + 1).Select(_ => source.OpenConnectionAsync().AsTask()));
            foreach (var connection in open)
            {
                await connection.DisposeAsync();
            }

            using var stop = new CancellationTokenSource();
            var peak = PeakConnectionsAsync(source, database, stop.Token);
            var next = -1;
            var times = new List<double>();
            watch.Restart();
            await Task.WhenAll(Enumerable.Range(0, writers).Select(_ => Task.Run(async () =>
            {
                while (Interlocked.Increment(ref next) is var number && number < content.Length)
                {
                    foreach (var batch in content[number].Chunk(DocumentsPerWrite))
                    {
                        var start = Stopwatch.GetTimestamp();
                        await stores[number % stores.Length].UpsertDocumentsAsync(batch);
                        lock (times)
                        {
                            times.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
                        }
                    }
                }
            })));
            results.Add(("write all (ms)", watch.Elapsed.TotalMilliseconds));
            times.Sort();
            results.Add(("one write, p50 (ms)", times[times.Count / 2]));
            results.Add(("longest write (ms)", times[^1]));
            await stop.CancelAsync();
            results.Add(("connections of the writers at most", await peak));
            await using (var relations = source.CreateCommand(
                "SELECT count(*) FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace WHERE n.nspname LIKE 'index\\_%' AND c.relkind IN ('r', 'i', 'S')"))
            {
                results.Add(("tables, indexes and sequences", (long)(await relations.ExecuteScalarAsync())!));
            }

            foreach (var store in stores)
            {
                await store.MaintainVectorIndexAsync("c0", "none");
            }
            var random = new Random(7);
            var searches = new List<double>();
            for (var i = -10; i < Searches; i++)
            {
                var chunks = content[0][random.Next(content[0].Length)].Chunks;
                var words = chunks[random.Next(chunks.Count)].Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                string[] terms = [Word(words[random.Next(words.Length)]), Word(words[random.Next(words.Length)])];
                watch.Restart();
                await stores[0].KeywordSearchAsync(new KeywordQuery(string.Join(' ', terms), terms, new SearchFilter(["c0"])));
                if (i >= 0)
                {
                    searches.Add(watch.Elapsed.TotalMilliseconds);
                }
            }
            searches.Sort();
            results.Add(("keyword search in one collection, p50 (ms)", searches[Searches / 2]));
            results.Add(("keyword search in one collection, p95 (ms)", searches[(int)(Searches * 0.95)]));
            return results;
        }
        finally
        {
            foreach (var store in stores)
            {
                await store.DisposeAsync();
            }
            foreach (var name in names)
            {
                await ExecuteAsync(source, $"SET client_min_messages = warning; DROP SCHEMA IF EXISTS {name} CASCADE");
            }
        }
    }

    /// <summary>The most connections with an open transaction at one moment, without the one that looks.</summary>
    private static async Task<double> PeakConnectionsAsync(NpgsqlDataSource source, string database, CancellationToken cancellationToken)
    {
        var peak = 0L;
        await using var connection = await source.OpenConnectionAsync(CancellationToken.None);
        while (!cancellationToken.IsCancellationRequested)
        {
            await using var command = new NpgsqlCommand(
                "SELECT count(*) FROM pg_stat_activity WHERE datname = $1 AND xact_start IS NOT NULL AND pid <> pg_backend_pid() AND backend_type = 'client backend'",
                connection);
            command.Parameters.Add(new NpgsqlParameter { Value = database });
            peak = Math.Max(peak, (long)(await command.ExecuteScalarAsync(CancellationToken.None))!);
            await Task.Delay(20, CancellationToken.None);
        }
        return peak;
    }

    private static string Word(string word) => word.Trim('.', ',', ';', ':').ToLowerInvariant();

    private static IndexDocument Document(int collection, int number)
    {
        var passages = PassageConnector.TextOf(collection * 100_000 + number).Split("\n\n");
        return new IndexDocument
        {
            CollectionId = "c" + collection.ToString(CultureInfo.InvariantCulture),
            SourceId = Source,
            Key = number.ToString("D7", CultureInfo.InvariantCulture),
            Kind = DocumentKind.Text,
            ContentHash = ContentHash.Compute(string.Join('\n', passages)),
            Chunks = [.. passages.Select((text, i) => new DocumentChunk(i, text))],
        };
    }

    private static async Task ExecuteAsync(NpgsqlDataSource source, string sql)
    {
        await using var command = source.CreateCommand(sql);
        await command.ExecuteNonQueryAsync();
    }
}
