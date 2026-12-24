// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Text;
using ContextIndex.Engine.Storage;
using ContextIndex.Engine.Testing;
using Microsoft.Data.Sqlite;

namespace ContextIndex.Engine.Store.Sqlite.Tests;

/// <summary>Looks for texts and bytes in an index file and the files beside it.</summary>
internal static class FileText
{
    /// <summary>An open store still has the file: read beside it.</summary>
    private static byte[] ReadShared(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var bytes = new byte[file.Length];
        file.ReadExactly(bytes);
        return bytes;
    }

    /// <summary>Whether the text is there in UTF-8 or UTF-16, in any case.</summary>
    public static bool Contains(string path, string text) => new[] { text, text.ToLowerInvariant(), text.ToUpperInvariant() }
        .Any(form => Contains(path, Encoding.UTF8.GetBytes(form)) || Contains(path, Encoding.Unicode.GetBytes(form)));

    public static bool Contains(string path, byte[] value) =>
        new[] { path, path + "-wal", path + "-shm", path + "-journal" }.Any(file => File.Exists(file) && ReadShared(file).AsSpan().IndexOf(value) >= 0);
}

/// <summary>What an index file holds: <see cref="SqliteIndexStore.SecureDelete"/>, and a store with everything protected.</summary>
[RequiresNative("SQLite")]
public sealed class SqliteFileContentTests : StoreTestBase<FullyProtectedStoreFactory<MemoryKeywordSqliteStoreFactory>>
{
    private const string Secret = "Quokkalumen";

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Nothing_readable_is_in_the_file_of_a_fully_protected_store(bool isProtected)
    {
        float[] vector = [0.123456f, -0.654321f, 0.987654f, 0.192837f];
        var document = Doc($"folder/{Secret}-key.md", [$"{Secret} text"]) with
        {
            Title = $"{Secret} title",
            Attributes = new Dictionary<string, string> { ["owner"] = $"{Secret} owner" },
            Chunks = [new DocumentChunk(0, $"{Secret} text", $"{Secret} words") { HeadingPath = [$"{Secret} heading"] }],
        };
        var files = Factory.Inner.Files;
        await using (var store = isProtected ? Factory.Create("file") : files.Create("file"))
        {
            await store.OpenAsync(cancellationToken: Ct);
            await store.SetMetaAsync("checkpoint", $"folder/{Secret}-key.md", Ct);
            await WriteAsync(store, document);
            await KnownVectors.EmbedAsync(store, CollectionA, Model, vector);
            await store.ReplaceGraphAsync(CollectionA, new GraphData(
                [new GraphNode("1", "file", $"{Secret} node") { SourceId = SourceA, DocumentKey = document.Key }], []), Ct);
            Assert.Equal(document.Key, Assert.Single(await store.KeywordSearchAsync(
                new KeywordQuery("quokkalumen", ["quokkalumen"], new SearchFilter([CollectionA])), Ct)).DocumentKey);
            Assert.Equal(document.Key, Assert.Single((await store.GetGraphAsync(CollectionA, Ct)).Nodes).DocumentKey);
            // While the store is open the latest writes are in the write-ahead log.
            Assert.Equal(!isProtected, FileText.Contains(files.PathOf("file"), Secret));
        }
        SqliteConnection.ClearAllPools();
        var path = files.PathOf("file");
        var vectorBytes = new byte[8];
        Buffer.BlockCopy(vector, 0, vectorBytes, 0, vectorBytes.Length);
        Assert.Equal(!isProtected, FileText.Contains(path, Secret));
        Assert.Equal(!isProtected, FileText.Contains(path, vectorBytes));
        Assert.Equal(!isProtected, FileText.Contains(path, document.ContentHash));
        // Not even a keyed token of the word: there is no table and no column for it.
        Assert.Equal(!isProtected, FileText.Contains(path, "chunks_fts"));
        var token = string.Concat(Factory.Codec.KeywordToken("quokkalumen"u8).Take(12).SelectMany(value => new[] { (char)('a' + (value >> 4)), (char)('a' + (value & 15)) }));
        Assert.False(FileText.Contains(path, token));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Deleted_content_is_overwritten_with_secure_delete_only(bool secure)
    {
        var path = Factory.Inner.Files.PathOf("deleted");
        await using (var store = new SqliteIndexStore(path) { SecureDelete = secure })
        {
            await store.OpenAsync(cancellationToken: Ct);
            await WriteAsync(store, [.. Enumerable.Range(0, 50).Select(i => Doc($"kept {i}", $"amber {i}"))]);
            await WriteAsync(store, Doc("gone", string.Join(' ', Enumerable.Repeat("quokkalumen", 300))));
        }
        SqliteConnection.ClearAllPools();
        Assert.True(FileText.Contains(path, "quokkalumen"));
        await using (var store = new SqliteIndexStore(path) { SecureDelete = secure })
        {
            await store.OpenAsync(cancellationToken: Ct);
            Assert.Equal(1, await store.DeleteDocumentsAsync(CollectionA, SourceA, ["gone"], Ct));
            Assert.Equal(50, (await store.KeywordSearchAsync(
                new KeywordQuery("amber", ["amber"], new SearchFilter([CollectionA])) { Limit = 100 }, Ct)).Count);
        }
        SqliteConnection.ClearAllPools();
        Assert.Equal(!secure, FileText.Contains(path, "quokkalumen"));
        // FTS5 keeps the beginning of a word apart from its rest: look for the rest too.
        Assert.Equal(!secure, FileText.Contains(path, "uokkalumen"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Definitions_of_a_stranger_run_nothing_risky_without_trust(bool trusted)
    {
        var path = Factory.Inner.Files.PathOf("trust");
        await using (var store = new SqliteIndexStore(path))
        {
            await store.OpenAsync(cancellationToken: Ct);
        }
        await EditionFixture.ExecuteAsync(path,
            "CREATE TRIGGER planted AFTER INSERT ON documents BEGIN INSERT INTO meta(key, value) SELECT 'planted', count(*) FROM pragma_table_list; END;");
        await using var opened = new SqliteIndexStore(path) { TrustedSchema = trusted };
        await opened.OpenAsync(cancellationToken: Ct);
        if (trusted)
        {
            await WriteAsync(opened, Doc("a", "amber"));
            Assert.NotNull(await opened.GetMetaAsync("planted", Ct));
            return;
        }
        await Assert.ThrowsAsync<StoreFailureException>(async () => await opened.UpsertDocumentsAsync([Doc("a", "amber")], Ct));
        Assert.Null(await opened.GetMetaAsync("planted", Ct));
        await using var snapshot = await opened.BeginReadSnapshotAsync(CollectionA, Ct);
        Assert.Null(await snapshot.Reader.GetMetaAsync("planted", Ct));
    }

    [Fact]
    public async Task Export_and_import_move_a_store_in_and_out_of_full_protection()
    {
        await using var plain = Factory.Inner.Files.Create("plain");
        await plain.OpenAsync(cancellationToken: Ct);
        await WriteAsync(plain, Doc("a", ["amber birch", "cedar"]), Doc(new string('k', DocumentKey.MaxLength), "amber"));
        await EmbedAllAsync(plain);
        var store = await OpenStoreAsync();
        await using var back = Factory.Inner.Files.Create("back");
        await back.OpenAsync(cancellationToken: Ct);
        foreach (var (from, to) in new[] { (plain, store), (store, back) })
        {
            var buffer = new TransferBuffer();
            await from.ExportAsync(CollectionA, buffer, Ct);
            var result = await to.ImportAsync(buffer, Ct);
            Assert.Empty(result.Rejected);
            Assert.Equal((2, 3), (result.Documents, result.Vectors));
        }
        var original = await VectorsAsync(plain);
        Assert.Equal(original, await VectorsAsync(store));
        Assert.Equal(original, await VectorsAsync(back));
        Assert.Equal(
            (await plain.GetDocumentStatesAsync(CollectionA, SourceA, Ct)).AsEnumerable(), await back.GetDocumentStatesAsync(CollectionA, SourceA, Ct));
    }

    private static async Task<List<string>> VectorsAsync(IndexStoreBase store) =>
        [.. (await store.ReadVectorsAsync(CollectionA, Model, null, 100, Ct)).Items.Select(vector => string.Join(' ', vector.Vector.ToArray()))];

    private sealed class TransferBuffer : IStoreExportWriter, IStoreImportReader
    {
        private readonly List<ExportedDocument> _documents = [];

        public ValueTask WriteAsync(ExportedDocument document, CancellationToken cancellationToken)
        {
            _documents.Add(document);
            return ValueTask.CompletedTask;
        }

        public IAsyncEnumerable<ExportedDocument> ReadAsync(CancellationToken cancellationToken) => _documents.ToAsyncEnumerable();
    }
}

/// <summary><see cref="SqliteIndexStore.BeforeReset"/>.</summary>
[RequiresNative("SQLite")]
public sealed class SqliteBeforeResetTests : StoreTestBase<SqliteStoreFactory>
{
    [Fact]
    public async Task The_host_keeps_a_complete_copy_of_the_old_content()
    {
        await CreateOutdatedAsync();
        var copy = Factory.PathOf("copy");
        SqliteOutdatedIndex? offered = null;
        await using (var store = new SqliteIndexStore(Factory.PathOf("main"))
        {
            BeforeReset = async (old, token) =>
            {
                offered = old;
                await old.CopyToAsync(copy, token);
                // An existing file is never replaced.
                await Assert.ThrowsAsync<IOException>(async () => await old.CopyToAsync(copy, token));
            },
        })
        {
            Assert.True((await store.OpenAsync(cancellationToken: Ct)).WasReset);
            Assert.Null(await store.FindDocumentAsync(CollectionA, SourceA, "a", Ct));
        }
        Assert.Equal((SqliteIndexStore.SchemaVersion - 1L, Factory.PathOf("main")), (offered!.SchemaVersion, offered.DatabasePath));
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await offered.CopyToAsync(Factory.PathOf("late"), Ct));
        Assert.False(File.Exists(Factory.PathOf("late")));

        // The copy is one file with everything, also what was only in the write-ahead log.
        Assert.False(File.Exists(copy + "-wal"));
        await EditionFixture.ExecuteAsync(copy, $"PRAGMA user_version = {SqliteIndexStore.SchemaVersion};");
        await using var reader = new SqliteIndexStore(copy);
        await reader.OpenAsync(StoreOpenMode.ReadOnly, cancellationToken: Ct);
        Assert.NotNull(await reader.FindDocumentAsync(CollectionA, SourceA, "a", Ct));
        Assert.Single(await reader.KeywordSearchAsync(new KeywordQuery("amber", ["amber"], new SearchFilter([CollectionA])), Ct));
    }

    [Fact]
    public async Task An_error_of_the_host_keeps_the_old_content()
    {
        await CreateOutdatedAsync();
        await using (var store = new SqliteIndexStore(Factory.PathOf("main")) { BeforeReset = (_, _) => throw new NotSupportedException("no copy") })
        {
            await Assert.ThrowsAsync<NotSupportedException>(async () => await store.OpenAsync(cancellationToken: Ct));
        }
        await EditionFixture.ExecuteAsync(Factory.PathOf("main"), $"PRAGMA user_version = {SqliteIndexStore.SchemaVersion};");
        await using var reader = new SqliteIndexStore(Factory.PathOf("main"));
        await reader.OpenAsync(cancellationToken: Ct);
        Assert.NotNull(await reader.FindDocumentAsync(CollectionA, SourceA, "a", Ct));
    }

    [Fact]
    public async Task It_is_not_called_for_a_new_file_or_a_current_one()
    {
        var calls = 0;
        for (var i = 0; i < 2; i++)
        {
            await using var store = new SqliteIndexStore(Factory.PathOf("main"))
            {
                BeforeReset = (_, _) =>
                {
                    calls++;
                    return ValueTask.CompletedTask;
                },
            };
            await store.OpenAsync(cancellationToken: Ct);
        }
        Assert.Equal(0, calls);
    }

    private async Task CreateOutdatedAsync()
    {
        await using (var store = Factory.Create("main"))
        {
            await store.OpenAsync(cancellationToken: Ct);
            await WriteAsync(store, Doc("a", "amber"));
            await Factory.MarkSchemaOutdatedAsync("main", Ct);
        }
        SqliteConnection.ClearAllPools();
    }
}
