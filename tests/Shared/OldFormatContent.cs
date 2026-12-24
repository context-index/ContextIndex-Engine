// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Text.Json;
using ContextIndex.Engine.Facts;
using ContextIndex.Engine.Searching;
using ContextIndex.Engine.Storage;

namespace ContextIndex.Engine.Testing;

/// <summary>
/// Everything a host can read of the content of tools/old-format-fixtures, one line each, through the public members of a store: what an
/// upgraded index must have exactly as a newly filled one.
/// </summary>
internal static class OldFormatContent
{
    private static readonly string[] Words = ["order", "invoice", "الطلب", "الفاتورة", "terms", "returns", "parse", "form", "sealed", "warehouse"];

    public static async Task<List<string>> ReadAsync(IndexStoreBase store, bool withFacts, CancellationToken cancellationToken)
    {
        var lines = new List<string>();
        void Add(string what, object? value) => lines.Add(what + " " + JsonSerializer.Serialize(value));

        Add("fingerprint", await store.GetFormatFingerprintAsync(cancellationToken));
        Add("meta", await store.GetMetaAsync("sample.key", cancellationToken));
        foreach (var collection in new[] { "notes", "code" })
        {
            var filter = new SearchFilter([collection]);
            var documents = await store.ListDocumentsAsync(new DocumentListQuery(collection) { Limit = 100 }, cancellationToken);
            foreach (var document in documents.Items.OrderBy(document => document.Id))
            {
                Add("document", document);
                foreach (var chunk in await store.GetDocumentChunkPageAsync(document.Id, 0, 100, cancellationToken))
                {
                    Add("chunk", chunk);
                }
                Add("sections", await store.GetSectionsAsync(document.Id, cancellationToken));
            }
            foreach (var model in new[] { "model-a", "model-b" })
            {
                Add("pending " + model, (await store.GetPendingEmbeddingsPageAsync(collection, model, null, 100, cancellationToken)).Items);
                var vectors = (await store.ReadVectorsAsync(collection, model, null, 100, cancellationToken)).Items;
                foreach (var vector in vectors)
                {
                    Add("vector " + model, vector);
                }
                Add("vector search " + model, await store.SearchVectorsAsync(
                    new VectorQuery(model, vectors[0].Vector, 20, filter), cancellationToken));
            }
            foreach (var word in Words)
            {
                var hits = await store.KeywordSearchAsync(new KeywordQuery(word, [word], filter), cancellationToken);
                Add("keyword " + word, hits.Select(hit => hit with { Score = Math.Round(hit.Score, 6) }));
            }
            Add("graph", await store.GetGraphAsync(collection, cancellationToken));
            if (withFacts)
            {
                foreach (var source in documents.Items.Select(document => document.SourceId).Distinct())
                {
                    Add("fact sets", await store.GetFactSetStatesAsync(collection, source, cancellationToken));
                }
                Add("facts", (await store.FindFactsAsync(new FactQuery(filter), cancellationToken)).Items);
            }
        }
        return lines;
    }
}
