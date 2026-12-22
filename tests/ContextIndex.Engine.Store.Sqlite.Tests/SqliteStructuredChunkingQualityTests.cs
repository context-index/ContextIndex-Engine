// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Globalization;
using ContextIndex.Engine.Events;
using ContextIndex.Engine.Indexing;
using ContextIndex.Engine.Runs;
using ContextIndex.Engine.Searching;
using ContextIndex.Engine.Storage;
using ContextIndex.Engine.Testing;
using ContextIndex.Engine.Tests.Text;
using ContextIndex.Engine.Text;
using static ContextIndex.Engine.Tests.Text.StructuredSamples;

namespace ContextIndex.Engine.Store.Sqlite.Tests;

/// <summary>
/// What structured records change for search, on invented documents: a nested JSON store, a CSV table of 5,000 rows and an event log in
/// JSON Lines, indexed by the pipeline into SQLite (full-text search with BM25) with the default chunking and with
/// <see cref="ChunkerOptions.StructuredRecords"/>. A query names one
/// record by its unique name and a field; it is answered when the first keyword hit holds the whole record. The numbers are written to the
/// test output (<c>docs/MEASUREMENTS.md</c>).
/// </summary>
[RequiresNative("SQLite")]
public sealed class SqliteStructuredChunkingQualityTests
{
    private const string Collection = "structured";
    private static readonly Guid SourceId = Guid.Parse("6b1d7c32-3f0e-4a57-9a37-2f6b5d0c9e11");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Structured_records_answer_record_queries_with_whole_records()
    {
        var json = NestedJson(400, 300);
        var (csv, rows) = Csv(5000);
        var (lines, events) = JsonLines(3000);
        (string Key, string Text)[] documents = [("store.json", json), ("customers.csv", csv), ("events.jsonl", lines)];

        var customers = ElementSpans(json, "customers").Select(span => json[span.Start..span.End]).ToArray();
        var orders = ElementSpans(json, "orders").Select(span => json[span.Start..span.End]).ToArray();
        var queries = new List<(string Document, string Query, string Record)>();
        for (var i = 0; i < 400; i += 7)
        {
            queries.Add(("store.json", Name("Jo", i) + " city", customers[i]));
        }
        for (var i = 3; i < 300; i += 7)
        {
            queries.Add(("store.json", Name("Or", i) + " items sku", orders[i]));
        }
        for (var i = 0; i < 5000; i += 50)
        {
            // Every 50th row has a line break inside its notes.
            queries.Add(("customers.csv", Name("Ce", i) + " balance", rows[i]));
        }
        for (var i = 1; i < 5000; i += 97)
        {
            queries.Add(("customers.csv", Name("Ce", i) + " balance", rows[i]));
        }
        for (var i = 0; i < 3000; i += 61)
        {
            queries.Add(("events.jsonl", Name("Ev", i) + " amount", events[i]));
        }

        // How many records a passage boundary cuts, by the chunkers alone.
        var spans = new Dictionary<string, List<(int Start, int End)>>
        {
            ["store.json"] = [.. ElementSpans(json, "customers"), .. ElementSpans(json, "orders")],
            ["customers.csv"] = SpansOf(csv, rows),
            ["events.jsonl"] = SpansOf(lines, events),
        };
        foreach (var (key, text) in documents)
        {
            var streamed = new StreamingTextChunker(LineClassifiers.ForFileName(key)).Read(new StringReader(text)).ToList();
            var structured = StructuredTextChunker.Chunk(text, StructuredTextChunker.FormatOfFileName(key));
            var cutBefore = CutSpans(streamed, spans[key], ChunkerOptions.DefaultMaxCharacters);
            var cutAfter = CutSpans(structured, spans[key], ChunkerOptions.DefaultMaxCharacters);
            TestContext.Current.SendDiagnosticMessage(string.Create(
                CultureInfo.InvariantCulture, $"{key}: {spans[key].Count} records, cut {cutBefore} before, {cutAfter} after"));
            Assert.Equal(0, cutAfter);
        }

        await using var factory = new SqliteStoreFactory();
        var before = await MeasureAsync(factory.Create("before"), ChunkerOptions.Default, documents, queries);
        var after = await MeasureAsync(factory.Create("after"), ChunkerOptions.Default with { StructuredRecords = true }, documents, queries);

        foreach (var document in documents.Select(document => document.Key))
        {
            TestContext.Current.SendDiagnosticMessage(string.Create(
                CultureInfo.InvariantCulture,
                $"{document}: answered {before.Answered[document]}/{before.Asked[document]} before, {after.Answered[document]}/{after.Asked[document]} after; passages {before.Passages[document]} / {after.Passages[document]}; with columns or path {before.WithContext[document]} / {after.WithContext[document]}"));
        }
        foreach (var document in documents.Select(document => document.Key))
        {
            Assert.True(after.Answered[document] >= before.Answered[document], document);
        }
        Assert.Equal(after.Asked["store.json"], after.Answered["store.json"]);
        Assert.Equal(after.Asked["customers.csv"], after.Answered["customers.csv"]);
        Assert.Equal(after.Asked["events.jsonl"], after.Answered["events.jsonl"]);
        Assert.True(after.Answered["store.json"] > before.Answered["store.json"]);
    }

    private static async Task<Measurement> MeasureAsync(
        IndexStoreBase created, ChunkerOptions chunking, (string Key, string Text)[] documents, List<(string Document, string Query, string Record)> queries)
    {
        await using var store = created;
        var opened = await EngineStoreOpener.OpenAsync(store, cancellationToken: Ct);
        var connector = new ScriptedConnector();
        foreach (var (key, text) in documents)
        {
            connector.Set(key, text);
        }
        var pipeline = new IndexPipeline(store, opened, new InMemoryRunJournal());
        var result = await pipeline.RunAsync(
            Collection, [ConnectorSource.Create(SourceId, connector) with { KeysArePaths = true, Chunking = chunking }], cancellationToken: Ct);
        Assert.Equal(IndexRunState.Completed, result.Run.State);

        var measurement = new Measurement();
        foreach (var (key, text) in documents)
        {
            var document = (await store.FindDocumentAsync(Collection, SourceId, key, Ct))!;
            // Nothing is lost on the way through the store.
            Assert.Equal(text.TrimEnd('\n'), (await store.GetDocumentContentAsync(document.Id, Ct))!.TrimEnd('\n'));
            var chunks = await store.GetDocumentChunkPageAsync(document.Id, 0, IndexStoreBase.MaxListLimit, Ct);
            measurement.Passages[key] = chunks.Count;
            measurement.WithContext[key] = chunks.Count(chunk => chunk.HeadingPath is { Count: > 0 });
            measurement.Asked[key] = 0;
            measurement.Answered[key] = 0;
        }
        using var searcher = new HybridSearcher(store);
        foreach (var (document, query, record) in queries)
        {
            var hits = (await searcher.SearchAsync(new SearchQuery(query, [Collection], SearchMode.Keyword), Ct)).Hits;
            measurement.Asked[document]++;
            if (hits.Count > 0 && hits[0].Citation.Passage.DocumentKey == document && hits[0].Text.Contains(record, StringComparison.Ordinal))
            {
                measurement.Answered[document]++;
            }
        }
        return measurement;
    }

    private sealed class Measurement
    {
        public Dictionary<string, int> Asked { get; } = [];
        public Dictionary<string, int> Answered { get; } = [];
        public Dictionary<string, int> Passages { get; } = [];
        public Dictionary<string, int> WithContext { get; } = [];
    }
}
