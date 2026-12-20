// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0
using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using ContextIndex.Engine.Analyzers.Code;
using ContextIndex.Engine.Analyzers.Documents;
using ContextIndex.Engine.Analyzers.Pdf;
using ContextIndex.Engine.Embeddings;
using ContextIndex.Engine.Events;
using ContextIndex.Engine.Files;
using ContextIndex.Engine.Indexing;
using ContextIndex.Engine.Runs;
using ContextIndex.Engine.Sources;
using ContextIndex.Engine.Storage;
using ContextIndex.Engine.Store.PostgreSql;
using ContextIndex.Engine.Store.Sqlite;
using ContextIndex.Engine.Vectors;
using Npgsql;

namespace ContextIndex.Engine.Benchmarks;

/// <summary>
/// The measurements. Each runs in a process of its own, so that its peak memory is its own, and prints its results with
/// <see cref="Report"/> for the runner.
/// </summary>
internal static class Cases
{
    public const string ResultPrefix = "@result\t";
    /// <summary>The vector set of an index that has no vectors.</summary>
    public const string NoVectors = "no-vectors";

    public const string PostgresVariable = "CONTEXTINDEX_TEST_POSTGRES";

    private const string Collection = "benchmark";
    private const double Megabyte = 1024 * 1024;
    private const int Queries = 200;
    private const int WarmUpQueries = 20;
    private const int FewestQueries = 10;

    /// <summary>A slow kind of search ends after this time, when it has <see cref="FewestQueries"/> results.</summary>
    private static readonly TimeSpan MaxSeriesTime = TimeSpan.FromSeconds(60);

    private static readonly Guid SourceId = Guid.Parse("0b6f2c55-7a01-4f0e-9d53-0c3f5a3c1e11");

    public static async Task RunAsync(string name, string work, string[] args)
    {
        switch (name)
        {
            case "disk":
                var (write, flush) = Machine.ProbeDisk(work);
                Report("sequential_write", write, "MB/s");
                Report("flushed_4k_write_p50", flush, "ms");
                break;
            case "index":
                await IndexAsync(work, args[0], Number(args[1]));
                break;
            case "hostile":
                await HostileAsync(work, args[0]);
                break;
            case "prepare":
                await PrepareAsync(work, args[0], Number(args[1]));
                break;
            case "search":
                await SearchAsync(work, args[0], Number(args[1]));
                break;
            case "embed":
                await EmbedAsync(work, Number(args[0]));
                break;
            case "postgres-prepare":
                await PostgresPrepareAsync(args[0], Number(args[1]));
                break;
            case "postgres-search":
                await PostgresSearchAsync(args[0], Number(args[1]), approximate: args[2] == "approximate");
                break;
            case "vector-limit":
                await VectorLimitAsync(Number(args[0]));
                break;
            case "vector-budget":
                await VectorBudgetAsync(Number(args[0]), Number(args[1]));
                break;
            case "sizes":
                await SizesAsync(work, Number(args[0]));
                break;
            case "rebuild":
                await RebuildAsync(work, Number(args[0]), searches: args[1] == "searching", vectors: args[1] != NoVectors);
                break;
            default:
                throw new ArgumentException("Unknown measurement: " + name, nameof(name));
        }
    }

    // ---------------------------------------------------------------- 1. indexing

    private static async Task IndexAsync(string work, string kind, int count)
    {
        var folder = Corpus.Ensure(work, kind, count);
        var path = NewFile(work);
        var events = new Recorder();
        try
        {
            using var memory = new MemoryWatch(withChildren: kind == "pdf");
            await using (var engine = await FileEngineAsync(path, folder, kind == "csharp" ? ScanPolicy.Code : ScanPolicy.Documents, events))
            {
                await MeasuredRunAsync(engine, events, count, "");
                var bytes = Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Sum(file => new FileInfo(file).Length);
                Report("source_size", bytes / Megabyte, "MB");
                ReportMemory(memory);
                await MeasuredRunAsync(engine, events, count, "unchanged_");
            }
            Report("store_size", StoreBytes(path) / Megabyte, "MB");
        }
        finally
        {
            Delete(path);
        }
    }

    private static async Task MeasuredRunAsync(IndexEngine engine, Recorder events, int documents, string prefix)
    {
        events.Clear();
        var processor = ProcessorSeconds();
        var watch = Stopwatch.StartNew();
        var run = await engine.SyncAsync(Collection);
        var seconds = watch.Elapsed.TotalSeconds;
        processor = ProcessorSeconds() - processor;
        Check(run);
        Report(prefix + "time", seconds, "s");
        Report(prefix + "documents_per_second", documents / seconds, "documents/s");
        Report(prefix + "processor_time", processor, "s");
        var statistics = await engine.Store!.GetStatisticsAsync(Collection);
        if (statistics.Documents != documents)
        {
            throw new InvalidOperationException($"The index has {statistics.Documents} documents instead of {documents}.");
        }
        if (prefix.Length > 0)
        {
            return;
        }
        Report("passages", statistics.Chunks, "passages");
        Report("passages_per_second", statistics.Chunks / seconds, "passages/s");
        foreach (var (item, _) in events.All)
        {
            if (item is StageMeasured stage)
            {
                Report("stage_" + stage.Stage.ToString().ToLowerInvariant(), stage.Duration.TotalSeconds, "s");
            }
        }
    }

    private static async Task HostileAsync(string work, string variant)
    {
        const int others = 20;
        var folder = Path.Combine(work, "hostile-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var path = NewFile(work);
        try
        {
            // By another process: making the file must not count for the peak memory of this one.
            await Runner.RunChildAsync(["write-hostile", folder, variant]);
            for (var i = 0; i < others; i++)
            {
                await File.WriteAllTextAsync(Path.Combine(folder, $"normal-{i:D2}.txt"), Corpus.Text(new Random(i), Vocabulary.All[i % 3]));
            }
            var policy = ScanPolicy.Documents with { Extensions = [".txt", ".cs", ".html", ".docx", ".pdf"] };
            using var memory = new MemoryWatch(withChildren: true);
            await using (var engine = await FileEngineAsync(path, folder, policy, new Recorder()))
            {
                var watch = Stopwatch.StartNew();
                var run = await engine.SyncAsync(Collection);
                Report("time", watch.Elapsed.TotalSeconds, "s");
                Report("run_completed", run.Run.State == IndexRunState.Completed ? 1 : 0, "0/1", run.Exception?.GetType().Name ?? "");
                var refused = run.Sources.SelectMany(source => source.Documents.Rejected).Select(rejected => rejected.Reason.Code).ToArray();
                Report("refused", refused.Length, "documents", string.Join(' ', refused));
                ReportMemory(memory);
                var statistics = await engine.Store!.GetStatisticsAsync(Collection);
                Report("documents_indexed", statistics.Documents, "documents", $"of {others} normal files and the large one");
                Report("passages", statistics.Chunks, "passages");
            }
            Report("store_size", StoreBytes(path) / Megabyte, "MB");
        }
        finally
        {
            Delete(path);
            Directory.Delete(folder, recursive: true);
        }
    }

    private static async ValueTask<IndexEngine> FileEngineAsync(string path, string folder, ScanPolicy policy, Recorder events)
    {
        var engine = await EngineBuilder.Create()
            .UseStore(new SqliteIndexStore(path))
            .UseEvents(events)
            .AddAnalyzers(DocumentAnalyzers.Default)
            .AddAnalyzers(PdfAnalyzers.Create())
            .AddAnalyzers(CodeAnalyzers.Default)
            .OpenAsync();
        engine.SetCollection(new CollectionSpec(Collection, [FileSource.Create(SourceId, Path.GetFullPath(folder), policy)]));
        return engine;
    }

    // ---------------------------------------------------------------- 2. search

    /// <summary>Builds the index the search measurements read. It stays until the runner deletes it.</summary>
    private static async Task PrepareAsync(string work, string set, int passages)
    {
        var path = Prepared(work, set, passages);
        Delete(path);
        using var memory = new MemoryWatch();
        await using (var engine = await PassageEngineAsync(new SqliteIndexStore(path), null, passages, new Recorder()))
        {
            await BuildPassagesAsync(engine, passages);
            if (set != NoVectors)
            {
                await WriteVectorsAsync(engine.Store!, new SyntheticEmbeddings(set));
            }
        }
        ReportMemory(memory);
        Report("store_size", StoreBytes(path) / Megabyte, "MB");
    }

    private static async Task BuildPassagesAsync(IndexEngine engine, int passages)
    {
        var processor = ProcessorSeconds();
        var watch = Stopwatch.StartNew();
        Check(await engine.SyncAsync(Collection));
        Report("time", watch.Elapsed.TotalSeconds, "s");
        Report("processor_time", ProcessorSeconds() - processor, "s");
        var statistics = await engine.Store!.GetStatisticsAsync(Collection);
        if (statistics.Chunks != passages)
        {
            throw new InvalidOperationException($"The index has {statistics.Chunks} passages instead of {passages}.");
        }
    }

    /// <summary>
    /// Writes the vectors with the store alone. The engine's own way (<see cref="EmbedAsync"/>) looks through all passages for every
    /// page, which takes hours for the large indexes; the index is the same afterwards.
    /// </summary>
    private static async Task WriteVectorsAsync(IndexStoreBase store, SyntheticEmbeddings provider)
    {
        var watch = Stopwatch.StartNew();
        await VectorSpaceGuard.RecordAsync(store, Collection, provider.Space);
        var batch = new List<ChunkEmbedding>();
        long? cursor = null;
        do
        {
            var page = await store.ListDocumentsAsync(new DocumentListQuery(Collection) { AfterId = cursor, Limit = 100 });
            foreach (var document in page.Items)
            {
                foreach (var chunk in await store.GetDocumentChunkPageAsync(document.Id, 0, PassageConnector.PassagesPerDocument))
                {
                    batch.Add(new ChunkEmbedding(chunk.Id, provider.Vector(EmbeddingText.Compose(document.Title, chunk.HeadingPath, chunk.Text))));
                }
            }
            await store.StoreEmbeddingsAsync(Collection, provider.Space.Id, batch);
            batch.Clear();
            cursor = page.NextCursor;
        }
        while (cursor is not null);
        Report("vectors_written_by_store", watch.Elapsed.TotalSeconds, "s");
        if ((await store.GetPendingEmbeddingsPageAsync(Collection, provider.Space.Id, null, 1)).Items.Count > 0)
        {
            throw new InvalidOperationException("Passages are left without a vector.");
        }
    }

    /// <summary>How long the engine takes to give every passage a vector, apart from the model: the vectors cost nearly nothing here.</summary>
    private static async Task EmbedAsync(string work, int passages)
    {
        var path = NewFile(work);
        try
        {
            await using (var engine = await PassageEngineAsync(new SqliteIndexStore(path), null, passages, new Recorder()))
            {
                await BuildPassagesAsync(engine, passages);
            }
            var events = new Recorder();
            await using (var engine = await PassageEngineAsync(new SqliteIndexStore(path), new SyntheticEmbeddings("random"), passages, events))
            {
                var processor = ProcessorSeconds();
                var watch = Stopwatch.StartNew();
                var run = await engine.SyncAsync(Collection);
                var seconds = watch.Elapsed.TotalSeconds;
                Report("embed_processor_time", ProcessorSeconds() - processor, "s");
                Check(run);
                if (run.Embeddings?.Embedded != passages)
                {
                    throw new InvalidOperationException($"Only {run.Embeddings?.Embedded} of {passages} passages got a vector.");
                }
                Report("embed_time", seconds, "s");
                Report("embed_passages_per_second", passages / seconds, "passages/s");
                foreach (var (item, _) in events.All)
                {
                    if (item is StageMeasured { Stage: EngineStage.Embed } stage)
                    {
                        Report("computing_vectors", stage.Duration.TotalSeconds, "s");
                    }
                }
            }
        }
        finally
        {
            Delete(path);
        }
    }

    private static async Task SearchAsync(string work, string set, int passages)
    {
        var provider = new SyntheticEmbeddings(set);
        var budget = new VectorMemoryBudget(long.MaxValue); // only to read what the index holds
        var store = new SqliteIndexStore(Prepared(work, set, passages))
        {
            VectorIndexOptions = InMemoryVectorIndexOptions.Default with { Budget = budget },
        };
        var opening = Stopwatch.StartNew();
        await using var engine = await PassageEngineAsync(store, provider, passages, new Recorder());
        Report("open", opening.Elapsed.TotalMilliseconds, "ms");
        using var memory = new MemoryWatch();
        await AllLatenciesAsync(engine);
        ReportMemory(memory);
        Report("vector_index", budget.LoadedBytes / Megabyte, "MB");
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Report("working_set_after_collection", Environment.WorkingSet / Megabyte, "MB");
        await ReportRecallAsync(store, provider);
    }

    private static async Task AllLatenciesAsync(IndexEngine engine)
    {
        await LatenciesAsync(engine, SearchMode.Keyword, "keyword_terms", Terms);
        await LatenciesAsync(engine, SearchMode.Keyword, "keyword_question", Question);
        var first = Stopwatch.StartNew();
        await AnswerAsync(engine, SearchMode.Semantic, Terms(new Random(0)));
        Report("vector_first_search", first.Elapsed.TotalMilliseconds, "ms");
        await LatenciesAsync(engine, SearchMode.Semantic, "vector", Terms);
        await LatenciesAsync(engine, SearchMode.Hybrid, "hybrid_terms", Terms);
        await LatenciesAsync(engine, SearchMode.Hybrid, "hybrid_question", Question);
    }

    /// <summary>Three words of medium frequency, all in one of the three languages.</summary>
    private static string Terms(Random random)
    {
        var vocabulary = Vocabulary.All[random.Next(3)];
        return string.Join(' ', Enumerable.Range(0, 3).Select(_ => vocabulary.ContentWord(random)));
    }

    /// <summary>Nine words as frequent as in the text, so some are in almost every passage (as "the" is).</summary>
    private static string Question(Random random)
    {
        var vocabulary = Vocabulary.All[random.Next(3)];
        return string.Join(' ', Enumerable.Range(0, 9).Select(_ => vocabulary.Word(random)));
    }

    private static async Task LatenciesAsync(IndexEngine engine, SearchMode mode, string name, Func<Random, string> query)
    {
        var random = new Random(4711);
        var warmUp = Stopwatch.StartNew();
        for (var i = 0; i < WarmUpQueries && (i == 0 || warmUp.Elapsed < MaxSeriesTime / 4); i++)
        {
            await AnswerAsync(engine, mode, query(random));
        }
        var times = new List<double>(Queries);
        var series = Stopwatch.StartNew();
        while (times.Count < Queries && (times.Count < FewestQueries || series.Elapsed < MaxSeriesTime))
        {
            var text = query(random);
            var watch = Stopwatch.StartNew();
            await AnswerAsync(engine, mode, text);
            times.Add(watch.Elapsed.TotalMilliseconds);
        }
        Report(name + "_searches", times.Count, "searches");
        ReportLatencies(name, times);
    }

    private static async Task AnswerAsync(IndexEngine engine, SearchMode mode, string text)
    {
        var result = await engine.SearchAsync(new SearchQuery(text, [Collection], mode) { Limit = 10 });
        if (result.Warnings.Count > 0 || result.ModeUsed != mode || (mode != SearchMode.Keyword && result.Hits.Count == 0))
        {
            throw new InvalidOperationException(
                "A search did not work as asked: " + string.Join(' ', result.Warnings.Select(warning => warning.Code)));
        }
    }

    private static void ReportLatencies(string name, IReadOnlyCollection<double> times)
    {
        Report(name + "_p50", Statistics.Percentile(times, 0.50), "ms");
        Report(name + "_p95", Statistics.Percentile(times, 0.95), "ms");
        Report(name + "_p99", Statistics.Percentile(times, 0.99), "ms");
    }

    /// <summary>How many of the ten passages that are really nearest (float32, every vector compared) the vector search returns.</summary>
    private static async Task ReportRecallAsync(IndexStoreBase store, SyntheticEmbeddings provider)
    {
        const int queries = 50, limit = 10;
        var random = new Random(99);
        var vectors = Enumerable.Range(0, queries).Select(_ => provider.Vector(Terms(random))).ToArray();
        var nearest = vectors.Select(_ => new PriorityQueue<long, float>()).ToArray();
        // A collection that was never rebuilt is stored under its own id.
        await foreach (var candidate in store.LoadVectorsAsync(Collection, provider.Space.Id))
        {
            for (var i = 0; i < queries; i++)
            {
                var score = Dot(candidate.Vector.Span, vectors[i]);
                if (nearest[i].Count < limit)
                {
                    nearest[i].Enqueue(candidate.ChunkId, score);
                }
                else
                {
                    nearest[i].EnqueueDequeue(candidate.ChunkId, score);
                }
            }
        }
        var found = 0;
        for (var i = 0; i < queries; i++)
        {
            var hits = await store.SearchVectorsAsync(new VectorQuery(provider.Space.Id, vectors[i], limit, new SearchFilter([Collection])));
            found += hits.Select(hit => hit.ChunkId).Intersect(nearest[i].UnorderedItems.Select(item => item.Element)).Count();
        }
        Report("vector_recall_at_10", found / (double)(queries * limit), "share");
    }

    private static float Dot(ReadOnlySpan<float> left, ReadOnlySpan<float> right)
    {
        var sum = Vector<float>.Zero;
        for (var i = 0; i <= left.Length - Vector<float>.Count; i += Vector<float>.Count)
        {
            sum += new Vector<float>(left[i..]) * new Vector<float>(right[i..]);
        }
        return Vector.Sum(sum); // 384 dimensions leave no rest
    }

    private static async ValueTask<IndexEngine> PassageEngineAsync(
        IndexStoreBase store, SyntheticEmbeddings? provider, int passages, Recorder events)
    {
        var builder = EngineBuilder.Create().UseStore(store).UseEvents(events);
        var engine = await (provider is null ? builder : builder.UseEmbeddings(provider)).OpenAsync();
        engine.SetCollection(new CollectionSpec(Collection, [ConnectorSource.Create(SourceId, new PassageConnector(passages))]));
        return engine;
    }

    // ---------------------------------------------------------------- 2. search, PostgreSQL

    private static async Task PostgresPrepareAsync(string set, int passages)
    {
        await using var source = PostgresSource();
        await using var engine = await PassageEngineAsync(
            new PostgreSqlIndexStore(source, PostgresSchema(set, passages)), new SyntheticEmbeddings(set), passages, new Recorder());
        await BuildPassagesAsync(engine, passages);
        Report("store_size", ((await engine.Store!.GetStatisticsAsync(Collection)).SizeBytes ?? 0) / Megabyte, "MB");
    }

    private static async Task PostgresSearchAsync(string set, int passages, bool approximate)
    {
        var provider = new SyntheticEmbeddings(set);
        await using var source = PostgresSource();
        var store = new PostgreSqlIndexStore(source, PostgresSchema(set, passages)) { ApproximateVectorSearchThreshold = approximate ? 0 : null };
        await using var engine = await PassageEngineAsync(store, provider, passages, new Recorder());
        var maintain = Stopwatch.StartNew();
        await store.MaintainVectorIndexAsync(Collection, provider.Space.Id);
        Report("maintain_vector_index", maintain.Elapsed.TotalSeconds, "s");
        await AllLatenciesAsync(engine);
        await ReportRecallAsync(store, provider);
        Report("store_size", ((await store.GetStatisticsAsync(Collection)).SizeBytes ?? 0) / Megabyte, "MB");
    }

    private static NpgsqlDataSource PostgresSource() => NpgsqlDataSource.Create(
        Environment.GetEnvironmentVariable(PostgresVariable) ?? throw new InvalidOperationException(PostgresVariable + " is not set."));

    private static string PostgresSchema(string set, int passages) => string.Create(CultureInfo.InvariantCulture, $"benchmark_{set}_{passages}");

    // ---------------------------------------------------------------- 2. limits of the in-memory index

    /// <summary>One index over generated vectors: what it holds, what loading it takes, and whether it loads at all.</summary>
    private static async Task VectorLimitAsync(int count)
    {
        await using var store = new SyntheticVectorStore(count, SyntheticEmbeddings.Dimensions);
        await store.OpenAsync();
        var budget = new VectorMemoryBudget(long.MaxValue);
        using var index = new InMemoryVectorIndex(store, "c", "m", new InMemoryVectorIndexOptions { Budget = budget });
        using var memory = new MemoryWatch();
        var query = SyntheticVectorStore.RandomVector(new Random(1), SyntheticEmbeddings.Dimensions);
        var watch = Stopwatch.StartNew();
        try
        {
            await index.SearchAsync(query, 10);
        }
        catch (OutOfMemoryException exception)
        {
            Report("loads", 0, "0/1", exception.GetType().Name);
            Report("time_until_failure", watch.Elapsed.TotalSeconds, "s");
            ReportMemory(memory);
            return;
        }
        Report("loads", 1, "0/1");
        Report("first_search", watch.Elapsed.TotalSeconds, "s", "includes generating the vectors");
        ReportMemory(memory);
        Report("vector_index", budget.LoadedBytes / Megabyte, "MB");
        Report("bytes_per_vector", budget.LoadedBytes / (double)count, "bytes");
        GC.Collect();
        Report("working_set_after_collection", Environment.WorkingSet / Megabyte, "MB");
        var times = new double[50];
        for (var i = 0; i < times.Length; i++)
        {
            watch.Restart();
            await index.SearchAsync(query, 10);
            times[i] = watch.Elapsed.TotalMilliseconds;
        }
        ReportLatencies("vector", times);
    }

    /// <summary>What a search costs when the index is larger than its budget (in megabytes).</summary>
    private static async Task VectorBudgetAsync(int count, int megabytes)
    {
        await using var store = new SyntheticVectorStore(count, SyntheticEmbeddings.Dimensions);
        await store.OpenAsync();
        var budget = new VectorMemoryBudget(megabytes * 1024L * 1024);
        using var index = new InMemoryVectorIndex(store, "c", "m", new InMemoryVectorIndexOptions { Budget = budget });
        using var memory = new MemoryWatch();
        var query = SyntheticVectorStore.RandomVector(new Random(1), SyntheticEmbeddings.Dimensions);
        await index.SearchAsync(query, 10);
        var times = new double[5];
        for (var i = 0; i < times.Length; i++)
        {
            var watch = Stopwatch.StartNew();
            await index.SearchAsync(query, 10);
            times[i] = watch.Elapsed.TotalMilliseconds;
        }
        Report("search_p50", Statistics.Percentile(times, 0.5), "ms", "includes generating the vectors");
        Report("full_loads", index.FullLoads, "loads", "for 6 searches");
        Report("kept_in_budget", budget.LoadedBytes / Megabyte, "MB");
        ReportMemory(memory);
    }

    // ---------------------------------------------------------------- 3. sizes

    private static async Task SizesAsync(string work, int passages)
    {
        var path = NewFile(work);
        try
        {
            await using (var engine = await PassageEngineAsync(new SqliteIndexStore(path), null, passages, new Recorder()))
            {
                await BuildPassagesAsync(engine, passages);
            }
            var text = 0L;
            for (var number = 0; number < passages / PassageConnector.PassagesPerDocument; number++)
            {
                text += System.Text.Encoding.UTF8.GetByteCount(PassageConnector.TextOf(number));
            }
            Report("text", text / Megabyte, "MB", "UTF-8");
            await ReportSizeAsync(path, "without_vectors", work);
            await using (var store = new SqliteIndexStore(path))
            {
                await store.OpenAsync();
                await WriteVectorsAsync(store, new SyntheticEmbeddings("random"));
            }
            await ReportSizeAsync(path, "with_vectors", work);
        }
        finally
        {
            Delete(path);
        }
    }

    private static async Task ReportSizeAsync(string path, string name, string work)
    {
        Report("store_" + name, StoreBytes(path) / Megabyte, "MB");
        var edition = NewFile(work);
        try
        {
            await using (var store = new SqliteIndexStore(path))
            {
                await store.OpenAsync();
                var watch = Stopwatch.StartNew();
                await store.SealAsync(edition);
                Report("seal_" + name, watch.Elapsed.TotalSeconds, "s");
            }
            Report("edition_" + name, StoreBytes(edition) / Megabyte, "MB");
        }
        finally
        {
            Delete(edition);
        }
    }

    // ---------------------------------------------------------------- 5. rebuild and swap

    private static async Task RebuildAsync(string work, int passages, bool searches, bool vectors)
    {
        var path = NewFile(work);
        File.Copy(Prepared(work, vectors ? "random" : NoVectors, passages), path);
        try
        {
            var before = StoreBytes(path);
            Report("store_before", before / Megabyte, "MB");
            var events = new Recorder();
            var provider = vectors ? new SyntheticEmbeddings("random") : null;
            await using (var engine = await PassageEngineAsync(new SqliteIndexStore(path), provider, passages, events))
            {
                if (searches)
                {
                    await LatenciesAsync(engine, SearchMode.Hybrid, "hybrid_idle", Terms);
                }
                using var memory = new MemoryWatch();
                using var done = new CancellationTokenSource();
                var disk = PeakStoreBytesAsync(path, done.Token);
                var searching = searches ? SearchUntilAsync(engine, done.Token) : Task.FromResult<double[]>([]);
                events.Clear();
                var processor = ProcessorSeconds();
                var watch = Stopwatch.StartNew();
                var result = await engine.RebuildAsync(Collection);
                var total = watch.Elapsed;
                processor = ProcessorSeconds() - processor;
                await done.CancelAsync();
                var peak = await disk;
                var times = await searching;
                Check(result.Run);
                if (!result.IsSwapped || result.CleanupException is not null)
                {
                    throw new InvalidOperationException("The rebuild was not finished: " + result.CleanupException?.GetType().Name);
                }
                Report("time", total.TotalSeconds, "s");
                Report("processor_time", processor, "s", searches ? "with the searches" : "");
                ReportPhases(events, total);
                ReportMemory(memory);
                Report("extra_disk_peak", (peak - before) / Megabyte, "MB", "sampled every 100 ms");
                if (searches)
                {
                    Report("searches", times.Length, "searches");
                    ReportLatencies("hybrid_during_rebuild", times);
                    Report("hybrid_during_rebuild_max", times.Max(), "ms");
                }
            }
            Report("store_after", StoreBytes(path) / Megabyte, "MB");
        }
        finally
        {
            Delete(path);
        }
    }

    private static Task<long> PeakStoreBytesAsync(string path, CancellationToken done) => Task.Run(async () =>
    {
        var peak = 0L;
        while (!done.IsCancellationRequested)
        {
            peak = Math.Max(peak, StoreBytes(path));
            await Task.Delay(100, CancellationToken.None);
        }
        return Math.Max(peak, StoreBytes(path));
    });

    /// <summary>One search after the other, with a pause of 50 ms.</summary>
    private static Task<double[]> SearchUntilAsync(IndexEngine engine, CancellationToken done) => Task.Run(async () =>
    {
        var times = new List<double>();
        var random = new Random(4712);
        while (!done.IsCancellationRequested)
        {
            var text = Terms(random);
            var watch = Stopwatch.StartNew();
            await AnswerAsync(engine, SearchMode.Hybrid, text);
            times.Add(watch.Elapsed.TotalMilliseconds);
            await Task.Delay(50, CancellationToken.None);
        }
        return times.ToArray();
    });

    private static void ReportPhases(Recorder events, TimeSpan total)
    {
        var phases = new List<(RebuildPhase Phase, TimeSpan Start)>();
        foreach (var (item, time) in events.All)
        {
            if (item is RebuildProgress step && (phases.Count == 0 || phases[^1].Phase != step.Phase))
            {
                phases.Add((step.Phase, time));
            }
        }
        for (var i = 0; i < phases.Count; i++)
        {
            var end = i + 1 < phases.Count ? phases[i + 1].Start : phases[0].Start + total;
            Report("phase_" + phases[i].Phase.ToString().ToLowerInvariant(), (end - phases[i].Start).TotalSeconds, "s");
        }
    }

    // ---------------------------------------------------------------- helpers

    private static void Report(string metric, double value, string unit, string note = "") => Console.WriteLine(
        ResultPrefix + string.Join('\t', metric, value.ToString("0.####", CultureInfo.InvariantCulture), unit, note));

    private static void ReportMemory(MemoryWatch memory)
    {
        Report("working_set_start", memory.StartBytes / Megabyte, "MB");
        Report("working_set_peak", MemoryWatch.PeakBytes / Megabyte, "MB");
        if (memory.PeakChildrenBytes > 0)
        {
            Report("helper_process_peak", memory.PeakChildrenBytes / Megabyte, "MB", "sampled four times a second");
        }
    }

    /// <summary>The processor time of this process so far. Unlike the wall time it hardly depends on the disk and on other programs.</summary>
    private static double ProcessorSeconds()
    {
        using var process = Process.GetCurrentProcess();
        return process.TotalProcessorTime.TotalSeconds;
    }

    private static void Check(IndexRunResult run)
    {
        if (run.Run.State != IndexRunState.Completed || run.Warnings.Count > 0)
        {
            throw new InvalidOperationException($"The run ended {run.Run.State}.", run.Exception);
        }
    }

    private static string Prepared(string work, string set, int passages) =>
        Path.Combine(work, string.Create(CultureInfo.InvariantCulture, $"prepared-{set}-{passages}.db"));

    private static string NewFile(string work) => Path.Combine(work, "run-" + Guid.NewGuid().ToString("N") + ".db");

    private static int Number(string text) => int.Parse(text, CultureInfo.InvariantCulture);

    private static string[] FilesOf(string path) => [path, path + "-wal", path + "-shm"];

    private static long StoreBytes(string path) =>
        FilesOf(path).Select(file => new FileInfo(file)).Where(file => file.Exists).Sum(file => file.Length);

    private static void Delete(string path)
    {
        foreach (var file in FilesOf(path))
        {
            File.Delete(file);
        }
    }

    /// <summary>The events of the runs. Searches are timed outside.</summary>
    private sealed class Recorder : IEngineEventSink
    {
        private readonly Lock _gate = new();
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private readonly List<(EngineEvent, TimeSpan)> _events = [];

        public (EngineEvent Event, TimeSpan Time)[] All
        {
            get
            {
                lock (_gate)
                {
                    return [.. _events];
                }
            }
        }

        public void Publish(EngineEvent engineEvent)
        {
            if (engineEvent is StageMeasured { Stage: EngineStage.Search })
            {
                return;
            }
            lock (_gate)
            {
                _events.Add((engineEvent, _clock.Elapsed));
            }
        }

        public void Clear()
        {
            lock (_gate)
            {
                _events.Clear();
            }
        }
    }
}
