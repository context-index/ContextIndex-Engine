// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Events;
using ContextIndex.Engine.Indexing;
using ContextIndex.Engine.Runs;
using ContextIndex.Engine.Storage;
using ContextIndex.Engine.Testing;
using ContextIndex.Engine.Text;
using static ContextIndex.Engine.Tests.Text.StructuredSamples;

namespace ContextIndex.Engine.Tests.Text;

/// <summary><see cref="ChunkerOptions.StructuredRecords"/> in the index pipeline.</summary>
public sealed class StructuredRecordsPipelineTests
{
    private const string Collection = "records";
    private static readonly Guid SourceId = Guid.Parse("1f0c5a3e-8d2b-4c61-b7e9-5a4d3c2b1a09");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Structured_documents_are_read_again_once_and_keep_their_records_whole()
    {
        await using var store = new InMemoryIndexStore();
        var opened = await EngineStoreOpener.OpenAsync(store, cancellationToken: Ct);
        var pipeline = new IndexPipeline(store, opened, new InMemoryRunJournal());
        var connector = new ScriptedConnector();
        var (csv, rows) = Csv(400);
        var json = NestedJson(60, 40);
        connector.Set("rows.csv", csv);
        connector.Set("store.json", json);
        connector.Set("notes.txt", string.Join("\n\n", Enumerable.Range(0, 60).Select(i => $"Paragraph {i} about nothing in particular.")));
        var structured = ChunkerOptions.Default with { StructuredRecords = true };

        var first = await RunAsync(ChunkerOptions.Default);
        var again = await RunAsync(ChunkerOptions.Default);
        var notes = await ChunksAsync("notes.txt");
        var on = await RunAsync(structured);
        var unchanged = await RunAsync(structured);

        Assert.Equal((3, 0), (first.Reindexed, first.Unchanged + first.Skipped));
        Assert.Equal(0, again.Reindexed);
        // A new setting reads everything once; other texts are cut as before.
        Assert.Equal(3, on.Reindexed);
        Assert.Equal(0, unchanged.Reindexed);
        Assert.Equal(notes.Select(chunk => chunk.TextHash), (await ChunksAsync("notes.txt")).Select(chunk => chunk.TextHash));

        var rowChunks = await ChunksAsync("rows.csv");
        Assert.All(rowChunks, chunk => Assert.Equal(["columns: " + CsvHeader], chunk.HeadingPath!));
        Assert.All(rows, row => Assert.Single(rowChunks, chunk => chunk.Text.Contains(row, StringComparison.Ordinal)));
        var jsonChunks = await ChunksAsync("store.json");
        Assert.Contains(jsonChunks, chunk => chunk.HeadingPath is ["store", "customers"]);
        Assert.Contains(jsonChunks, chunk => chunk.HeadingPath is ["store", "orders"]);
        foreach (var (key, text) in new[] { ("rows.csv", csv), ("store.json", json) })
        {
            var document = (await store.FindDocumentAsync(Collection, SourceId, key, Ct))!;
            Assert.Equal(text.TrimEnd('\n'), (await store.GetDocumentContentAsync(document.Id, Ct))!.TrimEnd('\n'));
        }

        // The index keeps no pointers: they come from the same text and settings again, by the ordinal of the passage.
        Assert.True(StructuredTextChunker.TryChunkJson(json, StructuredFormat.Json, structured, out var passages));
        Assert.Equal(
            passages.Select(passage => (passage.Chunk.Ordinal, passage.Chunk.Text.TrimEnd('\n'))),
            jsonChunks.Select(chunk => (chunk.Ordinal, chunk.Text.TrimEnd('\n'))));

        async Task<SyncResult> RunAsync(ChunkerOptions chunking)
        {
            var result = await pipeline.RunAsync(
                Collection, [ConnectorSource.Create(SourceId, connector) with { KeysArePaths = true, Chunking = chunking }], cancellationToken: Ct);
            Assert.Equal(IndexRunState.Completed, result.Run.State);
            return result.Sources[0].Documents;
        }

        async Task<IReadOnlyList<StoredChunk>> ChunksAsync(string key) => await store.GetDocumentChunkPageAsync(
            (await store.FindDocumentAsync(Collection, SourceId, key, Ct))!.Id, 0, IndexStoreBase.MaxListLimit, Ct);
    }
}
