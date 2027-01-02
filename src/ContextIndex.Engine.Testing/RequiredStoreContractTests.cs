// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Text.Json;
using ContextIndex.Engine;
using ContextIndex.Engine.Embeddings;
using ContextIndex.Engine.Indexing;
using ContextIndex.Engine.Storage;
using ContextIndex.Engine.Vectors;
using Xunit;

namespace ContextIndex.Engine.Testing;

/// <summary>
/// REQUIRED store contract tests: every store must pass them, whatever its capabilities. A store's test project
/// derives one class from this with its factory.
/// </summary>
public abstract class RequiredStoreContractTests<TFactory> : StoreTestBase<TFactory>
    where TFactory : IStoreFactory, new()
{
    // ---------------------------------------------------------------- construction and open

    [Fact]
    public async Task Construction_and_open_succeed_whatever_the_capabilities()
    {
        var store = CreateStore();
        var capabilities = store.Capabilities;
        Assert.NotNull(capabilities);
        foreach (var feature in Enum.GetValues<StoreFeature>())
        {
            Assert.True(Enum.IsDefined(capabilities.Get(feature)));
        }
        var info = await store.OpenAsync(StoreOpenMode.ReadWrite, StoreUpgradePolicy.AllowUpgrades, Ct);
        Assert.False(info.WasReset);
        Assert.True(store.IsOpen);
    }

    [Fact]
    public async Task Members_fail_before_open()
    {
        var store = CreateStore();
        await Assert.ThrowsAsync<StoreNotOpenException>(async () => await store.UpsertDocumentsAsync([Doc("a")], Ct));
        await Assert.ThrowsAsync<StoreNotOpenException>(async () => await store.FindDocumentAsync(CollectionA, SourceA, "a", Ct));
        await Assert.ThrowsAsync<StoreNotOpenException>(async () => await store.GetMetaAsync("k", Ct));
    }

    [Fact]
    public async Task Fresh_storage_opened_with_NoUpgrades_fails_and_creates_nothing()
    {
        var store = CreateStore("fresh");
        await Assert.ThrowsAsync<StoreUnavailableException>(async () =>
            await store.OpenAsync(StoreOpenMode.ReadWrite, StoreUpgradePolicy.NoUpgrades, Ct));
        var readOnly = CreateStore("fresh");
        await Assert.ThrowsAsync<StoreUnavailableException>(async () =>
            await readOnly.OpenAsync(StoreOpenMode.ReadOnly, StoreUpgradePolicy.AllowUpgrades, Ct));
        var reopened = CreateStore("fresh");
        var info = await reopened.OpenAsync(StoreOpenMode.ReadWrite, StoreUpgradePolicy.AllowUpgrades, Ct);
        Assert.False(info.WasReset);
        Assert.Empty((await reopened.ListDocumentsAsync(new DocumentListQuery(CollectionA), Ct)).Items);
    }

    [Fact]
    public async Task Current_storage_opens_with_NoUpgrades_and_keeps_its_content()
    {
        var store = await OpenStoreAsync();
        await WriteAsync(store, Doc("kept"));
        await store.DisposeAsync();
        var again = CreateStore();
        var info = await again.OpenAsync(StoreOpenMode.ReadWrite, StoreUpgradePolicy.NoUpgrades, Ct);
        Assert.False(info.WasReset);
        Assert.NotNull(await again.FindDocumentAsync(CollectionA, SourceA, "kept", Ct));
    }

    [Fact]
    public async Task Format_fingerprint_round_trips_and_is_reported_at_open()
    {
        var store = await OpenStoreAsync();
        Assert.Null(await store.GetFormatFingerprintAsync(Ct));
        await store.SetFormatFingerprintAsync("engine-format-7", Ct);
        Assert.Equal("engine-format-7", await store.GetFormatFingerprintAsync(Ct));
        await store.DisposeAsync();
        var again = CreateStore();
        var info = await again.OpenAsync(StoreOpenMode.ReadWrite, StoreUpgradePolicy.AllowUpgrades, Ct);
        Assert.Equal("engine-format-7", info.FormatFingerprint);
    }

    // ---------------------------------------------------------------- meta

    [Fact]
    public async Task Meta_values_round_trip_and_null_removes()
    {
        var store = await OpenStoreAsync();
        const string key = "engine.run.0f4f.checkpoint";
        Assert.Null(await store.GetMetaAsync(key, Ct));
        await store.SetMetaAsync(key, "مفتاح 😀 \u0001", Ct);
        Assert.Equal("مفتاح 😀 \u0001", await store.GetMetaAsync(key, Ct));
        await store.SetMetaAsync("Checkpoint", "host key", Ct);
        Assert.Equal("host key", await store.GetMetaAsync("Checkpoint", Ct));
        await store.SetMetaAsync(key, null, Ct);
        Assert.Null(await store.GetMetaAsync(key, Ct));
    }

    // ---------------------------------------------------------------- round trip

    [Fact]
    public async Task Text_and_fields_round_trip_byte_exact()
    {
        var store = await OpenStoreAsync();
        string[] texts =
        [
            "\u200Fمرحبا بالعالم\u200E — Hello (world) ١٢٣ 123",
            "Türkçe: ğüşıöçİ; Deutsch: Größe; 中文；日本語のテキスト",
            "emoji 👩‍👩‍👧 🇸🇾 and controls \u0001\u001F\u007F\u0085 and tabs\tand\r\nnewlines",
            "الْكِتَابُ ـــ ﻻ ﷲ",
        ];
        var document = Doc("round-trip", texts, language: "ar") with
        {
            Title = "عنوان ‏Title",
            ChangeToken = "2026-12-18T10:00:00Z|1234",
            Attributes = new Dictionary<string, string> { ["schema"] = "dbo", ["قسم"] = "علوم" },
            Chunks =
            [
                new DocumentChunk(0, texts[0], searchText: "مرحبا بالعالم hello world") { HeadingPath = ["الفصل ١", "مقدمة"], Page = 1 },
                new DocumentChunk(1, texts[1]) { Lines = new LineRange(10, 20), HeadingPath = ["الفصل ١", "مقدمة"] },
                new DocumentChunk(5, texts[2]) { HeadingPath = ["Chapter 2"] },
                new DocumentChunk(9, texts[3]),
            ],
        };
        await WriteAsync(store, document);

        var stored = await store.FindDocumentAsync(CollectionA, SourceA, "round-trip", Ct);
        Assert.NotNull(stored);
        Assert.Equal(document.Title, stored.Title);
        Assert.Equal(document.ChangeToken, stored.ChangeToken);
        Assert.Equal(document.ContentHash, stored.ContentHash);
        Assert.Equal("ar", stored.Language);
        Assert.Equal("analyzer-1", stored.AnalyzerFingerprint);
        Assert.Equal(DocumentKind.Text, stored.Kind);
        Assert.Equal(4, stored.ChunkCount);
        Assert.Equal("علوم", stored.Attributes["قسم"]);
        Assert.Equal("dbo", stored.Attributes["schema"]);

        var chunks = await ChunksOfAsync(store, stored.Id);
        Assert.Equal([0, 1, 5, 9], chunks.Select(c => c.Ordinal));
        for (var i = 0; i < chunks.Count; i++)
        {
            Assert.Equal(document.Chunks[i].Text, chunks[i].Text);
            Assert.Equal(document.Chunks[i].TextHash, chunks[i].TextHash);
            Assert.Equal(document.Chunks[i].SearchText, chunks[i].SearchText);
            Assert.Equal(document.Chunks[i].Lines, chunks[i].Lines);
            Assert.Equal(document.Chunks[i].Page, chunks[i].Page);
            Assert.Equal(document.Chunks[i].HeadingPath ?? [], chunks[i].HeadingPath ?? []);
        }
        Assert.Equal(string.Join('\n', texts), await store.GetDocumentContentAsync(stored.Id, Ct));
        var sections = await store.GetSectionsAsync(stored.Id, Ct);
        Assert.Equal(2, sections.Count);
        Assert.Equal(["الفصل ١", "مقدمة"], sections[0].HeadingPath);
        Assert.Equal(0, sections[0].FirstOrdinal);
        Assert.Equal(5, sections[1].FirstOrdinal);
    }

    [Fact]
    public async Task Sections_have_their_level_and_the_lines_of_their_passages()
    {
        var store = await OpenStoreAsync();
        static DocumentChunk Chunk(int ordinal, int start, int end, params string[] path) =>
            new(ordinal, $"passage {ordinal}") { Lines = new LineRange(start, end), HeadingPath = path };
        await WriteAsync(store,
            Doc("book.md", [], kind: DocumentKind.Markdown) with
            {
                Chunks =
                [
                    new DocumentChunk(0, "preface") { Lines = new LineRange(1, 2) },
                    Chunk(1, 3, 5, "A"),
                    Chunk(2, 6, 9, "A", "B"),
                    Chunk(3, 10, 11, "A", "B", "C"),
                    // Text of A after its subsection.
                    Chunk(5, 12, 14, "A"),
                    Chunk(6, 15, 20, "D"),
                    // A heading path that comes again adds no section and extends none.
                    Chunk(8, 21, 22, "A", "B"),
                ],
            },
            Doc("slides.pptx", [], kind: DocumentKind.Presentation) with
            {
                Chunks =
                [
                    new DocumentChunk(0, "slide one") { HeadingPath = ["One"], Page = 1 },
                    new DocumentChunk(1, "slide one, notes") { HeadingPath = ["One"], Lines = new LineRange(3, 4), Page = 1 },
                    new DocumentChunk(2, "slide two") { HeadingPath = ["Two"], Page = 2 },
                ],
            });
        var book = await store.FindDocumentAsync(CollectionA, SourceA, "book.md", Ct);
        var sections = await store.GetSectionsAsync(book!.Id, Ct);
        Assert.Equal(["A", "A/B", "A/B/C", "D"], sections.Select(section => string.Join('/', section.HeadingPath)));
        Assert.Equal([1, 2, 3, 1], sections.Select(section => section.Level));
        Assert.Equal([1, 2, 3, 6], sections.Select(section => section.FirstOrdinal));
        Assert.Equal(
            [new LineRange(3, 14), new LineRange(6, 11), new LineRange(10, 11), new LineRange(15, 20)],
            sections.Select(section => section.Lines!.Value));

        // Without lines there is no line range, also when only a part of a section has some.
        var slides = await store.FindDocumentAsync(CollectionA, SourceA, "slides.pptx", Ct);
        var slideSections = await store.GetSectionsAsync(slides!.Id, Ct);
        Assert.Equal([("One", 1), ("Two", 1)], slideSections.Select(section => (section.HeadingPath[0], section.Level)));
        Assert.All(slideSections, section => Assert.Null(section.Lines));
    }

    [Fact]
    public async Task Documents_without_lines_headings_pages_or_paths_work()
    {
        var store = await OpenStoreAsync();
        await WriteAsync(store, Doc("table:dbo.Orders", ["CREATE TABLE Orders (Id int)"], kind: "table"),
            Doc("empty-document", []));
        var table = await store.FindDocumentAsync(CollectionA, SourceA, "table:dbo.Orders", Ct);
        Assert.NotNull(table);
        var chunk = Assert.Single(await ChunksOfAsync(store, table.Id));
        Assert.Null(chunk.Lines);
        Assert.Null(chunk.Page);
        Assert.Null(chunk.HeadingPath);
        Assert.Empty(await store.GetSectionsAsync(table.Id, Ct));
        var empty = await store.FindDocumentAsync(CollectionA, SourceA, "empty-document", Ct);
        Assert.NotNull(empty);
        Assert.Equal(0, empty.ChunkCount);
        Assert.Equal(string.Empty, await store.GetDocumentContentAsync(empty.Id, Ct));
    }

    [Fact]
    public async Task Get_documents_and_chunks_keep_the_requested_order_and_skip_missing_ids()
    {
        var store = await OpenStoreAsync();
        await WriteAsync(store, Doc("one", ["a", "b"]), Doc("two", ["c"]));
        var one = (await store.FindDocumentAsync(CollectionA, SourceA, "one", Ct))!;
        var two = (await store.FindDocumentAsync(CollectionA, SourceA, "two", Ct))!;
        var documents = await store.GetDocumentsAsync([two.Id, 987654, one.Id], Ct);
        Assert.Equal([two.Id, one.Id], documents.Select(d => d.Id));
        Assert.Equal(one.Id, (await store.GetDocumentAsync(one.Id, Ct))?.Id);
        Assert.Null(await store.GetDocumentAsync(987654, Ct));
        Assert.Null(await store.GetDocumentContentAsync(987654, Ct));
        var chunkIds = (await ChunksOfAsync(store, one.Id)).Select(c => c.Id).ToArray();
        var chunks = await store.GetChunksAsync([chunkIds[1], 987654, chunkIds[0]], Ct);
        Assert.Equal([chunkIds[1], chunkIds[0]], chunks.Select(c => c.Id));
        Assert.All(chunks, c => Assert.Equal(one.Id, c.DocumentId));
    }

    [Fact]
    public async Task Chunk_pages_are_ordered_by_ordinal()
    {
        var store = await OpenStoreAsync();
        await WriteAsync(store, Doc("long", [.. Enumerable.Range(0, 25).Select(i => $"chunk {i}")]));
        var document = (await store.FindDocumentAsync(CollectionA, SourceA, "long", Ct))!;
        var page = await store.GetDocumentChunkPageAsync(document.Id, 10, 5, Ct);
        Assert.Equal([10, 11, 12, 13, 14], page.Select(c => c.Ordinal));
        Assert.Equal("chunk 10", page[0].Text);
        Assert.Empty(await store.GetDocumentChunkPageAsync(document.Id, 25, 5, Ct));
    }

    // ---------------------------------------------------------------- keys

    [Theory]
    [MemberData(nameof(KeyVectors.ValidNames), MemberType = typeof(KeyVectors))]
    public async Task Valid_keys_are_stored_found_and_deleted_unchanged(string name)
    {
        var key = KeyVectors.Valid[name];
        var store = await OpenStoreAsync();
        await WriteAsync(store, Doc(key, ["text of " + name]));

        var found = await store.FindDocumentAsync(CollectionA, SourceA, key, Ct);
        Assert.NotNull(found);
        Assert.Equal(key, found.Key);
        var state = Assert.Single(await store.GetDocumentStatesAsync(CollectionA, SourceA, Ct));
        Assert.Equal(key, state.Key);
        var listed = Assert.Single((await store.ListDocumentsAsync(new DocumentListQuery(CollectionA), Ct)).Items);
        Assert.Equal(key, listed.Key);

        Assert.Equal(1, await store.DeleteDocumentsAsync(CollectionA, SourceA, [key], Ct));
        Assert.Null(await store.FindDocumentAsync(CollectionA, SourceA, key, Ct));
    }

    [Theory]
    [MemberData(nameof(KeyVectors.InvalidNames), MemberType = typeof(KeyVectors))]
    public async Task Invalid_keys_are_rejected_with_a_reason_and_nothing_is_written(string name)
    {
        var (key, code) = KeyVectors.Invalid[name];
        var store = await OpenStoreAsync();
        var result = await store.UpsertDocumentsAsync([Doc(key), Doc("valid neighbour")], Ct);

        Assert.Equal(1, result.Written);
        var rejection = Assert.Single(result.Rejected);
        Assert.Equal(code, rejection.Reason.Code);
        Assert.Equal(key, rejection.Key);
        var remaining = Assert.Single((await store.ListDocumentsAsync(new DocumentListQuery(CollectionA), Ct)).Items);
        Assert.Equal("valid neighbour", remaining.Key);

        var error = await Assert.ThrowsAsync<EngineValidationException>(async () =>
            await store.FindDocumentAsync(CollectionA, SourceA, key, Ct));
        Assert.Equal(code, error.EngineMessage.Code);
        await Assert.ThrowsAsync<EngineValidationException>(async () =>
            await store.DeleteDocumentsAsync(CollectionA, SourceA, [key, "valid neighbour"], Ct));
        Assert.NotNull(await store.FindDocumentAsync(CollectionA, SourceA, "valid neighbour", Ct));
    }

    [Fact]
    public async Task Keys_that_differ_only_in_case_normalisation_or_spaces_stay_distinct()
    {
        var store = await OpenStoreAsync();
        var all = KeyVectors.DistinctGroups.SelectMany(group => group).ToArray();
        await WriteAsync(store, [.. all.Select(key => Doc(key, ["content of " + key]))]);
        Assert.Equal(all.Length, (await store.GetDocumentStatesAsync(CollectionA, SourceA, Ct)).Count);
        foreach (var key in all)
        {
            var found = await store.FindDocumentAsync(CollectionA, SourceA, key, Ct);
            Assert.NotNull(found);
            Assert.Equal(key, found.Key);
            Assert.Equal("content of " + key, await store.GetDocumentContentAsync(found.Id, Ct));
        }
        Assert.Equal(1, await store.DeleteDocumentsAsync(CollectionA, SourceA, ["Doc.md"], Ct));
        Assert.NotNull(await store.FindDocumentAsync(CollectionA, SourceA, "doc.md", Ct));
        Assert.NotNull(await store.FindDocumentAsync(CollectionA, SourceA, "DOC.MD", Ct));
    }

    [Fact]
    public async Task Duplicate_keys_in_one_write_are_rejected()
    {
        var store = await OpenStoreAsync();
        var result = await store.UpsertDocumentsAsync([Doc("same", "first"), Doc("same", "second")], Ct);
        Assert.Equal(1, result.Written);
        Assert.Equal(EngineMessageCodes.DuplicateKeyInBatch, Assert.Single(result.Rejected).Reason.Code);
        var stored = (await store.FindDocumentAsync(CollectionA, SourceA, "same", Ct))!;
        Assert.Equal("first", await store.GetDocumentContentAsync(stored.Id, Ct));
    }

    // ---------------------------------------------------------------- kinds

    [Fact]
    public async Task Host_kinds_round_trip_through_store_filter_list_and_search()
    {
        var store = await OpenStoreAsync();
        var maxKind = new string('k', DocumentKind.MaxLength);
        await WriteAsync(store,
            Doc("orders sample", ["customer orders sample rows"], kind: "row-sample"),
            Doc("orders table", ["customer orders table"], kind: "table"),
            Doc("long kind", ["customer"], kind: maxKind),
            Doc("unicode kind", ["customer"], kind: "جدول"));

        var samples = await ListAllAsync(store, new DocumentListQuery(CollectionA) { Kind = "row-sample" });
        Assert.Equal("orders sample", Assert.Single(samples).Key);
        Assert.Equal(maxKind, Assert.Single(await ListAllAsync(store, new DocumentListQuery(CollectionA) { Kind = maxKind })).Kind);
        Assert.Equal("جدول", Assert.Single(await ListAllAsync(store, new DocumentListQuery(CollectionA) { Kind = "جدول" })).Kind);
        Assert.Empty(await ListAllAsync(store, new DocumentListQuery(CollectionA) { Kind = "Row-Sample" }));

        var hits = await store.KeywordSearchAsync(
            new KeywordQuery("orders", ["orders"], new SearchFilter([CollectionA]) { Kinds = ["row-sample"] }), Ct);
        var hit = Assert.Single(hits);
        Assert.Equal("row-sample", hit.Kind);
        Assert.Equal("orders sample", hit.DocumentKey);

        await EmbedAllAsync(store);
        var vectorHits = await VectorSearchAsync(store, Vector(1), new SearchFilter([CollectionA]) { Kinds = ["row-sample"] });
        Assert.Equal("row-sample", Assert.Single(vectorHits).Kind);
    }

    [Fact]
    public async Task Invalid_kinds_and_change_tokens_are_rejected()
    {
        var store = await OpenStoreAsync();
        var result = await store.UpsertDocumentsAsync(
        [
            Doc("empty kind", ["x"], kind: ""),
            Doc("long kind", ["x"], kind: new string('k', DocumentKind.MaxLength + 1)),
            Doc("nul kind", ["x"], kind: "a\0"),
            Doc("long token", ["x"], token: new string('t', ChangeToken.MaxLength + 1)),
            Doc("max token", ["x"], token: new string('t', ChangeToken.MaxLength)),
        ], Ct);
        Assert.Equal(1, result.Written);
        Assert.Equal(
            [EngineMessageCodes.KindInvalid, EngineMessageCodes.KindTooLong, EngineMessageCodes.KindInvalid, EngineMessageCodes.ChangeTokenTooLong],
            result.Rejected.Select(r => r.Reason.Code));
    }

    // ---------------------------------------------------------------- change tokens and content hash

    [Fact]
    public async Task Equal_change_token_skips_extraction()
    {
        var store = await OpenStoreAsync();
        var source = new FakeConnector { ["a"] = ("token-1", "alpha"), ["b"] = ("token-1", "beta") };
        var first = await source.SyncAsync(store);
        Assert.Equal(2, first.Reindexed);
        var second = await source.SyncAsync(store);
        Assert.Equal(2, second.Skipped);
        Assert.Equal(0, second.Extracted);
        Assert.Equal(2, source.Extractions);
    }

    [Fact]
    public async Task Changed_token_with_equal_content_updates_only_the_token()
    {
        var store = await OpenStoreAsync();
        var source = new FakeConnector { ["a"] = ("token-1", "alpha") };
        await source.SyncAsync(store);
        await EmbedAllAsync(store);
        var before = (await store.FindDocumentAsync(CollectionA, SourceA, "a", Ct))!;
        var chunksBefore = await ChunksOfAsync(store, before.Id);

        source["a"] = ("token-2", "alpha");
        var result = await source.SyncAsync(store);
        Assert.Equal(1, result.Extracted);
        Assert.Equal(1, result.RevisionsUpdated);
        Assert.Equal(0, result.Reindexed);
        var after = (await store.FindDocumentAsync(CollectionA, SourceA, "a", Ct))!;
        Assert.Equal("token-2", after.ChangeToken);
        Assert.Equal(before.ContentHash, after.ContentHash);
        Assert.Equal(chunksBefore.Select(c => c.Id), (await ChunksOfAsync(store, after.Id)).Select(c => c.Id));
        Assert.Empty((await store.GetPendingEmbeddingsPageAsync(CollectionA, Model, null, 10, Ct)).Items);
    }

    [Fact]
    public async Task Null_token_falls_back_to_the_content_hash()
    {
        var store = await OpenStoreAsync();
        var source = new FakeConnector { ["a"] = (null, "alpha") };
        await source.SyncAsync(store);
        var unchanged = await source.SyncAsync(store);
        Assert.Equal(1, unchanged.Extracted);
        Assert.Equal(1, unchanged.Unchanged);
        Assert.Equal(0, unchanged.Reindexed);

        source["a"] = (null, "alpha, edited");
        var changed = await source.SyncAsync(store);
        Assert.Equal(1, changed.Reindexed);
        var stored = (await store.FindDocumentAsync(CollectionA, SourceA, "a", Ct))!;
        Assert.Equal("alpha, edited", await store.GetDocumentContentAsync(stored.Id, Ct));
    }

    [Fact]
    public async Task Reindexed_documents_are_split_into_added_and_changed()
    {
        var store = await OpenStoreAsync();
        var source = new FakeConnector { ["a"] = ("token-1", "alpha") };
        var first = await source.SyncAsync(store);
        Assert.Equal((1, 1, 0), (first.Reindexed, first.Added, first.Changed));

        source["a"] = ("token-2", "alpha, edited");
        source["b"] = ("token-1", "beta");
        var second = await source.SyncAsync(store);
        Assert.Equal((2, 1, 1), (second.Reindexed, second.Added, second.Changed));
    }

    [Fact]
    public async Task Ignore_change_tokens_forces_extraction_and_analyzer_change_forces_reindex()
    {
        var store = await OpenStoreAsync();
        var source = new FakeConnector { ["a"] = ("token-1", "alpha") };
        await source.SyncAsync(store);
        var repair = await source.SyncAsync(store, new SyncOptions { AnalyzerFingerprint = "analyzer-1", IgnoreChangeTokens = true });
        Assert.Equal(1, repair.Extracted);
        Assert.Equal(1, repair.Unchanged);
        var upgraded = await source.SyncAsync(store, new SyncOptions { AnalyzerFingerprint = "analyzer-2" });
        Assert.Equal(1, upgraded.Reindexed);
    }

    [Fact]
    public async Task Missing_documents_are_removed_by_the_synchroniser()
    {
        var store = await OpenStoreAsync();
        var source = new FakeConnector { ["a"] = ("1", "alpha"), ["b"] = ("1", "beta"), ["c"] = ("1", "gamma") };
        await source.SyncAsync(store);
        source.Remove("b");
        var result = await source.SyncAsync(store);
        Assert.Equal(store.Capabilities.Sweep == CapabilityLevel.NoOp ? 0 : 1, result.Removed);
        Assert.Equal(
            store.Capabilities.Sweep == CapabilityLevel.NoOp ? ["a", "b", "c"] : ["a", "c"],
            (await store.GetDocumentStatesAsync(CollectionA, SourceA, Ct)).Select(s => s.Key).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Update_revisions_changes_only_the_token()
    {
        var store = await OpenStoreAsync();
        await WriteAsync(store, Doc("a", ["alpha"], token: "t1"));
        var before = (await store.FindDocumentAsync(CollectionA, SourceA, "a", Ct))!;
        Assert.Equal(1, await store.UpdateRevisionsAsync(CollectionA,
            [new RevisionUpdate(SourceA, "a", "t2"), new RevisionUpdate(SourceA, "missing", "t2")], Ct));
        var after = (await store.FindDocumentAsync(CollectionA, SourceA, "a", Ct))!;
        Assert.Equal("t2", after.ChangeToken);
        Assert.Equal(before with { ChangeToken = "t2", Attributes = after.Attributes }, after);
        Assert.Equal(1, await store.UpdateRevisionsAsync(CollectionA, [new RevisionUpdate(SourceA, "a", null)], Ct));
        Assert.Null((await store.FindDocumentAsync(CollectionA, SourceA, "a", Ct))!.ChangeToken);
    }

    // ---------------------------------------------------------------- upsert semantics

    [Fact]
    public async Task Upsert_with_identical_content_is_idempotent_and_keeps_chunks_and_vectors()
    {
        var store = await OpenStoreAsync();
        var document = Doc("a", ["one", "two"]);
        await WriteAsync(store, document);
        await EmbedAllAsync(store);
        var before = (await store.FindDocumentAsync(CollectionA, SourceA, "a", Ct))!;
        var chunksBefore = await ChunksOfAsync(store, before.Id);

        await WriteAsync(store, document);
        await WriteAsync(store, document with { Title = "new title" });
        var after = (await store.FindDocumentAsync(CollectionA, SourceA, "a", Ct))!;
        Assert.Equal(before.Id, after.Id);
        Assert.Equal("new title", after.Title);
        Assert.Equal(chunksBefore.Select(c => c.Id), (await ChunksOfAsync(store, after.Id)).Select(c => c.Id));
        Assert.Empty((await store.GetPendingEmbeddingsPageAsync(CollectionA, Model, null, 10, Ct)).Items);
        Assert.Single((await store.ListDocumentsAsync(new DocumentListQuery(CollectionA), Ct)).Items);
    }

    [Fact]
    public async Task Changed_content_replaces_chunks_and_drops_their_vectors()
    {
        var store = await OpenStoreAsync();
        await WriteAsync(store, Doc("a", ["one", "two"]));
        await EmbedAllAsync(store);
        await WriteAsync(store, Doc("a", ["one", "three", "four"]));
        var stored = (await store.FindDocumentAsync(CollectionA, SourceA, "a", Ct))!;
        Assert.Equal(3, stored.ChunkCount);
        Assert.Equal(["one", "three", "four"], (await ChunksOfAsync(store, stored.Id)).Select(c => c.Text));
        Assert.Equal(3, (await store.GetPendingEmbeddingsPageAsync(CollectionA, Model, null, 10, Ct)).Items.Count);
        Assert.Empty((await store.ReadVectorsAsync(CollectionA, Model, null, 10, Ct)).Items);
    }

    [Fact]
    public async Task Invalid_chunk_ordinals_reject_the_document()
    {
        var store = await OpenStoreAsync();
        var result = await store.UpsertDocumentsAsync(
        [
            Doc("descending") with { Chunks = [new DocumentChunk(1, "b"), new DocumentChunk(0, "a")] },
            Doc("duplicate") with { Chunks = [new DocumentChunk(0, "a"), new DocumentChunk(0, "b")] },
            Doc("negative") with { Chunks = [new DocumentChunk(-1, "a")] },
        ], Ct);
        Assert.Equal(0, result.Written);
        Assert.All(result.Rejected, r => Assert.Equal(EngineMessageCodes.ChunkOrdinalsInvalid, r.Reason.Code));
        Assert.Empty((await store.ListDocumentsAsync(new DocumentListQuery(CollectionA), Ct)).Items);
    }

    [Fact]
    public async Task A_document_becomes_visible_with_all_its_chunks_or_not_at_all()
    {
        var store = await OpenStoreAsync();
        if (store.Capabilities.IsCallable(StoreFeature.StreamedWrite))
        {
            await Assert.ThrowsAsync<InvalidOperationException>(async () =>
                await store.UpsertStreamedDocumentAsync(Doc("broken") with { Chunks = [] }, FailingChunks(), Ct));
            Assert.Null(await store.FindDocumentAsync(CollectionA, SourceA, "broken", Ct));
            Assert.Empty((await store.GetPendingEmbeddingsPageAsync(CollectionA, Model, null, 10, Ct)).Items);
        }
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await store.UpsertDocumentsAsync([Doc("a", ["one", "two"])], cancelled.Token));
        Assert.Null(await store.FindDocumentAsync(CollectionA, SourceA, "a", Ct));
    }

    // ---------------------------------------------------------------- isolation, listing, deletion

    [Fact]
    public async Task Collections_and_sources_are_isolated()
    {
        var store = await OpenStoreAsync();
        await WriteAsync(store,
            Doc("same key", ["apple in a"], collectionId: CollectionA, sourceId: SourceA),
            Doc("same key", ["apple in a, source b"], collectionId: CollectionA, sourceId: SourceB),
            Doc("same key", ["apple in b"], collectionId: CollectionB, sourceId: SourceA));

        Assert.Equal(2, (await store.ListDocumentsAsync(new DocumentListQuery(CollectionA), Ct)).Items.Count);
        Assert.Single((await store.ListDocumentsAsync(new DocumentListQuery(CollectionA) { SourceId = SourceB }, Ct)).Items);
        var hits = await store.KeywordSearchAsync(new KeywordQuery("apple", ["apple"], new SearchFilter([CollectionB])), Ct);
        Assert.Equal(SourceA, Assert.Single(hits).SourceId);

        await store.DeleteCollectionAsync(CollectionA, Ct);
        Assert.Empty((await store.ListDocumentsAsync(new DocumentListQuery(CollectionA), Ct)).Items);
        var survivor = await store.FindDocumentAsync(CollectionB, SourceA, "same key", Ct);
        Assert.NotNull(survivor);
        Assert.Equal("apple in b", await store.GetDocumentContentAsync(survivor.Id, Ct));
    }

    [Fact]
    public async Task Deleting_a_collection_clears_its_checkpoint_and_vector_space_but_keeps_its_write_counters_and_the_other_collections()
    {
        var store = await OpenStoreAsync();
        await WriteAsync(store, Doc("a", ["apple"], collectionId: CollectionA, sourceId: SourceA));
        await WriteAsync(store, Doc("b", ["apple"], collectionId: CollectionB, sourceId: SourceA));
        await store.SetMetaAsync(IndexStoreBase.CollectionSourcesMetaKey(CollectionA), JsonSerializer.Serialize(new[] { SourceA }), Ct);
        await store.SetMetaAsync(IndexStoreBase.RunCheckpointMetaKey(CollectionA, SourceA), "checkpoint-a", Ct);
        await store.SetMetaAsync(IndexStoreBase.RunCheckpointMetaKey(CollectionB, SourceA), "checkpoint-b", Ct);
        var space = new VectorSpace("model", "1", 4, EmbeddingPooling.Mean, EmbeddingNormalization.L2);
        await VectorSpaceGuard.RecordAsync(store, CollectionA, space, Ct);
        await VectorSpaceGuard.RecordAsync(store, CollectionB, space, Ct);
        // A collection's write counters (CollectionVersions) live under the same "engine.collection.<id>." prefix, with a number that
        // must never go backward, and must always survive a store-level delete: only the engine may purge it (RemoveCollectionAsync's
        // purgeVersions), since it alone understands which other stored ids the record may still name.
        var countersKey = IndexStoreBase.CollectionVersionsMetaKey(CollectionA);
        var counters = $$"""{"Live":{"StoredId":"{{CollectionA}}","Format":null},"Obsolete":[],"LastNumber":3}""";
        await store.SetMetaAsync(countersKey, counters, Ct);

        await store.DeleteCollectionAsync(CollectionA, Ct);

        Assert.Null(await store.GetMetaAsync(IndexStoreBase.RunCheckpointMetaKey(CollectionA, SourceA), Ct));
        Assert.Null(await store.GetMetaAsync(IndexStoreBase.VectorSpaceMetaKeyPrefix + CollectionA, Ct));
        Assert.Null(await VectorSpaceGuard.ReadAsync(store, CollectionA, Ct));
        Assert.Equal(counters, await store.GetMetaAsync(countersKey, Ct));

        // Collection B shares the source id and the vector space; deleting A must not touch B's.
        Assert.Equal("checkpoint-b", await store.GetMetaAsync(IndexStoreBase.RunCheckpointMetaKey(CollectionB, SourceA), Ct));
        Assert.Equal(space.Id, await VectorSpaceGuard.ReadAsync(store, CollectionB, Ct));
    }

    [Fact]
    public async Task Document_lists_page_without_gaps_and_filter_by_source_kind_and_language()
    {
        var store = await OpenStoreAsync();
        var documents = Enumerable.Range(0, 23)
            .Select(i => Doc($"doc-{i:D2}", [$"text {i}"], sourceId: i % 2 == 0 ? SourceA : SourceB,
                kind: i % 3 == 0 ? "pdf" : "text", language: i % 5 == 0 ? "ar" : "en"))
            .ToArray();
        await WriteAsync(store, documents);
        var all = await ListAllAsync(store, new DocumentListQuery(CollectionA) { Limit = 4 });
        Assert.Equal(23, all.Count);
        Assert.Equal(23, all.Select(d => d.Id).Distinct().Count());
        Assert.Equal(all.Select(d => d.Id).Order(), all.Select(d => d.Id));
        Assert.Equal(12, (await ListAllAsync(store, new DocumentListQuery(CollectionA) { SourceId = SourceA, Limit = 5 })).Count);
        Assert.Equal(8, (await ListAllAsync(store, new DocumentListQuery(CollectionA) { Kind = "pdf", Limit = 3 })).Count);
        Assert.Equal(5, (await ListAllAsync(store, new DocumentListQuery(CollectionA) { Language = "ar" })).Count);
    }

    [Fact]
    public async Task Chunk_ids_increase_and_are_never_reused_after_deletes_or_rewrites()
    {
        var store = await OpenStoreAsync();
        await WriteAsync(store, Doc("a", ["a1", "a2"]), Doc("b", ["b1", "b2"]));
        var before = new List<long>();
        foreach (var key in new[] { "a", "b" })
        {
            var document = (await store.FindDocumentAsync(CollectionA, SourceA, key, Ct))!;
            before.AddRange((await ChunksOfAsync(store, document.Id)).Select(c => c.Id));
        }
        Assert.All(before, id => Assert.True(id > 0));
        var highest = before.Max();

        await store.DeleteDocumentsAsync(CollectionA, SourceA, ["b"], Ct);
        await WriteAsync(store, Doc("c", ["c1", "c2"]), Doc("a", ["a1 changed", "a2"]));
        foreach (var key in new[] { "a", "c" })
        {
            var document = (await store.FindDocumentAsync(CollectionA, SourceA, key, Ct))!;
            Assert.All(await ChunksOfAsync(store, document.Id), chunk => Assert.True(chunk.Id > highest, $"chunk id {chunk.Id} was reused"));
        }
    }

    [Fact]
    public async Task Delete_source_removes_only_that_source()
    {
        var store = await OpenStoreAsync();
        await WriteAsync(store, Doc("a", ["x"], sourceId: SourceA), Doc("b", ["y"], sourceId: SourceB));
        Assert.Equal(1, await store.DeleteSourceAsync(CollectionA, SourceA, Ct));
        Assert.Equal("b", Assert.Single((await store.ListDocumentsAsync(new DocumentListQuery(CollectionA), Ct)).Items).Key);
    }

    [Fact]
    public async Task Batch_delete_of_100000_keys_runs_in_one_call()
    {
        var store = await OpenStoreAsync();
        const int count = 100_000;
        var keys = Enumerable.Range(0, count).Select(i => $"row/{i:D6}/مفتاح").ToArray();
        foreach (var batch in keys.Chunk(10_000))
        {
            var result = await store.UpsertDocumentsAsync(
                [.. batch.Select(key => new IndexDocument
                {
                    CollectionId = CollectionA, SourceId = SourceA, Key = key, Kind = "row", ContentHash = "h",
                })], Ct);
            Assert.Equal(batch.Length, result.Written);
        }
        Assert.Equal(count, (await store.GetDocumentStatesAsync(CollectionA, SourceA, Ct)).Count);
        Assert.Equal(count, await store.DeleteDocumentsAsync(CollectionA, SourceA, keys, Ct));
        Assert.Empty(await store.GetDocumentStatesAsync(CollectionA, SourceA, Ct));
    }

    [Fact]
    public async Task Nothing_of_a_deleted_collection_remains()
    {
        var store = await OpenStoreAsync();
        await WriteAsync(store, Doc("a", ["alpha words"]), Doc("b", ["beta words"]));
        await EmbedAllAsync(store);
        var chunkIds = new List<long>();
        foreach (var document in (await store.ListDocumentsAsync(new DocumentListQuery(CollectionA), Ct)).Items)
        {
            chunkIds.AddRange((await ChunksOfAsync(store, document.Id)).Select(c => c.Id));
        }
        if (store.Capabilities.IsCallable(StoreFeature.Graph))
        {
            await store.ReplaceGraphAsync(CollectionA, new GraphData([new GraphNode("n1", "type", "N1")], []), Ct);
        }

        await store.DeleteCollectionAsync(CollectionA, Ct);

        Assert.Empty((await store.ListDocumentsAsync(new DocumentListQuery(CollectionA), Ct)).Items);
        Assert.Empty(await store.GetDocumentStatesAsync(CollectionA, SourceA, Ct));
        Assert.Empty(await store.GetChunksAsync(chunkIds, Ct));
        Assert.Empty(await store.KeywordSearchAsync(new KeywordQuery("words", ["words"], new SearchFilter([CollectionA])), Ct));
        Assert.Empty((await store.ReadVectorsAsync(CollectionA, Model, null, 100, Ct)).Items);
        Assert.Empty((await store.GetPendingEmbeddingsPageAsync(CollectionA, Model, null, 100, Ct)).Items);
        if (store.Capabilities.IsCallable(StoreFeature.Graph))
        {
            Assert.Empty((await store.GetGraphAsync(CollectionA, Ct)).Nodes);
        }
        if (store.Capabilities.IsCallable(StoreFeature.Statistics))
        {
            var statistics = await store.GetStatisticsAsync(CollectionA, Ct);
            Assert.Equal(0, statistics.Documents);
            Assert.Equal(0, statistics.Chunks);
        }
    }

    // ---------------------------------------------------------------- keyword search

    /// <summary>
    /// The prefix narrows before the limit: the documents that have it are written last, so a store that cuts first and filters later
    /// answers with nothing.
    /// </summary>
    [Fact]
    public async Task A_key_prefix_narrows_keyword_and_vector_hits_before_the_limit()
    {
        var store = await OpenStoreAsync();
        await WriteAsync(store, [.. Enumerable.Range(0, 30).Select(i => Doc($"other/{i:00}", ["apple"]))]);
        await WriteAsync(store,
            Doc("books/atlas/1", ["apple"]),
            Doc("books/atlas/2", ["apple"], language: "ar"),
            Doc("books/Atlas/3", ["apple"]),
            Doc("books/a%_*?/4", ["apple"]),
            Doc("books/كتاب 📚/5", ["apple"]),
            Doc("old/books/atlas/6", ["apple"]));
        await EmbedAllAsync(store);
        var query = new KeywordQuery("apple", ["apple"], new SearchFilter([CollectionA])) { Limit = 5 };
        if (!store.Capabilities.IsCallable(StoreFeature.KeyPrefixSearch))
        {
            // A protected key begins with nothing of its plain text: refused, never answered with a part.
            var filter = new SearchFilter([CollectionA]) { KeyPrefix = "books/" };
            await Assert.ThrowsAsync<StoreFeatureNotSupportedException>(async () => await store.KeywordSearchAsync(query with { Filter = filter }, Ct));
            await Assert.ThrowsAsync<StoreFeatureNotSupportedException>(
                async () => await store.FindDocumentIdsAsync(CollectionA, "books/", cancellationToken: Ct));
            return;
        }

        (string Prefix, string[] Keys)[] expected =
        [
            ("books/atlas/", ["books/atlas/1", "books/atlas/2"]),
            ("books/atlas/2", ["books/atlas/2"]),
            ("books/Atlas", ["books/Atlas/3"]),
            ("books/a%", ["books/a%_*?/4"]),
            ("books/a%_*?", ["books/a%_*?/4"]),
            ("books/كتاب 📚", ["books/كتاب 📚/5"]),
            ("books/atlas/1/more", []),
            ("atlas", []),
        ];
        foreach (var (prefix, keys) in expected)
        {
            var filter = new SearchFilter([CollectionA]) { KeyPrefix = prefix };
            var hits = await store.KeywordSearchAsync(query with { Filter = filter }, Ct);
            Assert.Equal(keys, hits.Select(hit => hit.DocumentKey).Order(StringComparer.Ordinal));
            var vectorHits = await VectorSearchAsync(store, Vector(1), filter);
            var ids = await store.FindDocumentIdsAsync(CollectionA, prefix, cancellationToken: Ct);
            Assert.Equal(keys.Length, ids.Count);
            Assert.Equal(ids.Order(), vectorHits.Select(hit => hit.DocumentId).Order());
        }

        var both = new SearchFilter([CollectionA]) { KeyPrefix = "books/atlas/", Languages = ["ar"] };
        Assert.Equal("books/atlas/2", Assert.Single(await store.KeywordSearchAsync(query with { Filter = both }, Ct)).DocumentKey);
        Assert.Single(await VectorSearchAsync(store, Vector(1), both));
        await Assert.ThrowsAsync<EngineValidationException>(
            async () => await store.KeywordSearchAsync(query with { Filter = new SearchFilter([CollectionA]) { KeyPrefix = "" } }, Ct));
    }

    /// <summary>
    /// With <see cref="SearchFilter.KeyPrefixRecursive"/> false, only a direct child of the prefix matches: a key with a further
    /// <c>/</c> after the prefix (a grandchild) is excluded, whatever the store.
    /// </summary>
    [Fact]
    public async Task A_non_recursive_key_prefix_matches_only_direct_children()
    {
        var store = await OpenStoreAsync();
        await WriteAsync(store,
            Doc("folder/1", ["apple"]),
            Doc("folder/2", ["apple"]),
            Doc("folder/sub/3", ["apple"]),
            Doc("folder/sub/deeper/4", ["apple"]),
            Doc("folder", ["apple"]));
        await EmbedAllAsync(store);
        if (!store.Capabilities.IsCallable(StoreFeature.KeyPrefixSearch))
        {
            return;
        }
        var query = new KeywordQuery("apple", ["apple"], new SearchFilter([CollectionA])) { Limit = 10 };
        var filter = new SearchFilter([CollectionA]) { KeyPrefix = "folder/", KeyPrefixRecursive = false };
        var hits = await store.KeywordSearchAsync(query with { Filter = filter }, Ct);
        Assert.Equal(["folder/1", "folder/2"], hits.Select(hit => hit.DocumentKey).Order(StringComparer.Ordinal));
        var vectorHits = await VectorSearchAsync(store, Vector(1), filter);
        var ids = await store.FindDocumentIdsAsync(CollectionA, "folder/", recursive: false, Ct);
        Assert.Equal(2, ids.Count);
        Assert.Equal(ids.Order(), vectorHits.Select(hit => hit.DocumentId).Order());

        // Recursive (the default) still finds every descendant.
        var recursiveFilter = new SearchFilter([CollectionA]) { KeyPrefix = "folder/" };
        var recursiveHits = await store.KeywordSearchAsync(query with { Filter = recursiveFilter }, Ct);
        Assert.Equal(
            ["folder/1", "folder/2", "folder/sub/3", "folder/sub/deeper/4"],
            recursiveHits.Select(hit => hit.DocumentKey).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Keyword_search_uses_terms_filters_and_orders_ties_deterministically()
    {
        var store = await OpenStoreAsync();
        await WriteAsync(store,
            Doc("en-1", ["the quick brown fox"], language: "en"),
            Doc("en-2", ["the quick brown fox"], language: "en", sourceId: SourceB),
            Doc("en-3", ["a lazy dog"], language: "en", kind: "markdown"));
        var query = new KeywordQuery("Quick foxes", ["quick", "fox"], new SearchFilter([CollectionA]));
        var hits = await store.KeywordSearchAsync(query, Ct);
        Assert.Equal(["en-1", "en-2"], hits.Select(h => h.DocumentKey));
        Assert.True(hits[0].ChunkId < hits[1].ChunkId);
        Assert.Equal(hits.Select(h => h.ChunkId), (await store.KeywordSearchAsync(query, Ct)).Select(h => h.ChunkId));

        Assert.Equal("en-2", Assert.Single(await store.KeywordSearchAsync(
            query with { Filter = new SearchFilter([CollectionA]) { SourceIds = [SourceB] } }, Ct)).DocumentKey);
        Assert.Empty(await store.KeywordSearchAsync(
            query with { Filter = new SearchFilter([CollectionA]) { Kinds = ["markdown"] } }, Ct));
        Assert.Empty(await store.KeywordSearchAsync(
            query with { Filter = new SearchFilter([CollectionA]) { Languages = ["ar"] } }, Ct));
        Assert.Single(await store.KeywordSearchAsync(query with { Limit = 1 }, Ct));
        Assert.Empty(await store.KeywordSearchAsync(query with { Terms = [] }, Ct));
    }

    [Fact]
    public async Task Keyword_search_finds_arabic_through_normalised_search_text()
    {
        var store = await OpenStoreAsync();
        // The engine normalises (marks, tatweel) into SearchText and Terms; the displayed text keeps its marks.
        const string original = "الْكِتَابُ المُقَدَّس وكتـــاب آخر";
        await WriteAsync(store, Doc("ar", [original], language: "ar") with
        {
            Chunks = [new DocumentChunk(0, original, searchText: "الكتاب المقدس وكتاب آخر")],
        });
        var hits = await store.KeywordSearchAsync(
            new KeywordQuery("الْكِتَاب", ["الكتاب"], new SearchFilter([CollectionA]) { Languages = ["ar"] }), Ct);
        var hit = Assert.Single(hits);
        var chunk = Assert.Single(await store.GetChunksAsync([hit.ChunkId], Ct));
        Assert.Equal(original, chunk.Text);
        Assert.Single(await store.KeywordSearchAsync(new KeywordQuery("آخر", ["آخر"], new SearchFilter([CollectionA])), Ct));
        Assert.Empty(await store.KeywordSearchAsync(new KeywordQuery("الكتب", ["الكتب"], new SearchFilter([CollectionA])), Ct));
    }

    [Fact]
    public async Task Keyword_search_finds_words_by_their_beginning()
    {
        var store = await OpenStoreAsync();
        await WriteAsync(store,
            Doc("word", ["an order here"]), Doc("longer", ["two orders here"]), Doc("inside", ["reorder it"]), Doc("other", ["nothing"]),
            Doc("elsewhere", ["orders"], CollectionB));
        var query = new KeywordQuery("order", [], new SearchFilter([CollectionA]));
        async Task<string[]> FindAsync(string[] terms, params string[] prefixTerms) =>
            [.. (await store.KeywordSearchAsync(query with { Terms = terms, PrefixTerms = prefixTerms }, Ct)).Select(hit => hit.DocumentKey).Order(StringComparer.Ordinal)];

        // A store that cannot compare beginnings finds the whole word.
        var byPrefix = Factory.FindsWordsByPrefix;
        Assert.Equal(byPrefix ? ["longer", "word"] : (string[])["word"], await FindAsync([], "order"));
        Assert.Equal(byPrefix ? ["longer", "word"] : (string[])[], await FindAsync([], "ord"));
        Assert.Equal(byPrefix ? ["longer", "other", "word"] : (string[])["other"], await FindAsync(["nothing"], "ord"));
        // A term without the property is still a whole word.
        Assert.Equal((string[])["word"], await FindAsync(["order", "ord"]));
        Assert.Empty(await FindAsync([], "ordering"));
        Assert.Empty(await FindAsync([]));
        await Assert.ThrowsAsync<ArgumentNullException>(async () => await store.KeywordSearchAsync(query with { PrefixTerms = null! }, Ct));
    }

    [Fact]
    public async Task Words_with_the_same_beginning_count_as_one_term()
    {
        Assert.SkipUnless(Factory.FindsWordsByPrefix, "The store finds only whole words.");
        // Many different words with one beginning rank as one word in their place would.
        var random = new Random(5);
        string[] words = ["order", "orders", "ordering", "orderly", .. Enumerable.Range(0, 60).Select(i => "filler" + i)];
        string[] texts = [.. Enumerable.Range(0, 60).Select(_ => string.Join(' ', Enumerable.Range(0, 1 + random.Next(12)).Select(_ => words[random.Next(words.Length)])))];
        var different = await OpenStoreAsync("different");
        var same = await OpenStoreAsync("same");
        await WriteAsync(different, [.. texts.Select((text, i) => Doc($"d{i}", [text]))]);
        await WriteAsync(same, [.. texts.Select((text, i) => Doc($"d{i}", [string.Join(' ', text.Split(' ').Select(word => word.StartsWith("ord", StringComparison.Ordinal) ? "order" : word))]))]);
        var query = new KeywordQuery("order", ["order"], new SearchFilter([CollectionA])) { Limit = 50 };
        static (string, double)[] Ranking(IReadOnlyList<KeywordHit> hits) => [.. hits.Select(hit => (hit.DocumentKey, Math.Round(hit.Score, 9)))];

        var expected = Ranking(await same.KeywordSearchAsync(query, Ct));
        Assert.True(expected.Length > 10);
        Assert.Equal(expected, Ranking(await different.KeywordSearchAsync(query with { Terms = [], PrefixTerms = ["ord"] }, Ct)));

        // It is as common as all of its words together.
        await WriteAsync(different, Doc("rare", ["kelvano"]));
        var common = query with { Terms = ["kelvano"], PrefixTerms = ["ord"], LeaveOutCommonTerms = true };
        Assert.Equal("rare", Assert.Single(await different.KeywordSearchAsync(common, Ct)).DocumentKey);
        Assert.Equal(expected.Length, (await different.KeywordSearchAsync(common with { Terms = [] }, Ct)).Count);
        Assert.Equal(expected.Length + 1, (await different.KeywordSearchAsync(common with { LeaveOutCommonTerms = false }, Ct)).Count);
    }

    /// <summary>What would be an operator in the query language of a full-text index is only text: nothing fails, nothing else is found.</summary>
    [Theory]
    [InlineData("*")]
    [InlineData("\"")]
    [InlineData("'")]
    [InlineData(" ")]
    [InlineData("\0")]
    [InlineData("zzz\" OR \"two")]
    [InlineData("zzz\"* OR two")]
    [InlineData("zzz' | 'two")]
    [InlineData("zzz':* | two")]
    [InlineData("zzz\\' | two")]
    [InlineData("zzz) OR (two")]
    [InlineData("NOT zzz")]
    [InlineData("search_text : two")]
    public async Task Keyword_search_reads_every_term_as_text(string term)
    {
        var store = await OpenStoreAsync();
        await WriteAsync(store, Doc("one", ["one two three"]), Doc("two", ["two"]));
        var query = new KeywordQuery(term, [], new SearchFilter([CollectionA]));
        Assert.Empty(await store.KeywordSearchAsync(query with { Terms = [term] }, Ct));
        Assert.Empty(await store.KeywordSearchAsync(query with { PrefixTerms = [term] }, Ct));
        Assert.Equal(2, (await store.KeywordSearchAsync(query with { Terms = ["two"], PrefixTerms = [term] }, Ct)).Count);
    }

    // ---------------------------------------------------------------- vectors

    [Fact]
    public async Task Pending_chunks_carry_the_title_and_the_headings()
    {
        var store = await OpenStoreAsync();
        await WriteAsync(store,
            Doc("ar") with
            {
                Title = "دليل الشحن",
                Chunks = [new DocumentChunk(0, "بعد تأكيد الدفع") { HeadingPath = ["الطلبات", "مواعيد التسليم"] }],
            },
            Doc("de") with { Title = "Versandhandbuch", Chunks = [new DocumentChunk(0, "nach der Zahlung") { HeadingPath = ["Größen & Maße"] }] },
            Doc("plain"));
        var pending = (await store.GetPendingEmbeddingsPageAsync(CollectionA, Model, null, 10, Ct)).Items;
        Assert.Equal(["دليل الشحن", "Versandhandbuch", null], pending.Select(chunk => chunk.Title));
        Assert.Equal(["الطلبات", "مواعيد التسليم"], pending[0].HeadingPath!);
        Assert.Equal(["Größen & Maße"], pending[1].HeadingPath!);
        Assert.Null(pending[2].HeadingPath);
    }

    [Fact]
    public async Task Pending_and_vector_pages_have_no_gaps_or_duplicates()
    {
        var store = await OpenStoreAsync();
        await WriteAsync(store, [.. Enumerable.Range(0, 5).Select(d => Doc($"d{d}", [.. Enumerable.Range(0, 5).Select(c => $"{d}.{c}")]))]);

        var pending = new List<long>();
        long? cursor = null;
        do
        {
            var page = await store.GetPendingEmbeddingsPageAsync(CollectionA, Model, cursor, 7, Ct);
            pending.AddRange(page.Items.Select(p => p.ChunkId));
            cursor = page.NextCursor;
        }
        while (cursor is not null);
        Assert.Equal(25, pending.Count);
        Assert.Equal(pending.Order(), pending);
        Assert.Equal(25, pending.Distinct().Count());

        await store.StoreEmbeddingsAsync(CollectionA, Model, [.. pending.Take(10).Select(id => new ChunkEmbedding(id, Vector((int)id)))], Ct);
        Assert.Equal(15, (await store.GetPendingEmbeddingsPageAsync(CollectionA, Model, null, 100, Ct)).Items.Count);
        Assert.Equal(25, (await store.GetPendingEmbeddingsPageAsync(CollectionA, "other-model", null, 100, Ct)).Items.Count);
        await EmbedAllAsync(store);

        var vectors = new List<StoredVector>();
        cursor = null;
        do
        {
            var page = await store.ReadVectorsAsync(CollectionA, Model, cursor, 7, Ct);
            vectors.AddRange(page.Items);
            cursor = page.NextCursor;
        }
        while (cursor is not null);
        Assert.Equal(pending, vectors.Select(v => v.ChunkId));
        foreach (var vector in vectors)
        {
            Assert.Equal(Vector((int)vector.ChunkId), vector.Vector.ToArray());
            Assert.Equal(SourceA, vector.SourceId);
            Assert.Equal(DocumentKind.Text, vector.Kind);
        }
        Assert.Empty((await store.ReadVectorsAsync(CollectionB, Model, null, 100, Ct)).Items);
    }

    [Fact]
    public async Task Embeddings_for_chunks_of_another_collection_are_ignored()
    {
        var store = await OpenStoreAsync();
        await WriteAsync(store, Doc("a", ["x"], collectionId: CollectionA));
        var chunk = (await store.GetPendingEmbeddingsPageAsync(CollectionA, Model, null, 10, Ct)).Items[0];
        await store.StoreEmbeddingsAsync(CollectionB, Model, [new ChunkEmbedding(chunk.ChunkId, Vector(1))], Ct);
        Assert.Empty((await store.ReadVectorsAsync(CollectionA, Model, null, 10, Ct)).Items);
        Assert.Empty((await store.ReadVectorsAsync(CollectionB, Model, null, 10, Ct)).Items);
    }

    [Fact]
    public async Task The_engine_vector_path_ranks_in_memory_for_any_store()
    {
        var store = await OpenStoreAsync();
        await WriteAsync(store, [.. Enumerable.Range(0, 40).Select(i => Doc($"d{i}", [$"text {i}"]))]);
        await EmbedAllAsync(store, dimensions: 16);
        var vectors = (await store.ReadVectorsAsync(CollectionA, Model, null, 100, Ct)).Items;
        var target = vectors[17];
        using var index = new InMemoryVectorIndex(store, CollectionA, Model);
        var hits = await index.SearchAsync(target.Vector, 5, cancellationToken: Ct);
        Assert.Equal(target.ChunkId, hits[0].ChunkId);
        Assert.True(hits[0].Score > 0.98);
    }

    // ---------------------------------------------------------------- concurrency, cancellation, read-only

    [Fact]
    public async Task Concurrent_readers_see_consistent_results()
    {
        var store = await OpenStoreAsync();
        await WriteAsync(store, [.. Enumerable.Range(0, 50).Select(i => Doc($"d{i}", [$"shared word {i}"]))]);
        var expected = (await store.KeywordSearchAsync(new KeywordQuery("word", ["word"], new SearchFilter([CollectionA])) { Limit = 100 }, Ct))
            .Select(h => h.ChunkId).ToArray();
        var readers = Enumerable.Range(0, 8).Select(i => Task.Run(async () =>
        {
            for (var round = 0; round < 10; round++)
            {
                var hits = await store.KeywordSearchAsync(
                    new KeywordQuery("word", ["word"], new SearchFilter([CollectionA])) { Limit = 100 }, Ct);
                Assert.Equal(expected, hits.Select(h => h.ChunkId));
                Assert.NotNull(await store.FindDocumentAsync(CollectionA, SourceA, $"d{(i * 7 + round) % 50}", Ct));
                Assert.Equal(50, (await ListAllAsync(store, new DocumentListQuery(CollectionA) { Limit = 13 })).Count);
            }
        }, Ct));
        await Task.WhenAll(readers);
    }

    [Fact]
    public async Task Cancelled_calls_change_nothing()
    {
        var store = await OpenStoreAsync();
        await WriteAsync(store, Doc("a", ["alpha"]));
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        var token = cancelled.Token;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await store.DeleteDocumentsAsync(CollectionA, SourceA, ["a"], token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await store.DeleteCollectionAsync(CollectionA, token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await store.UpdateRevisionsAsync(CollectionA, [new RevisionUpdate(SourceA, "a", "x")], token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await store.SetMetaAsync("k", "v", token));
        var stored = await store.FindDocumentAsync(CollectionA, SourceA, "a", Ct);
        Assert.NotNull(stored);
        Assert.Null(stored.ChangeToken);
        Assert.Null(await store.GetMetaAsync("k", Ct));
    }

    [Fact]
    public async Task Read_only_stores_reject_every_write_and_still_read()
    {
        var writer = await OpenStoreAsync();
        await WriteAsync(writer, Doc("a", ["alpha"]));
        await writer.DisposeAsync();

        var store = await OpenStoreAsync(mode: StoreOpenMode.ReadOnly);
        Assert.Equal(StoreOpenMode.ReadOnly, store.OpenMode);
        var stored = await store.FindDocumentAsync(CollectionA, SourceA, "a", Ct);
        Assert.NotNull(stored);
        Assert.Single(await store.KeywordSearchAsync(new KeywordQuery("alpha", ["alpha"], new SearchFilter([CollectionA])), Ct));

        Func<Task>[] writes =
        [
            async () => await store.UpsertDocumentsAsync([Doc("b")], Ct),
            async () => await store.UpdateRevisionsAsync(CollectionA, [new RevisionUpdate(SourceA, "a", "t")], Ct),
            async () => await store.DeleteDocumentsAsync(CollectionA, SourceA, ["a"], Ct),
            async () => await store.DeleteSourceAsync(CollectionA, SourceA, Ct),
            async () => await store.DeleteCollectionAsync(CollectionA, Ct),
            async () => await store.SetMetaAsync("k", "v", Ct),
            async () => await store.SetFormatFingerprintAsync("f", Ct),
            async () => await store.StoreEmbeddingsAsync(CollectionA, Model, [new ChunkEmbedding(1, Vector(1))], Ct),
            async () => await store.BeginRunAsync(CollectionA, SourceA, Ct),
            async () => await store.PruneEmbeddingsAsync([Model], Ct),
            async () => await store.PruneModelEmbeddingsAsync(CollectionA, Model, Ct),
            async () => await store.UpsertStreamedDocumentAsync(Doc("c") with { Chunks = [] }, AsyncChunks("x"), Ct),
        ];
        foreach (var write in writes)
        {
            var error = await Assert.ThrowsAsync<StoreReadOnlyException>(write);
            Assert.Equal(EngineMessageCodes.StoreReadOnly, error.EngineMessage.Code);
        }
        Assert.Single((await store.ListDocumentsAsync(new DocumentListQuery(CollectionA), Ct)).Items);
    }

    // ---------------------------------------------------------------- helpers

    private static async IAsyncEnumerable<DocumentChunk> FailingChunks()
    {
        yield return new DocumentChunk(0, "first");
        await Task.Yield();
        yield return new DocumentChunk(1, "second");
        throw new InvalidOperationException("The source failed while streaming.");
    }

    /// <summary>A connector of the change-token tests: key → (token, text); counts extractions.</summary>
    protected sealed class FakeConnector : Dictionary<string, (string? Token, string Text)>
    {
        public FakeConnector()
            : base(StringComparer.Ordinal)
        {
        }

        public int Extractions { get; private set; }

        public ValueTask<SyncResult> SyncAsync(IndexStoreBase store, SyncOptions? options = null) =>
            SourceSynchronizer.SyncAsync(
                store,
                CollectionA,
                SourceA,
                Items(),
                (item, _) =>
                {
                    Extractions++;
                    var text = this[item.Key].Text;
                    return ValueTask.FromResult(new ExtractedDocument(DocumentKind.Text, text, [new DocumentChunk(0, text)]));
                },
                options ?? new SyncOptions { AnalyzerFingerprint = "analyzer-1" },
                Ct);

        private async IAsyncEnumerable<SourceItem> Items()
        {
            foreach (var (key, value) in this.ToArray())
            {
                await Task.Yield();
                yield return new SourceItem(key, value.Token);
            }
        }
    }
}
