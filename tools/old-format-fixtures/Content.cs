// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine;
using ContextIndex.Engine.Storage;
#if FACTS
using ContextIndex.Engine.Facts;
#endif

namespace OldFormatFixtures;

/// <summary>The invented content of every fixture, written with the public members of the earlier engine.</summary>
internal static class Content
{
    public static readonly DateTimeOffset Time = new(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);

    private static readonly Guid Folder = new("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Repository = new("22222222-2222-2222-2222-222222222222");

    public static async Task FillAsync(IndexStoreBase store)
    {
        await store.SetFormatFingerprintAsync("contextindex-engine-format-1");
        await store.SetMetaAsync("sample.key", "sample value");
        await store.UpsertDocumentsAsync(
        [
            Document("notes", Folder, "guide.md", "en",
                new DocumentChunk(0, "# Orders\nAn order is sent on Monday.") { Lines = new LineRange(1, 2), HeadingPath = ["Orders"] },
                new DocumentChunk(1, "## Invoices\nThe invoice follows the order.") { Lines = new LineRange(3, 4), HeadingPath = ["Orders", "Invoices"] },
                new DocumentChunk(2, "parseOrderForm reads the form.", "parseorderform parse order form reads the form")),
            Document("notes", Folder, "old.txt", "en",
                new DocumentChunk(0, "This note is deleted before the file is kept."), new DocumentChunk(1, "A second passage that goes too.")),
            Document("notes", Folder, "arabic.txt", "ar",
                new DocumentChunk(0, "يتم إرسال الطلب يوم الاثنين."), new DocumentChunk(1, "الفاتورة تتبع الطلب.")),
            Document("notes", Folder, "scan.pdf", null,
                new DocumentChunk(0, "Delivery terms: the order leaves the warehouse in two days.") { Page = 3 }),
            Document("code", Repository, "src/Order.cs", null,
                new DocumentChunk(0, "public sealed class Order { }") { Lines = new LineRange(1, 1) },
                new DocumentChunk(1, "public sealed class Invoice { }") { Lines = new LineRange(3, 3) }),
        ]);
        // Gaps in the ids, and a document that was replaced.
        await store.DeleteDocumentsAsync("notes", Folder, ["old.txt"]);
        await store.UpsertDocumentsAsync(
        [
            Document("notes", Folder, "scan.pdf", null,
                new DocumentChunk(0, "Delivery terms: the order leaves the warehouse in three days.") { Page = 3 },
                new DocumentChunk(1, "Returns are accepted for thirty days.") { Page = 4 }) with { ContentHash = "changed" },
        ]);

        // Every passage but the last one of each collection has a vector of the first model, two have one of a second.
        foreach (var collection in new[] { "notes", "code" })
        {
            var pending = await store.GetPendingEmbeddingsPageAsync(collection, "model-a", null, 100);
            var ids = pending.Items.Select(chunk => chunk.ChunkId).ToArray();
            await store.StoreEmbeddingsAsync(collection, "model-a", [.. ids.SkipLast(1).Select(id => new ChunkEmbedding(id, Vector(id, 384)))]);
            await store.StoreEmbeddingsAsync(collection, "model-b", [.. ids.Take(1).Select(id => new ChunkEmbedding(id, Vector(id, 8)))]);
        }

        var run = await store.BeginRunAsync("notes", Folder);
        await store.MarkSeenAsync(run, ["guide.md", "arabic.txt", "scan.pdf"]);
        await store.RemoveUnseenAsync(run);

        await store.ReplaceGraphAsync("code", new GraphData(
            [new GraphNode("order", "class", "Order") { SourceId = Repository, DocumentKey = "src/Order.cs" }, new GraphNode("invoice", "class", "Invoice")],
            [new GraphEdge("invoice", "order", "refers")]));

#if FACTS
        var written = await store.ReplaceFactSetsAsync("code",
        [
            new FactSetWrite(Repository, "src/Order.cs", "hash of src/Order.cs", new FactSet("fixture", "1",
            [
                new DocumentFact("symbol", "Order") { Name = "Order", Lines = new LineRange(1, 1) },
                new DocumentFact("symbol", "Invoice") { Name = "Invoice", Target = "Order", Lines = new LineRange(3, 3) },
            ])),
        ]);
        if (written.Written != 1)
        {
            throw new InvalidOperationException("The facts were not written.");
        }
#endif
    }

    /// <summary>A vector of its own for every passage, of length one.</summary>
    private static float[] Vector(long id, int dimensions)
    {
        var random = new Random((int)id);
        var vector = new float[dimensions];
        for (var i = 0; i < dimensions; i++)
        {
            vector[i] = (float)(random.NextDouble() - 0.5);
        }
        var length = MathF.Sqrt(vector.Sum(value => value * value));
        for (var i = 0; i < dimensions; i++)
        {
            vector[i] /= length;
        }
        return vector;
    }

    private static IndexDocument Document(
        string collection, Guid source, string key, string? language, params DocumentChunk[] chunks) => new()
        {
            CollectionId = collection,
            SourceId = source,
            Key = key,
            Kind = "file",
            ContentHash = "hash of " + key,
            ChangeToken = "token of " + key,
            Title = "Title of " + key,
            Language = language,
            AnalyzerFingerprint = "fixture-analyzer-1",
            Attributes = new Dictionary<string, string> { ["folder"] = collection },
            Chunks = chunks,
        };
}
