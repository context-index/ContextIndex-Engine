// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0
using ContextIndex.Engine;
using ContextIndex.Engine.Embeddings;
using ContextIndex.Engine.Embeddings.Onnx;
using ContextIndex.Engine.Files;
using ContextIndex.Engine.Searching;
using ContextIndex.Engine.Store.Sqlite;

namespace ContextIndex.Samples.SemanticSearch;

/// <summary>Indexes a folder, gives the passages vectors with a local ONNX model, and searches by meaning.</summary>
public static class SemanticSearchSample
{
    /// <summary>The model of this sample. Its files must be in <c>&lt;models folder&gt;/multilingual-e5-small</c>.</summary>
    public const string ModelId = "multilingual-e5-small";

    private static readonly Guid SourceId = Guid.Parse("0b5f4c3e-8f55-4a45-93d7-3c0d7f3a9a10");

    /// <summary>Runs the sample. Arguments: the models folder (required), then the search texts (optional).</summary>
    public static async Task<int> RunAsync(string[] args, TextWriter output, CancellationToken cancellationToken = default)
    {
        if (args.Length == 0 || !Directory.Exists(Path.Combine(args[0], ModelId)))
        {
            await output.WriteLineAsync($"Usage: SemanticSearch <models folder> [search text...]");
            await output.WriteLineAsync($"The folder must contain the model files in a folder named {ModelId} (see README.md).");
            return 2;
        }

        var folder = Path.Combine(AppContext.BaseDirectory, "SemanticSearch-data");
        string[] queries = args.Length > 1 ? args[1..] : ["a pet that likes sleeping in the sun", "how do I make dinner", "money and interest"];
        var work = Path.Combine(Path.GetTempPath(), "contextindex-sample-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        try
        {
            // The provider loads the model with the first call. The model files are yours: the engine downloads nothing.
            await using var provider = new OnnxEmbeddingProvider(OnnxEmbeddingModels.Find(ModelId)!, new FolderModelSource(args[0]));

            // The search embeds the query with the same provider, so that the vectors are in one space.
            var options = new EngineOptions { Search = new HybridSearchOptions { EmbedderFor = _ => provider.ToQueryEmbedder() } };
            await using var engine = await EngineBuilder.Create(options)
                .UseStore(new SqliteIndexStore(Path.Combine(work, "index.db")))
                .OpenAsync(cancellationToken);
            engine.SetCollection(new CollectionSpec("notes", [FileSource.Create(SourceId, folder, ScanPolicy.Documents)]));

            var run = await engine.SyncAsync("notes", cancellationToken: cancellationToken);
            await output.WriteLineAsync($"Indexed {run.Sources.Sum(source => source.Documents.Extracted)} documents.");

            // Indexing does not compute vectors: the new passages wait in the store until a CollectionEmbedder gives them theirs.
            var embedded = await new CollectionEmbedder(engine.Store!, provider).RunAsync("notes", cancellationToken: cancellationToken);
            await output.WriteLineAsync($"Embedded {embedded.Embedded} passages ({embedded.Failed} failed).");

            foreach (var text in queries)
            {
                var result = await engine.SearchAsync(new SearchQuery(text, ["notes"], SearchMode.Semantic) { Limit = 2 }, cancellationToken);
                await output.WriteLineAsync($"Search \"{text}\":");
                foreach (var hit in result.Hits)
                {
                    await output.WriteLineAsync($"  {hit.Citation.Passage.DocumentKey}");
                }
            }
            return 0;
        }
        finally
        {
            try
            {
                Directory.Delete(work, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
