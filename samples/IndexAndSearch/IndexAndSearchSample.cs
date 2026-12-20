// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0
using System.Globalization;
using ContextIndex.Engine;
using ContextIndex.Engine.Files;
using ContextIndex.Engine.Store.Sqlite;

namespace ContextIndex.Samples.IndexAndSearch;

/// <summary>Indexes a folder into an SQLite file and searches it by keyword. No model, no network.</summary>
public static class IndexAndSearchSample
{
    // The id of the folder in the index. It is yours: keep it, so that the next run finds the documents it indexed.
    private static readonly Guid SourceId = Guid.Parse("6f0c1f8e-5a53-4a36-9d0e-0d0f7a1f2b11");

    /// <summary>Runs the sample. Arguments: the folder to index, then the search texts (both optional).</summary>
    public static async Task<int> RunAsync(string[] args, TextWriter output, CancellationToken cancellationToken = default)
    {
        var folder = Path.GetFullPath(args.Length > 0 ? args[0] : Path.Combine(AppContext.BaseDirectory, "IndexAndSearch-data"));
        string[] queries = args.Length > 1 ? args[1..] : ["quarterly budget", "الميزانية"];
        if (!Directory.Exists(folder))
        {
            await output.WriteLineAsync($"Folder not found: {Path.GetFileName(folder)}");
            return 2;
        }

        // The index is one SQLite file. A real application keeps it in its data folder; here it is deleted at the end.
        var work = Path.Combine(Path.GetTempPath(), "contextindex-sample-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        try
        {
            await using (var engine = await EngineBuilder.Create()
                .UseStore(new SqliteIndexStore(Path.Combine(work, "index.db")))
                .OpenAsync(cancellationToken))
            {
                // One collection with one folder. ScanPolicy.Documents reads text, Markdown and the other document files.
                engine.SetCollection(new CollectionSpec("notes", [FileSource.Create(SourceId, folder, ScanPolicy.Documents)]));

                var run = await engine.SyncAsync("notes", cancellationToken: cancellationToken);
                var documents = run.Sources.Sum(source => source.Documents.Extracted);
                var rejected = run.Sources.Sum(source => source.Documents.Rejected.Count);
                await output.WriteLineAsync($"Indexed {documents} documents ({rejected} rejected), run {run.Run.State}.");

                // The second run finds nothing to do: unchanged documents are skipped by their change token.
                var again = await engine.SyncAsync("notes", cancellationToken: cancellationToken);
                var unchanged = again.Sources.Sum(source => source.Documents.Skipped + source.Documents.Unchanged);
                await output.WriteLineAsync($"Second run: {unchanged} documents unchanged.");

                foreach (var text in queries)
                {
                    // The default mode is hybrid: keyword search, plus search by meaning when the engine has vectors.
                    var result = await engine.SearchAsync(new SearchQuery(text, ["notes"]), cancellationToken);
                    await output.WriteLineAsync(string.Create(CultureInfo.InvariantCulture, $"Search \"{text}\": {result.Hits.Count} hits"));
                    foreach (var hit in result.Hits)
                    {
                        await output.WriteLineAsync($"  {hit.Citation.Passage.DocumentKey} [{hit.Citation.Location}] {Shorten(hit.Text)}");
                    }
                }
            }
            return 0;
        }
        finally
        {
            TryDelete(work);
        }
    }

    private static string Shorten(string text)
    {
        var line = string.Join(' ', text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        return line.Length <= 70 ? line : line[..70] + "...";
    }

    private static void TryDelete(string folder)
    {
        try
        {
            Directory.Delete(folder, recursive: true);
        }
        catch (IOException)
        {
            // A file that is still open is left to the temporary folder cleanup.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
