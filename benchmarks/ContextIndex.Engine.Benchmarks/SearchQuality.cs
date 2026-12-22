// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0
using System.Diagnostics;
using System.Globalization;
using ContextIndex.Engine.Analyzers.Documents;
using ContextIndex.Engine.Embeddings.Onnx;
using ContextIndex.Engine.Files;
using ContextIndex.Engine.Store.Sqlite;

namespace ContextIndex.Engine.Benchmarks;

/// <summary>
/// How many right passages keyword, semantic and hybrid search find with a real embedding model, per language of the query. The texts
/// are those of <see cref="SearchQualityCorpus"/>.
/// </summary>
internal static class SearchQuality
{
    public const string ModelId = "multilingual-e5-small";
    public const string Collection = "quality";

    private const int Limit = 10;
    private const int Repetitions = 5;

    private static readonly SearchMode[] Modes = [SearchMode.Keyword, SearchMode.Semantic, SearchMode.Hybrid];

    public static IEnumerable<QualitySet> Sets() =>
    [
        SearchQualityCorpus.Small(),
        SearchQualityCorpus.Cross(heldOut: false),
        SearchQualityCorpus.Cross(heldOut: true),
        .. SearchQualityCorpus.Languages.Select(SearchQualityCorpus.Monolingual),
        .. SearchQualityCorpus.Languages.Select(SearchQualityCorpus.Lookup),
    ];

    /// <summary>Prints one line per set, language and mode.</summary>
    /// <param name="models">The folder with the folder of the model.</param>
    public static async Task RunAsync(string models)
    {
        Console.WriteLine("| Set | Query language | Mode | Right / slots | First right (MRR) | Median (ms) |");
        Console.WriteLine("|---|---|---|---:|---:|---:|");
        await using var provider = new OnnxEmbeddingProvider(OnnxEmbeddingModels.Find(ModelId)!, new FolderModelSource(models));
        foreach (var set in Sets())
        {
            var folder = Directory.CreateTempSubdirectory("ci-engine-quality-").FullName;
            try
            {
                await using var engine = await OpenAsync(set, folder, provider);
                foreach (var mode in Modes)
                {
                    var results = new List<(string Language, int Found, int Slots, double Reciprocal, double Milliseconds)>();
                    foreach (var query in set.Queries)
                    {
                        var (keys, milliseconds) = await SearchAsync(engine, query, mode);
                        var (found, reciprocal) = Rate(keys, query.Right);
                        results.Add((query.Language, found, query.Right.Count, reciprocal, milliseconds));
                    }
                    var groups = results.GroupBy(result => result.Language).Select(group => (Language: group.Key, Results: group.ToList())).ToList();
                    if (groups.Count > 1)
                    {
                        groups.Add(("all", results));
                    }
                    foreach (var (language, rows) in groups)
                    {
                        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                            $"| {set.Name} | {language} | {mode} | {rows.Sum(r => r.Found)} / {rows.Sum(r => r.Slots)} | {rows.Average(r => r.Reciprocal):F3} | {rows.Select(r => r.Milliseconds).Order().ElementAt(rows.Count / 2):F1} |"));
                    }
                }
            }
            finally
            {
                Directory.Delete(folder, recursive: true);
            }
        }
    }

    /// <summary>Indexes a set in <paramref name="folder"/>.</summary>
    public static async Task<IndexEngine> OpenAsync(QualitySet set, string folder, OnnxEmbeddingProvider provider)
    {
        var files = Directory.CreateDirectory(Path.Combine(folder, "files")).FullName;
        foreach (var (key, text) in set.Documents)
        {
            await File.WriteAllTextAsync(Path.Combine(files, key), text);
        }
        var engine = await EngineBuilder.Create()
            .UseStore(new SqliteIndexStore(Path.Combine(folder, "index.db")))
            .AddAnalyzers(DocumentAnalyzers.Default)
            .UseEmbeddings(provider)
            .OpenAsync();
        var source = FileSource.Create(Guid.Parse("5b0e3f0c-2f0a-4c56-9a3f-0d0a6c1b7e21"), files, ScanPolicy.Documents with { RespectGitIgnore = false });
        engine.SetCollection(new CollectionSpec(Collection, [source]));
        var run = await engine.SyncAsync(Collection);
        if (run.Exception is not null || run.Run.Counts.Reindexed != set.Documents.Count)
        {
            throw new InvalidOperationException($"{set.Name}: {run.Run.Counts.Reindexed} of {set.Documents.Count} documents were indexed.", run.Exception);
        }
        return engine;
    }

    /// <summary>The right documents among as many hits as there are right ones, and 1 / the rank of the first right one.</summary>
    public static (int Found, double Reciprocal) Rate(IReadOnlyList<string> keys, IReadOnlyList<string> right)
    {
        var first = keys.Take(Limit).ToList().FindIndex(right.Contains);
        return (keys.Take(right.Count).Count(right.Contains), first < 0 ? 0 : 1.0 / (first + 1));
    }

    private static async Task<(string[] Keys, double Milliseconds)> SearchAsync(IndexEngine engine, QualityQuery query, SearchMode mode)
    {
        var times = new List<double>();
        string[] keys = [];
        for (var i = 0; i < Repetitions; i++)
        {
            var started = Stopwatch.GetTimestamp();
            var result = await engine.SearchAsync(new SearchQuery(query.Text, [Collection], mode) { Limit = Limit });
            times.Add(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            if (result.ModeUsed != mode || result.Warnings.Count > 0)
            {
                throw new InvalidOperationException($"The search did not run as {mode}: {string.Join(", ", result.Warnings.Select(w => w.Code))}");
            }
            keys = [.. result.Hits.Select(hit => hit.Citation.Passage.DocumentKey)];
        }
        return (keys, times.Order().ElementAt(Repetitions / 2));
    }
}
