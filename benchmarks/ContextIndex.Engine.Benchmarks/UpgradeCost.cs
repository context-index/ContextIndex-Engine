// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using ContextIndex.Engine.Storage;
using ContextIndex.Engine.Store.PostgreSql;
using ContextIndex.Engine.Store.Sqlite;
using Microsoft.Data.Sqlite;
using Npgsql;

namespace ContextIndex.Engine.Benchmarks;

/// <summary>
/// What the upgrade of an older index costs (docs/design/STORE-MIGRATION-POLICY.md). A large index of an older layout is made from a fixture of
/// the tests, which has the exact tables of the engine that wrote it, by adding passages with SQL: about 900 characters and a vector of 384 numbers
/// each, ten to a document. Prepare and upgrade are separate runs, so the peak memory of the upgrade is its own.
/// </summary>
internal static class UpgradeCost
{
    private const int PassagesPerDocument = 10;
    private const int Dimensions = 384;
    private const int Batch = 5_000;
    private const long FirstId = 1_000;
    private const string Source = "33333333-3333-3333-3333-333333333333";

    // ---------------------------------------------------------------- SQLite

    /// <summary>Copies <paramref name="fixture"/> (OldFormats/v1.db or preview6.db) and adds passages until the file has the size.</summary>
    public static async Task PrepareSqliteAsync(string fixture, string path, int megabytes)
    {
        File.Copy(fixture, path);
        File.SetAttributes(path, FileAttributes.Normal);
        await using var connection = new SqliteConnection($"Data Source={path};Pooling=False");
        await connection.OpenAsync();
        var random = new Random(1);
        var passages = 0L;
        while (new FileInfo(path).Length < megabytes * 1024L * 1024L)
        {
            await using var transaction = connection.BeginTransaction();
            await using var document = Command(connection, transaction,
                "INSERT INTO documents(id, collection_id, source_id, doc_key, kind, content_hash, chunk_count) " +
                $"VALUES($id, 'notes', '{Source}', $key, 'file', $key, {PassagesPerDocument})", "$id", "$key");
            await using var chunk = Command(connection, transaction,
                "INSERT INTO chunks(id, document_id, ordinal, text, text_hash) VALUES($id, $document, $ordinal, $text, $hash)",
                "$id", "$document", "$ordinal", "$text", "$hash");
            await using var keywords = Command(connection, transaction,
                "INSERT INTO chunks_fts(rowid, search_text) VALUES($id, $text)", "$id", "$text");
            await using var vector = Command(connection, transaction,
                $"INSERT INTO embeddings(chunk_id, model, dimensions, vector) VALUES($id, 'model-a', {Dimensions}, $vector)", "$id", "$vector");
            for (var i = 0; i < Batch; i++, passages++)
            {
                var id = FirstId + passages;
                var documentId = FirstId + passages / PassagesPerDocument;
                if (passages % PassagesPerDocument == 0)
                {
                    await RunAsync(document, documentId, "large/" + documentId.ToString(CultureInfo.InvariantCulture));
                }
                var text = Passage(random);
                await RunAsync(chunk, id, documentId, passages % PassagesPerDocument, text, Hash(text));
                await RunAsync(keywords, id, text);
                await RunAsync(vector, id, Vector(random));
            }
            await transaction.CommitAsync();
        }
        Print("passages added", passages, "");
        Print("file before upgrade", Megabytes(new FileInfo(path).Length), "MB");
    }

    /// <summary>Opens the index with this engine, which upgrades it; with <paramref name="cancelAfter"/> the open is cancelled then.</summary>
    public static async Task UpgradeSqliteAsync(string path, TimeSpan? cancelAfter)
    {
        var folder = Path.GetDirectoryName(Path.GetFullPath(path))!;
        var drive = new DriveInfo(Path.GetPathRoot(folder)!);
        var before = new FileInfo(path).Length;
        var freeBefore = drive.AvailableFreeSpace;
        var minimumFree = freeBefore;
        var peakLog = 0L;
        using var stop = new CancellationTokenSource();
        var sampling = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                minimumFree = Math.Min(minimumFree, drive.AvailableFreeSpace);
                peakLog = Math.Max(peakLog, Length(path + "-wal"));
                await Task.Delay(50);
            }
        });

        using var watch = new MemoryWatch();
        await using var store = new SqliteIndexStore(path);
        await MeasureOpenAsync(store, cancelAfter);
        await stop.CancelAsync();
        await sampling;

        Print("memory peak of the process", Megabytes(MemoryWatch.PeakBytes), "MB");
        Print("memory before the open", Megabytes(watch.StartBytes), "MB");
        Print("largest write-ahead log", Megabytes(peakLog), "MB");
        Print("largest extra disk space in use", Megabytes(freeBefore - minimumFree), "MB");
        Print("file before", Megabytes(before), "MB");
        await store.DisposeAsync();
        Print("file after", Megabytes(new FileInfo(path).Length), "MB");
    }

    private static long Length(string path)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return file.Length;
        }
        catch (IOException)
        {
            return 0;
        }
    }

    private static SqliteCommand Command(SqliteConnection connection, SqliteTransaction transaction, string sql, params string[] names)
    {
        var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        foreach (var name in names)
        {
            command.Parameters.Add(new SqliteParameter { ParameterName = name });
        }
        return command;
    }

    private static Task<int> RunAsync(SqliteCommand command, params object[] values)
    {
        for (var i = 0; i < values.Length; i++)
        {
            command.Parameters[i].Value = values[i];
        }
        return command.ExecuteNonQueryAsync();
    }

    // ---------------------------------------------------------------- PostgreSQL

    private static string ConnectionString => Environment.GetEnvironmentVariable("CONTEXTINDEX_TEST_POSTGRES")
        ?? throw new InvalidOperationException("Set CONTEXTINDEX_TEST_POSTGRES to a database made for this.");

    /// <summary>
    /// Loads <paramref name="fixture"/> (OldFormats/preview5.sql, version 1) into a schema and adds passages until its tables have the size.
    /// </summary>
    public static async Task PreparePostgreSqlAsync(string fixture, int megabytes)
    {
        await using var source = NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(ConnectionString) { CommandTimeout = 0 }.ToString());
        await ExecuteAsync(source, "CREATE EXTENSION IF NOT EXISTS vector");
        await ExecuteAsync(source, "DROP SCHEMA IF EXISTS benchmark_upgrade CASCADE");
        await ExecuteAsync(source, (await File.ReadAllTextAsync(fixture)).Replace("fixture_preview5", "benchmark_upgrade", StringComparison.Ordinal));
        var random = new Random(1);
        var passages = 0L;
        while (await ScalarAsync(source, SchemaBytes) < megabytes * 1024L * 1024L)
        {
            await using var connection = await source.OpenConnectionAsync();
            await using var transaction = await connection.BeginTransactionAsync();
            await ExecuteAsync(connection, "CREATE TEMP TABLE staged(id bigint, document_id bigint, ordinal int, text text) ON COMMIT DROP");
            await using (var copy = await connection.BeginTextImportAsync("COPY staged FROM STDIN"))
            {
                for (var i = 0; i < Batch; i++, passages++)
                {
                    // The words are letters and spaces only: nothing to escape.
                    await copy.WriteAsync(string.Create(CultureInfo.InvariantCulture,
                        $"{FirstId + passages}\t{FirstId + passages / PassagesPerDocument}\t{passages % PassagesPerDocument}\t{Passage(random)}\n"));
                }
            }
            await ExecuteAsync(connection,
                "INSERT INTO benchmark_upgrade.documents_1(id, collection_id, source_id, doc_key, key_hash, kind, content_hash, chunk_count) " +
                $"OVERRIDING SYSTEM VALUE SELECT DISTINCT document_id, 'notes', '{Source}'::uuid, 'large/' || document_id, " +
                $"sha256(convert_to('large/' || document_id, 'UTF8')), 'file', 'large', {PassagesPerDocument} FROM staged");
            await ExecuteAsync(connection,
                "INSERT INTO benchmark_upgrade.chunks_1(id, document_id, ordinal, text, text_hash, word_count, words) " +
                "SELECT id, document_id, ordinal, text, md5(text), array_length(string_to_array(text, ' '), 1), to_tsvector('simple', text) FROM staged");
            await ExecuteAsync(connection,
                $"INSERT INTO benchmark_upgrade.embeddings_1 SELECT id, 1, {Dimensions}, " +
                $"(SELECT array_agg((random() - 0.5)::real) FROM generate_series(1, {Dimensions}) WHERE staged.id > 0)::vector FROM staged");
            await transaction.CommitAsync();
        }
        await ExecuteAsync(source,
            $"SELECT setval(pg_get_serial_sequence('benchmark_upgrade.documents_1', 'id'), {FirstId + passages}); " +
            $"SELECT setval('benchmark_upgrade.chunk_ids', {FirstId + passages})");
        await ExecuteAsync(source, "VACUUM ANALYZE");
        await ExecuteAsync(source, "CHECKPOINT");
        Print("passages added", passages, "");
        Print("tables before upgrade", Megabytes(await ScalarAsync(source, SchemaBytes)), "MB");
    }

    private const string SchemaBytes =
        "SELECT coalesce(sum(pg_total_relation_size(c.oid)), 0)::bigint FROM pg_class c " +
        "WHERE c.relnamespace = to_regnamespace('benchmark_upgrade') AND c.relkind = 'r'";

    /// <summary>Opens the prepared schema, which upgrades it. Sizes and the memory of the server process need a superuser and a local server.</summary>
    public static async Task UpgradePostgreSqlAsync(TimeSpan? cancelAfter)
    {
        var settings = new NpgsqlConnectionStringBuilder(ConnectionString) { ApplicationName = "upgrade" };
        await using var source = NpgsqlDataSource.Create(settings.ToString());
        settings.ApplicationName = "sampler";
        await using var sampler = NpgsqlDataSource.Create(settings.ToString());
        const string database = "SELECT pg_database_size(current_database())";
        const string log = "SELECT sum(size)::bigint FROM pg_ls_waldir()";
        var before = await ScalarAsync(sampler, database);
        var logBefore = await ScalarAsync(sampler, log);
        var position = await ScalarAsync(sampler, "SELECT pg_wal_lsn_diff(pg_current_wal_lsn(), '0/0')::bigint");
        var (peak, logPeak, memory) = (before, logBefore, 0L);
        using var stop = new CancellationTokenSource();
        var sampling = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                peak = Math.Max(peak, await ScalarAsync(sampler, database));
                logPeak = Math.Max(logPeak, await ScalarAsync(sampler, log));
                var id = await ScalarAsync(sampler,
                    "SELECT coalesce(max(pid), 0)::bigint FROM pg_stat_activity WHERE application_name = 'upgrade' AND state <> 'idle'");
                if (id > 0)
                {
                    try
                    {
                        using var backend = Process.GetProcessById((int)id);
                        memory = Math.Max(memory, backend.PrivateMemorySize64);
                    }
                    catch (ArgumentException)
                    {
                        // It ended meanwhile.
                    }
                }
                await Task.Delay(100);
            }
        });

        using var watch = new MemoryWatch();
        await using var store = new PostgreSqlIndexStore(source, "benchmark_upgrade");
        await MeasureOpenAsync(store, cancelAfter);
        await stop.CancelAsync();
        await sampling;

        Print("memory peak of the client process", Megabytes(MemoryWatch.PeakBytes), "MB");
        Print("private memory peak of the server process", Megabytes(memory), "MB");
        Print("database before", Megabytes(before), "MB");
        Print("database largest", Megabytes(peak), "MB");
        Print("database after", Megabytes(await ScalarAsync(sampler, database)), "MB");
        Print("write-ahead log folder before", Megabytes(logBefore), "MB");
        Print("write-ahead log folder largest", Megabytes(logPeak), "MB");
        Print("write-ahead log written", Megabytes(
            await ScalarAsync(sampler, "SELECT pg_wal_lsn_diff(pg_current_wal_lsn(), '0/0')::bigint") - position), "MB");
    }

    private static async Task ExecuteAsync(NpgsqlDataSource source, string sql)
    {
        await using var command = source.CreateCommand(sql);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task ExecuteAsync(NpgsqlConnection connection, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection) { CommandTimeout = 0 };
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<long> ScalarAsync(NpgsqlDataSource source, string sql)
    {
        await using var command = source.CreateCommand(sql);
        return Convert.ToInt64(await command.ExecuteScalarAsync(), CultureInfo.InvariantCulture);
    }

    // ---------------------------------------------------------------- shared

    private static async Task MeasureOpenAsync(IndexStoreBase store, TimeSpan? cancelAfter)
    {
        using var cancel = new CancellationTokenSource();
        var cancelled = 0L;
        using var registration = cancel.Token.Register(() => cancelled = Stopwatch.GetTimestamp());
        if (cancelAfter is { } after)
        {
            cancel.CancelAfter(after);
        }
        var started = Stopwatch.GetTimestamp();
        try
        {
            var info = await Task.Run(async () => await store.OpenAsync(cancellationToken: cancel.Token));
            Print("upgraded from version", info.UpgradedFromSchemaVersion ?? 0, "");
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            Print("cancelled, time from the request to the return", Stopwatch.GetElapsedTime(cancelled).TotalSeconds, "s");
        }
        Print("open", Stopwatch.GetElapsedTime(started).TotalSeconds, "s");
    }

    private static string Passage(Random random)
    {
        var text = new StringBuilder(1_000);
        while (text.Length < 900)
        {
            text.Append(Vocabulary.English.Word(random)).Append(' ');
        }
        return text.ToString(0, text.Length - 1);
    }

    private static string Hash(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    private static byte[] Vector(Random random)
    {
        var values = new float[Dimensions];
        for (var i = 0; i < values.Length; i++)
        {
            values[i] = (float)(random.NextDouble() - 0.5) / 6;
        }
        var bytes = new byte[Dimensions * sizeof(float)];
        Buffer.BlockCopy(values, 0, bytes, 0, bytes.Length);
        return bytes;
    }

    private static double Megabytes(long bytes) => bytes / 1048576.0;

    private static void Print(string what, double value, string unit) =>
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{what}: {value:0.#} {unit}").TrimEnd());
}
