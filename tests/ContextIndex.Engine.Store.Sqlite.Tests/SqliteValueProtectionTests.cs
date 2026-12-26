// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Runtime.CompilerServices;
using System.Text;
using ContextIndex.Engine.Storage;
using ContextIndex.Engine.Testing;
using Microsoft.Data.Sqlite;

namespace ContextIndex.Engine.Store.Sqlite.Tests;

[RequiresNative("SQLite")]
public sealed class ProtectedSqliteStoreRequiredContractTests : RequiredStoreContractTests<ProtectedStoreFactory<SqliteStoreFactory>>;

/// <summary>REQUIRED contract tests with randomized titles and headings.</summary>
public sealed class RandomizedHeadingsSqliteRequiredContractTests : RequiredStoreContractTests<RandomizedHeadingsStoreFactory<SqliteStoreFactory>>;

[RequiresNative("SQLite")]
[Collection(nameof(MemoryMeasurement))]
public sealed class ProtectedSqliteStoreOptionalContractTests : OptionalStoreContractTests<ProtectedStoreFactory<SqliteStoreFactory>>;

/// <summary>Hybrid search with SQLite's full-text index over keyword tokens.</summary>
[RequiresNative("SQLite")]
public sealed class ProtectedSqliteHybridSearchTests : HybridSearchTests<ProtectedStoreFactory<SqliteStoreFactory>>;

/// <summary><see cref="ValueProtectingIndexStore"/> over a SQLite file: what the file holds, held snapshots, a new key.</summary>
[RequiresNative("SQLite")]
public sealed class SqliteValueProtectionTests : StoreTestBase<ProtectedStoreFactory<SqliteStoreFactory>>
{
    private static readonly string[] Secrets = ["Quokkalumen", "Marmalade Ledger", "Wibblesworth", "Xylophonic", "zanzibarian"];

    [Fact]
    public async Task The_file_holds_none_of_the_protected_values_and_a_store_without_the_decorator_is_unchanged()
    {
        var document = SecretDocument();
        await using (var store = Factory.Create("protected"))
        {
            await store.OpenAsync(cancellationToken: Ct);
            await WriteAsync(store, document);
            await EmbedAllAsync(store);
            Assert.Single(await store.KeywordSearchAsync(new KeywordQuery("quokkalumen", ["Quokkalumen"], new SearchFilter([CollectionA])), Ct));
        }
        await using (var plain = Factory.Inner.Create("plain"))
        {
            await plain.OpenAsync(cancellationToken: Ct);
            await WriteAsync(plain, document);
            await EmbedAllAsync(plain);
        }
        SqliteConnection.ClearAllPools();

        var protectedBytes = FileBytes("protected");
        var plainBytes = FileBytes("plain");
        string[] hashes = [document.ContentHash, .. document.Chunks.Select(chunk => chunk.TextHash)];
        foreach (var secret in Secrets.Concat(hashes))
        {
            Assert.False(Contains(protectedBytes, secret), $"The protected file holds '{secret}'.");
        }
        // The same document without the decorator: the file holds the plain values, as before.
        Assert.All(Secrets.Concat(hashes), secret => Assert.True(Contains(plainBytes, secret), $"The plain file lacks '{secret}'."));
        // Keys stay plain: the store finds, sweeps and deletes by them.
        Assert.True(Contains(protectedBytes, document.Key));
    }

    [Fact]
    public async Task Reads_through_a_held_snapshot_are_decrypted()
    {
        var store = await OpenStoreAsync();
        var document = SecretDocument();
        await WriteAsync(store, document);
        Assert.Equal(CapabilityLevel.Native, store.Capabilities.ReadSnapshot);
        await using var snapshot = await store.BeginReadSnapshotAsync(CollectionA, Ct);
        Assert.IsType<ValueProtectingIndexStore>(snapshot.Reader);
        Assert.NotSame(store, snapshot.Reader);
        await WriteAsync(store, Doc("later", "written after the snapshot began"));

        var stored = await snapshot.Reader.FindDocumentAsync(CollectionA, SourceA, document.Key, Ct);
        Assert.Equal(document.Title, stored!.Title);
        Assert.Equal(document.Chunks.Select(chunk => chunk.Text), (await ChunksOfAsync(snapshot.Reader, stored.Id)).Select(chunk => chunk.Text));
        var hit = Assert.Single(await snapshot.Reader.KeywordSearchAsync(
            new KeywordQuery("wibblesworth", ["wibblesworth"], new SearchFilter([CollectionA])), Ct));
        Assert.Equal(document.Key, hit.DocumentKey);
        Assert.Null(await snapshot.Reader.FindDocumentAsync(CollectionA, SourceA, "later", Ct));
        await Assert.ThrowsAsync<StoreReadOnlyException>(async () => await snapshot.Reader.UpsertDocumentsAsync([Doc("x")], Ct));
    }

    [Fact]
    public async Task Export_and_import_protect_a_plain_store_and_move_a_store_to_a_new_key()
    {
        var document = SecretDocument();
        await using var plain = Factory.Inner.Create("plain");
        await plain.OpenAsync(cancellationToken: Ct);
        await WriteAsync(plain, document);
        await EmbedAllAsync(plain);

        // A store written without protection becomes a protected one.
        var protectedStore = await OpenStoreAsync("protected");
        var imported = await CopyAsync(plain, protectedStore);
        Assert.Equal(1, imported.Documents);
        Assert.Equal(document.Chunks.Count, imported.Vectors);

        // A new key: export with the old one, import with the new one.
        using var newCodec = new AesGcmStoreValueCodec(ProtectedStoreFactory<SqliteStoreFactory>.OtherKey);
        await using var rotated = Factory.Create("rotated", newCodec);
        await rotated.OpenAsync(cancellationToken: Ct);
        await CopyAsync(protectedStore, rotated);

        var stored = await rotated.FindDocumentAsync(CollectionA, SourceA, document.Key, Ct);
        Assert.Equal(document.Title, stored!.Title);
        Assert.Equal(document.ContentHash, stored.ContentHash);
        Assert.Equal(document.Chunks.Select(chunk => chunk.Text), (await ChunksOfAsync(rotated, stored.Id)).Select(chunk => chunk.Text));
        Assert.Single(await rotated.KeywordSearchAsync(new KeywordQuery("quokkalumen", ["quokkalumen"], new SearchFilter([CollectionA])), Ct));
        Assert.Equal(document.Chunks.Count, (await rotated.GetStatisticsAsync(CollectionA, Ct)).Vectors);

        await using var oldKey = Factory.Create("rotated");
        var error = await Assert.ThrowsAsync<StoreUnavailableException>(async () => await oldKey.OpenAsync(cancellationToken: Ct));
        Assert.Equal(EngineMessageCodes.StoreKeyMismatch, error.ErrorCode);
    }

    private static async Task<ImportResult> CopyAsync(IndexStoreBase source, IndexStoreBase target)
    {
        var buffer = new BufferedTransfer();
        await source.ExportAsync(CollectionA, buffer, Ct);
        var result = await target.ImportAsync(buffer, Ct);
        Assert.Empty(result.Rejected);
        return result;
    }

    private static IndexDocument SecretDocument() => Doc("row:42", ["Quokkalumen budget", "the zanzibarian Wibblesworth note"], language: "en") with
    {
        Title = "Marmalade Ledger",
        Attributes = new Dictionary<string, string> { ["owner"] = "Wibblesworth" },
        Chunks =
        [
            new DocumentChunk(0, "Quokkalumen budget") { HeadingPath = ["Xylophonic"] },
            new DocumentChunk(1, "the zanzibarian Wibblesworth note", searchText: "zanzibarian wibblesworth note") { HeadingPath = ["Xylophonic"] },
        ],
    };

    private byte[] FileBytes(string storage)
    {
        var path = Factory.Inner.PathOf(storage);
        var bytes = new List<byte>(File.ReadAllBytes(path));
        foreach (var companion in new[] { path + "-wal", path + "-shm", path + "-journal" })
        {
            if (File.Exists(companion))
            {
                bytes.AddRange(File.ReadAllBytes(companion));
            }
        }
        return [.. bytes];
    }

    /// <summary>Whether the bytes hold the text in UTF-8 or UTF-16, in any case.</summary>
    private static bool Contains(byte[] bytes, string text)
    {
        foreach (var form in new[] { text, text.ToLowerInvariant(), text.ToUpperInvariant() })
        {
            if (bytes.AsSpan().IndexOf(Encoding.UTF8.GetBytes(form)) >= 0 || bytes.AsSpan().IndexOf(Encoding.Unicode.GetBytes(form)) >= 0)
            {
                return true;
            }
        }
        return false;
    }

    private sealed class BufferedTransfer : IStoreExportWriter, IStoreImportReader
    {
        private readonly List<ExportedDocument> _documents = [];

        public ValueTask WriteAsync(ExportedDocument document, CancellationToken cancellationToken)
        {
            _documents.Add(document);
            return ValueTask.CompletedTask;
        }

        public async IAsyncEnumerable<ExportedDocument> ReadAsync([EnumeratorCancellation] CancellationToken cancellationToken)
        {
            foreach (var document in _documents)
            {
                await Task.Yield();
                yield return document;
            }
        }
    }
}
