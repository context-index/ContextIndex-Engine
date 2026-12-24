// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0
using ContextIndex.Engine;
using ContextIndex.Engine.Facts;
using ContextIndex.Engine.Files;
using ContextIndex.Engine.Store.Sqlite;

namespace ContextIndex.Samples.Facts;

/// <summary>
/// Stores what recipes and suppliers state beside their passages, asks who uses an ingredient, records what an unusual name means, and
/// follows the relations from a supplier to the recipes that depend on it.
/// </summary>
public static class FactsSample
{
    private static readonly Guid RecipesId = Guid.Parse("2f6b8d10-4c1e-4b7a-9d55-7a1c0e3f5b01");
    private static readonly Guid SuppliersId = Guid.Parse("2f6b8d10-4c1e-4b7a-9d55-7a1c0e3f5b02");

    /// <summary>Runs the sample. Every line of output goes to <paramref name="output"/>.</summary>
    public static async Task<int> RunAsync(TextWriter output, CancellationToken cancellationToken = default)
    {
        var data = Path.Combine(AppContext.BaseDirectory, "Facts-data");
        var work = Path.Combine(Path.GetTempPath(), "contextindex-sample-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        try
        {
            await using var engine = await EngineBuilder.Create()
                .UseStore(new SqliteIndexStore(Path.Combine(work, "index.db")))
                .AddFactExtractors([new KitchenFacts()])
                .OpenAsync(cancellationToken);
            engine.SetCollection(new CollectionSpec("recipes", [FileSource.Create(RecipesId, Path.Combine(data, "recipes"), ScanPolicy.Documents)]));
            engine.SetCollection(new CollectionSpec("suppliers", [FileSource.Create(SuppliersId, Path.Combine(data, "suppliers"), ScanPolicy.Documents)]));
            await IndexAsync(engine, output, cancellationToken);

            // Who uses saffron? Both collections are asked: a query shows only what the given collections state.
            var both = new SearchFilter(["recipes", "suppliers"]);
            var users = await engine.FindFactsAsync(
                new FactQuery(both) { Kinds = ["uses"], Targets = ["ingredient/saffron"] }, cancellationToken: cancellationToken);
            foreach (var use in users.Items)
            {
                await output.WriteLineAsync($"Saffron is used by {use.Fact.Key} ({use.DocumentKey}:{use.Fact.Lines!.Value.Start})");
            }

            // "curcuma" is what one recipe calls turmeric. The engine never guesses: this program knows it, and records it as a link.
            var open = await engine.FindFactsAsync(
                new FactQuery(both) { Targets = ["ingredient/curcuma"], Unlinked = true }, cancellationToken: cancellationToken);
            var turmeric = new FactLink("alias") { CollectionId = "suppliers", Key = "ingredient/turmeric" };
            var linked = await engine.Store!.SetFactLinksAsync(
                await engine.GetStoredCollectionIdAsync("recipes", cancellationToken: cancellationToken),
                [.. open.Items.Select(relation => new FactLinkUpdate(relation.Id, turmeric))],
                cancellationToken);
            await output.WriteLineAsync($"Linked: {linked} use of curcuma means turmeric.");

            // What depends on a supplier? Two steps: what it sells, and what uses that.
            var graph = await engine.WalkFactsAsync(
                new FactWalk(both, [new FactNode("suppliers", "supplier/spice-market")]) { Kinds = ["sells", "uses"], MaxDepth = 2 },
                cancellationToken: cancellationToken);
            var recipes = graph.Nodes.Where(node => node.Node.CollectionId == "recipes").Select(node => node.Node.Key).ToList();
            // The walk returns keys; the names are in the declarations.
            var names = await engine.FindFactsAsync(new FactQuery(both) { Kinds = ["recipe"], Keys = recipes }, cancellationToken: cancellationToken);
            await output.WriteLineAsync(
                "Without the Spice Market there is no " + string.Join(", no ", names.Items.Select(recipe => recipe.Fact.Name).Order(StringComparer.Ordinal)) + ".");

            // Nothing changed: no file is read and no fact is made again.
            await IndexAsync(engine, output, cancellationToken);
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

    private static async Task IndexAsync(IndexEngine engine, TextWriter output, CancellationToken cancellationToken)
    {
        foreach (var collection in engine.Collections.OrderBy(collection => collection.Id, StringComparer.Ordinal))
        {
            var run = await engine.SyncAsync(collection.Id, cancellationToken: cancellationToken);
            var documents = run.Sources[0].Documents;
            await output.WriteLineAsync(
                $"{collection.Id}: {documents.Reindexed} documents indexed, {documents.FactSets} sets of facts, {documents.Skipped} unchanged.");
        }
    }
}
