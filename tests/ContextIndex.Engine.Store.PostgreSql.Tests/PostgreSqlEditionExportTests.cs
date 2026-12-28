// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Security.Cryptography;
using System.Text.Json;
using ContextIndex.Engine.EditionTool;
using ContextIndex.Engine.Facts;
using ContextIndex.Engine.Storage;
using ContextIndex.Engine.Store.Sqlite;

namespace ContextIndex.Engine.Store.PostgreSql.Tests;

/// <summary><c>export-postgres</c>: a PostgreSQL index becomes a signed SQLite edition, read with a role that can only read.</summary>
public sealed class PostgreSqlEditionExportTests : IAsyncDisposable
{
    private const string Rebuilt = "engine.version.x.1";
    private static readonly Guid Source = Guid.Parse("c4b7e2a9-18d3-4f6a-b0c5-7a2e9d8f1c36");

    private readonly PostgreSqlStoreFactory _factory = new();
    private readonly PostgreSqlReader _reader = new();
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "contextindex-engine-tests", Guid.NewGuid().ToString("N"));
    private readonly MemoryKeyFiles _files = new();
    private readonly StringWriter _output = new();
    private readonly StringWriter _error = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_exported_edition_is_verified_and_has_the_content_of_the_PostgreSQL_index()
    {
        await using var owner = (PostgreSqlIndexStore)_factory.Create("export");
        await owner.OpenAsync(cancellationToken: Ct);
        await FillAsync(owner);
        await using var source = await _reader.CreateAsync(owner.Schema);
        _files.Variables["CONNECTION"] = _reader.ConnectionString;
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        _files.Files["key"] = key.ExportPkcs8PrivateKeyPem();
        Directory.CreateDirectory(_folder);
        var edition = Path.Combine(_folder, "books.edition");

        var exit = await RunAsync(
        [
            "export-postgres", "--connection-env", "CONNECTION", "--schema", owner.Schema, "--collection", "c", "--collection", "r",
            "--edition", edition, "--key", "key", "--publisher", "Press", "--meta-key", "host",
        ]);

        Assert.True(exit == 0, _error.ToString());
        Assert.Equal([edition], Directory.GetFiles(_folder));
        var trusted = new TrustedEditionKey(new EcdsaEditionSigner(key).PublicKey, "Press");
        var verification = await EditionVerifier.VerifyAsync(edition, [trusted], cancellationToken: Ct);
        Assert.Equal(EditionStatus.Valid, verification.Status);
        Assert.True(verification.IsContentRead);
        Assert.Equal(
            [new EditionCollection("c", 3, 4), new EditionCollection("r", 1, 1)],
            verification.Manifest!.Collections);
        Assert.Equal(4, verification.Manifest.Vectors);
        var model = Assert.Single(verification.Manifest.EmbeddingModels!);
        Assert.Equal(("m", 3, 4L), (model.Id, model.Dimensions, model.Vectors));
        Assert.Equal(["c", "r"], model.Collections);

        await using var sqlite = new SqliteIndexStore(edition);
        var info = await sqlite.OpenAsync(StoreOpenMode.ReadOnly, cancellationToken: Ct);
        Assert.Equal(Events.EngineFormat.Current, info.FormatFingerprint);
        foreach (var collection in new[] { "c", Rebuilt })
        {
            Assert.Equal(await ContentAsync(owner, collection), await ContentAsync(sqlite, collection));
        }
        Assert.Equal("value of the host", await sqlite.GetMetaAsync("host", Ct));
        Assert.Null(await sqlite.GetMetaAsync("not named", Ct));

        await using var engine = await EngineBuilder.Create()
            .UseStore(new SqliteIndexStore(edition), StoreOpenMode.ReadOnly)
            .OpenAsync(Ct);
        // A rebuilt collection is found by its id, through the version the engine recorded in the source.
        var found = await engine.SearchAsync(new SearchQuery("harbour", ["r"], SearchMode.Keyword), Ct);
        Assert.Single(found.Hits);
    }

    [Fact]
    public async Task A_missing_collection_ends_with_an_explanation_and_leaves_no_file()
    {
        await using var owner = (PostgreSqlIndexStore)_factory.Create("missing");
        await owner.OpenAsync(cancellationToken: Ct);
        await FillAsync(owner);
        _files.Variables["CONNECTION"] = PostgreSqlTestServer.ConnectionString(_ => { });
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        _files.Files["key"] = key.ExportPkcs8PrivateKeyPem();
        Directory.CreateDirectory(_folder);

        var exit = await RunAsync(
        [
            "export-postgres", "--connection-env", "CONNECTION", "--schema", owner.Schema, "--collection", "c", "--collection", "typo",
            "--edition", Path.Combine(_folder, "books.edition"), "--key", "key", "--publisher", "Press",
        ]);

        Assert.Equal(2, exit);
        Assert.Contains("no document in the collection typo", _error.ToString(), StringComparison.Ordinal);
        Assert.Empty(Directory.GetFiles(_folder));
    }

    public async ValueTask DisposeAsync()
    {
        await _factory.DisposeAsync();
        await _reader.DisposeAsync();
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    private Task<int> RunAsync(string[] args) => new EditionCommands(_output, _error, _files).RunAsync(args, Ct);

    private static async Task FillAsync(PostgreSqlIndexStore store)
    {
        await store.SetFormatFingerprintAsync(Events.EngineFormat.Current, Ct);
        await store.UpsertDocumentsAsync(
        [
            Document("c", "a", "the river flows north", "over the bridge") with
            {
                Title = "A", Language = "en", ChangeToken = "1", AnalyzerFingerprint = "text/1",
                Attributes = new Dictionary<string, string> { ["author"] = "someone" },
            },
            Document("c", "ملف", "النص عن النهر") with { Language = "ar" },
            Document("c", "z", "nothing\0special") with
            {
                FactSets =
                [
                    new FactSet("reader", "1",
                    [
                        new DocumentFact("thing", "bridge") { Name = "Bridge", Lines = new LineRange(1, 2) },
                        new DocumentFact("thing", "use") { Target = "bridge", Link = new FactLink("found") { CollectionId = "c", Key = "a" } },
                    ]),
                ],
            },
            Document(Rebuilt, "h", "the harbour"),
        ], Ct);
        foreach (var collection in new[] { "c", Rebuilt })
        {
            var pending = (await store.GetPendingEmbeddingsPageAsync(collection, "m", null, 100, Ct)).Items;
            var taken = collection == "c" ? 3 : 1;
            await store.StoreEmbeddingsAsync(
                collection, "m", [.. pending.Take(taken).Select((p, i) => new ChunkEmbedding(p.ChunkId, new float[] { 1, i, 0.25f }))], Ct);
        }
        await store.ReplaceGraphAsync(
            "c", new GraphData([new GraphNode("n1", "file", "a"), new GraphNode("n2", "file", "z")], [new GraphEdge("n1", "n2", "uses")]), Ct);
        await store.SetMetaAsync("engine.vector-space.c", "space of c", Ct);
        await store.SetMetaAsync(
            "engine.collection.r.versions",
            $$"""{"Live":{"StoredId":"{{Rebuilt}}","Format":"{{Events.EngineFormat.Current}}"},"LastNumber":1}""", Ct);
        await store.SetMetaAsync("host", "value of the host", Ct);
        await store.SetMetaAsync("not named", "stays behind", Ct);
    }

    /// <summary>Everything a collection holds, without the ids, which each store gives itself.</summary>
    private static async Task<string> ContentAsync(IndexStoreBase store, string collection)
    {
        var writer = new Collector();
        await store.ExportAsync(collection, writer, Ct);
        var documents = writer.Documents.OrderBy(d => d.Document.Key, StringComparer.Ordinal).ToArray();
        Assert.NotEmpty(documents);
        return JsonSerializer.Serialize(new
        {
            Documents = documents.Select(d => new
            {
                d.Document,
                Vectors = d.Vectors.OrderBy(v => v.ChunkOrdinal).Select(v => new { v.ChunkOrdinal, v.Model, Values = v.Vector.ToArray() }),
            }),
            Graph = await store.GetGraphAsync(collection, Ct),
            Space = await store.GetMetaAsync("engine.vector-space." + collection, Ct),
        });
    }

    private static IndexDocument Document(string collection, string key, params string[] texts) => new()
    {
        CollectionId = collection, SourceId = Source, Key = key, Kind = DocumentKind.Text,
        ContentHash = ContentHash.Compute(string.Concat(texts)),
        Chunks = [.. texts.Select((text, i) => new DocumentChunk(i, text))],
    };

    private sealed class Collector : IStoreExportWriter
    {
        public List<ExportedDocument> Documents { get; } = [];

        public ValueTask WriteAsync(ExportedDocument document, CancellationToken cancellationToken)
        {
            Documents.Add(document);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class MemoryKeyFiles : KeyFiles
    {
        public Dictionary<string, string> Files { get; } = [];

        public Dictionary<string, string> Variables { get; } = [];

        public override Task<string> ReadAsync(string path, CancellationToken cancellationToken) => Task.FromResult(Files[path]);

        public override string? Environment(string name) => Variables.GetValueOrDefault(name);
    }
}
