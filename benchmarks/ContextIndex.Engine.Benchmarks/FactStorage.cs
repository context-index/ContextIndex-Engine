// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Diagnostics;
using System.Globalization;
using ContextIndex.Engine.Facts;
using ContextIndex.Engine.Storage;
using ContextIndex.Engine.Store.Sqlite;
using Microsoft.Data.Sqlite;

namespace ContextIndex.Engine.Benchmarks;

/// <summary>
/// Facts in a SQLite file: what writing them costs beside the passages, the size of the file, and the time of the queries, with all facts in
/// one collection and spread over many (docs/MEASUREMENTS.md, "Facts of a document").
/// </summary>
internal static class FactStorage
{
    private const int FactsPerDocument = 100;
    private const int PassagesPerDocument = 5;
    private const int DocumentsPerWrite = 50;
    private static readonly Guid Source = Guid.Parse("5b7e0c1a-3d2f-4a6b-8c9d-0e1f2a3b4c02");

    public static async Task RunAsync(int facts, int collections)
    {
        var documents = facts / FactsPerDocument;
        var folder = Path.Combine(Path.GetTempPath(), "contextindex-facts", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"{documents * FactsPerDocument} facts, {documents} documents with {PassagesPerDocument} passages, {collections} collection(s)"));
            Console.WriteLine("| Metric | Value |\n|---|---:|");
            var plain = await WriteAsync(Path.Combine(folder, "plain.db"), documents, collections, withFacts: false);
            var path = Path.Combine(folder, "facts.db");
            var written = await WriteAsync(path, documents, collections, withFacts: true);
            Print("write without facts, s", plain.Seconds);
            Print("write with facts, s", written.Seconds);
            Print("file without facts, MB", plain.Megabytes);
            Print("file with facts, MB", written.Megabytes);
            await using var store = new SqliteIndexStore(path);
            await store.OpenAsync();
            await QueryAsync(store, documents, collections);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(folder, recursive: true);
        }
    }

    private static async Task<(double Seconds, double Megabytes)> WriteAsync(string path, int documents, int collections, bool withFacts)
    {
        var watch = new Stopwatch();
        await using (var store = new SqliteIndexStore(path))
        {
            await store.OpenAsync();
            // Collection after collection, as an application indexes its projects.
            foreach (var batch in Enumerable.Range(0, documents).Chunk(DocumentsPerWrite))
            {
                var prepared = batch.Select(number => Document(number, documents, collections, withFacts)).ToList();
                watch.Start();
                await store.UpsertDocumentsAsync(prepared);
                watch.Stop();
            }
        }
        SqliteConnection.ClearAllPools();
        return (watch.Elapsed.TotalSeconds, new FileInfo(path).Length / 1e6);
    }

    private static async Task QueryAsync(SqliteIndexStore store, int documents, int collections)
    {
        var all = new SearchFilter([.. Enumerable.Range(0, collections).Select(Collection)]);
        var last = new SearchFilter([Collection(collections - 1)]);
        (string Name, int Runs, Func<int, FactQuery> Query)[] queries =
        [
            ("by key", 500, i => new FactQuery(all) { Keys = [Key(i * 7919 % (documents * FactsPerDocument))] }),
            ("by target", 500, i => new FactQuery(all) { Targets = [Key(i * 7919 % (documents * FactsPerDocument))] }),
            ("by key, last collection", 500, i => new FactQuery(last) { Keys = [Key(i * 7919 % (documents * FactsPerDocument))] }),
            ("by exact name", 500, i => new FactQuery(all) { Name = Name(i * 7919 % (documents * FactsPerDocument)) }),
            ("by beginning of a name", 100, i => new FactQuery(all) { Name = $"item {i % 90 + 10}", NameMatch = FactNameMatch.Prefix }),
            ("target of 1 % of the facts, first page", 20, _ => new FactQuery(all) { Targets = ["popular"] }),
            ("target of 1 % of the facts, last collection", 20, _ => new FactQuery(last) { Targets = ["popular"] }),
            ("facts of one document", 200, i => new FactQuery(all)
            {
                Document = new FactDocumentRef(Collection(i * 7919 % documents * collections / documents), Source, DocumentKey(i * 7919 % documents)),
            }),
            ("undecided relations, first page", 20, _ => new FactQuery(all) { Unlinked = true }),
            ("undecided relations, last collection", 5, _ => new FactQuery(last) { Unlinked = true }),
            ("contains, first page", 5, _ => new FactQuery(all) { Name = "99", NameMatch = FactNameMatch.Contains }),
            ("contains, no match", 5, _ => new FactQuery(all) { Name = "not there", NameMatch = FactNameMatch.Contains }),
        ];
        foreach (var (name, runs, query) in queries)
        {
            await store.FindFactsAsync(query(0));
            var times = new List<double>();
            var found = 0;
            for (var i = 0; i < runs; i++)
            {
                var watch = Stopwatch.StartNew();
                found += (await store.FindFactsAsync(query(i))).Items.Count;
                times.Add(watch.Elapsed.TotalMilliseconds);
            }
            times.Sort();
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"| {name}: p50 / p95, ms ({(double)found / runs:0.#} facts) | {times[times.Count / 2]:0.00} / {times[(int)(times.Count * 0.95)]:0.00} |"));
        }
        await TimeAsync("versions of all sets of a source, ms", async () => await store.GetFactSetStatesAsync(Collection(0), Source));
        await TimeAsync("pending documents, none, ms", async () => await store.GetPendingFactsPageAsync(Collection(0), "reader", "1", null, 100));
        await TimeAsync("one document written again with its facts, ms", async () => await store.UpsertDocumentsAsync(
            [Document(0, documents, collections, true) with { ContentHash = ContentHash.Compute("changed") }]));
        await TimeAsync("all sets of a producer deleted in one collection, ms", async () => await store.DeleteFactSetsAsync(Collection(0), "reader"));
    }

    private static async Task TimeAsync(string name, Func<Task> action)
    {
        var watch = Stopwatch.StartNew();
        await action();
        Print(name, watch.Elapsed.TotalMilliseconds);
    }

    private static void Print(string name, double value) =>
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"| {name} | {value:0.0} |"));

    private static string Collection(int number) => string.Create(CultureInfo.InvariantCulture, $"collection-{number}");

    private static string DocumentKey(int number) => string.Create(CultureInfo.InvariantCulture, $"folder/document-{number}.md");

    private static string Key(int number) => string.Create(CultureInfo.InvariantCulture, $"kitchen/section-{number % 977}/item-{number}");

    private static string Name(int number) => string.Create(CultureInfo.InvariantCulture, $"Item {number}");

    private static IndexDocument Document(int number, int documents, int collections, bool withFacts)
    {
        var texts = Enumerable.Range(0, PassagesPerDocument).Select(i => string.Create(CultureInfo.InvariantCulture,
            $"Passage {i} of document {number}. ") + string.Join(' ', Enumerable.Range(0, 60).Select(w => "word" + (number * 31 + i * 17 + w * w) % 5_000)));
        return new IndexDocument
        {
            CollectionId = Collection((int)((long)number * collections / documents)),
            SourceId = Source,
            Key = DocumentKey(number),
            Kind = DocumentKind.Markdown,
            ContentHash = ContentHash.Compute(DocumentKey(number)),
            Chunks = [.. texts.Select((text, i) => new DocumentChunk(i, text))],
            FactSets = withFacts ? [new FactSet("reader", "1", [.. Enumerable.Range(0, FactsPerDocument).Select(i => Fact(number, i, documents))])] : null,
        };
    }

    // Half declarations, half relations; every hundredth fact points at the same key.
    private static DocumentFact Fact(int document, int index, int documents)
    {
        var number = document * FactsPerDocument + index;
        return index % 2 == 0
            ? new DocumentFact("item", Key(number)) { Name = Name(number), Parent = DocumentKey(document), Lines = new LineRange(index + 1, index + 3) }
            : new DocumentFact("uses", Key(number - 1))
            {
                Target = index == 1 ? "popular" : Key((int)((number * 48_271L) % ((long)documents * FactsPerDocument)) / 2 * 2),
                Lines = new LineRange(index + 1, index + 1),
                Certainty = 80,
            };
    }
}
