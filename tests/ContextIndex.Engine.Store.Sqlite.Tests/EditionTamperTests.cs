// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using ContextIndex.Engine.Storage;
using ContextIndex.Engine.Testing;
using Microsoft.Data.Sqlite;

namespace ContextIndex.Engine.Store.Sqlite.Tests;

/// <summary>Every way to change a signed file, and what the verifier says about it.</summary>
[RequiresNative("SQLite")]
public sealed class EditionTamperTests : IAsyncDisposable
{
    private static readonly Dictionary<string, (EditionStatus Expected, Func<EditionFixture, string, Task> Change)> Changes = new()
    {
        // Rows.
        ["a bit in a chunk"] = (EditionStatus.ContentChanged, (_, path) => EditFileAsync(path, bytes =>
        {
            bytes[bytes.AsSpan().IndexOf("alpha"u8)] ^= 1;
            return bytes;
        })),
        ["an updated chunk"] = Sql("UPDATE chunks SET text = 'gamma' WHERE id = 1;"),
        ["a deleted row"] = Sql("DELETE FROM chunks WHERE id = 1;"),
        ["an added row"] = Sql("INSERT INTO meta(key, value) VALUES('new', 'row');"),
        ["two rows with exchanged ids"] = Sql(
            "UPDATE chunks SET id = 99 WHERE id = 1; UPDATE chunks SET id = 1 WHERE id = 2; UPDATE chunks SET id = 2 WHERE id = 99;"),
        ["a value moved to the next column"] = Sql("UPDATE documents SET language = title, title = NULL WHERE id = 1;"),
        ["a value of another type"] = Sql("UPDATE chunks SET text = CAST(text AS BLOB) WHERE id = 1;"),
        ["a changed vector"] = Sql("UPDATE embeddings SET vector = zeroblob(length(vector)) WHERE chunk_id = 1;"),
        ["a raised id counter"] = Sql("UPDATE sqlite_sequence SET seq = seq + 1;"),

        // What the searches read instead of the rows.
        ["a passage hidden from the keyword search, its text unchanged"] = Sql("UPDATE chunks_fts SET search_text = 'zzz' WHERE rowid = 1;"),
        ["another text for the keyword index to read"] = Sql(
            "DROP VIEW chunk_search; CREATE VIEW chunk_search(id, search_text) AS SELECT id, 'zzz' FROM chunks;"),
        ["a keyword index without entries"] = Sql("DELETE FROM chunks_fts_data WHERE id > 10;"),
        ["another ranking of the keyword search"] = Sql("INSERT INTO chunks_fts(chunks_fts, rank) VALUES('rank', 'bm25(10.0)');"),
        ["an index that misses a row"] = (EditionStatus.ContentChanged, (_, path) => EmptyIndexAsync(path)),
        ["planner statistics"] = Sql("ANALYZE;"),

        // The manifest and the signature.
        ["a changed manifest"] = Manifest(json => json.Replace(EditionFixture.Press, "Another University Press")),
        ["a manifest with more white space"] = Manifest(json => json + " "),
        ["a manifest that is no JSON"] = Manifest(_ => "{"),
        ["another algorithm in the manifest"] = Manifest(json => json.Replace("ecdsa-p256-sha256", "none")),
        ["a manifest of a later format"] = Manifest(json => json.Replace("\"format\":1", "\"format\":2"), EditionStatus.SchemaMismatch),
        ["a bit in the signature"] = (EditionStatus.SignatureInvalid, async (_, path) =>
        {
            var signature = await BlobAsync(path, "signature");
            signature[40] ^= 1;
            await EditionFixture.ExecuteAsync(path, "UPDATE edition_manifest SET signature = @value;", ("@value", signature));
        }),
        ["an empty signature"] = Sql("UPDATE edition_manifest SET signature = x'';", EditionStatus.SignatureInvalid),
        ["a signature of zeros"] = Sql("UPDATE edition_manifest SET signature = zeroblob(64);", EditionStatus.SignatureInvalid),
        ["the signature of another edition"] =
            (EditionStatus.SignatureInvalid, (fixture, path) => CopyManifestAsync(fixture, path, "signature")),
        ["manifest and signature of another edition"] =
            (EditionStatus.ContentChanged, (fixture, path) => CopyManifestAsync(fixture, path, "manifest", "signature")),
        ["two manifests"] = Sql("INSERT INTO edition_manifest SELECT 2, manifest, signature FROM edition_manifest;"),
        ["no manifest row"] = Sql("DELETE FROM edition_manifest;"),
        ["a manifest table of another shape"] = Sql("ALTER TABLE edition_manifest ADD COLUMN extra TEXT;"),
        ["no manifest table"] = Sql("DROP TABLE edition_manifest;", EditionStatus.Unsigned),

        // The schema.
        ["an older schema version"] = Sql($"PRAGMA user_version = {SqliteIndexStore.SchemaVersion - 1};", EditionStatus.SchemaMismatch),
        ["a newer schema version"] = Sql($"PRAGMA user_version = {SqliteIndexStore.SchemaVersion + 1};", EditionStatus.SchemaMismatch),
        ["a trigger"] = Sql("CREATE TRIGGER t AFTER INSERT ON meta BEGIN DELETE FROM chunks; END;"),
        ["a view"] = Sql("CREATE VIEW v AS SELECT text FROM chunks;"),
        ["a view in place of a table"] = Sql("ALTER TABLE meta RENAME TO meta2; CREATE VIEW meta AS SELECT * FROM meta2;"),
        ["another table"] = Sql("CREATE TABLE extra(x);"),
        ["a virtual table"] = Sql("CREATE VIRTUAL TABLE extra USING fts5(x);"),
        ["another index"] = Sql("CREATE INDEX extra ON chunks(text);"),
        ["a missing index"] = Sql("DROP INDEX chunks_text_hash;"),
        ["a missing table"] = Sql("DROP TABLE graph_edges;"),
        ["another column"] = Sql("ALTER TABLE chunks ADD COLUMN extra TEXT;"),
        ["a computed column"] = Sql("ALTER TABLE chunks ADD COLUMN extra TEXT GENERATED ALWAYS AS (upper(text)) VIRTUAL;"),
        ["a table written through an attached database"] = (EditionStatus.ContentChanged, (fixture, path) => EditionFixture.ExecuteAsync(
            fixture.PathOf("attacker"),
            $"ATTACH DATABASE '{path}' AS edition; CREATE TABLE edition.extra(x); DETACH DATABASE edition;")),

        // The file and the files beside it.
        ["a change in a write-ahead log"] = (EditionStatus.ContentChanged, (_, path) => AddWriteAheadLogAsync(path)),
        ["a rollback journal beside the file"] =
            (EditionStatus.ContentChanged, (_, path) => File.WriteAllBytesAsync(path + "-journal", [1], Ct)),
        ["the header of write-ahead-log mode"] = (EditionStatus.ContentChanged, (_, path) => EditFileAsync(path, bytes =>
        {
            bytes[18] = bytes[19] = 2;
            return bytes;
        })),
        ["a page of zeros"] = (EditionStatus.ContentChanged, (_, path) => EditFileAsync(path, bytes =>
        {
            bytes.AsSpan(4096, 4096).Clear();
            return bytes;
        })),
        ["the last page cut off"] = (EditionStatus.ContentChanged, (_, path) => EditFileAsync(path, bytes => bytes[..^4096])),
        ["the second half cut off"] = (EditionStatus.ContentChanged, (_, path) => EditFileAsync(path, bytes => bytes[..(bytes.Length / 2)])),
        ["everything but the header cut off"] = (EditionStatus.ContentChanged, (_, path) => EditFileAsync(path, bytes => bytes[..100])),
    };

    private readonly EditionFixture _fixture = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static TheoryData<string> ChangeNames() => [.. Changes.Keys];

    [Theory]
    [MemberData(nameof(ChangeNames))]
    public async Task A_changed_file_is_never_valid(string change)
    {
        var path = await _fixture.SignAsync("tampered");
        Assert.True((await EditionVerifier.VerifyAsync(path, [_fixture.Trusted], cancellationToken: Ct)).IsValid);
        await Changes[change].Change(_fixture, path);
        SqliteConnection.ClearAllPools();

        var result = await EditionVerifier.VerifyAsync(path, [_fixture.Trusted], cancellationToken: Ct);
        Assert.Equal((Changes[change].Expected, false), (result.Status, result.IsValid));
        Assert.False(string.IsNullOrEmpty(result.Detail));
        Assert.DoesNotContain(_fixture.Folder, result.ToString());
        TestContext.Current.TestOutputHelper?.WriteLine($"{change} | {result.Status} | {result.Detail}");
    }

    [Fact]
    public async Task A_file_signed_again_with_another_key_is_not_from_the_publisher()
    {
        using var attacker = EditionFixture.NewKey();
        var signer = new EcdsaEditionSigner(attacker);
        await using var store = await _fixture.CreateStoreAsync("source");
        var path = _fixture.EditionPath("signed again");
        await store.SealSignedAsync(path, _fixture.Signing(signer), Ct);
        Assert.Equal(EditionStatus.UnknownKey, await StatusAsync(path));

        // The attacker names the key of the publisher and signs with their own.
        var manifest = Encoding.UTF8.GetString(await BlobAsync(path, "manifest"));
        var forged = Encoding.UTF8.GetBytes(manifest.Replace(signer.PublicKey.KeyId, _fixture.Trusted.Key.KeyId));
        var signature = await signer.SignAsync(EditionManifestFormat.SignedBytes(forged), Ct);
        await EditionFixture.ExecuteAsync(path, "UPDATE edition_manifest SET manifest = @manifest, signature = @signature;",
            ("@manifest", forged), ("@signature", signature.ToArray()));
        Assert.Equal(EditionStatus.SignatureInvalid, await StatusAsync(path));
    }

    [Fact]
    public async Task A_signature_made_for_another_purpose_does_not_count()
    {
        var path = await _fixture.SignAsync("purpose");
        // The right key over the manifest alone, without the prefix that says what the signature is for.
        var signature = _fixture.Key.SignData(
            await BlobAsync(path, "manifest"), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        await EditionFixture.ExecuteAsync(path, "UPDATE edition_manifest SET signature = @value;", ("@value", signature));
        Assert.Equal(EditionStatus.SignatureInvalid, await StatusAsync(path));
    }

    [Fact]
    public async Task A_flipped_bit_is_found_or_changes_nothing_that_can_be_read()
    {
        // CONTEXTINDEX_TEST_EDITION_FLIPS: more flips, for a run by hand.
        var flips = int.Parse(
            Environment.GetEnvironmentVariable("CONTEXTINDEX_TEST_EDITION_FLIPS") ?? "400", System.Globalization.CultureInfo.InvariantCulture);
        var path = await _fixture.SignAsync("flips");
        var original = await File.ReadAllBytesAsync(path, Ct);
        var content = await DumpAsync(path);
        var flipped = _fixture.EditionPath("flipped");
        var random = new Random(20261220);
        var unused = 0;
        for (var i = 0; i < flips; i++)
        {
            // Every page in turn, at a random place. Every third flip hits a used byte: most of a small file is empty space.
            var page = i % (original.Length / 4096) * 4096;
            var offset = page + random.Next(4096);
            while (i % 3 == 0 && original[offset] == 0)
            {
                offset = page + random.Next(4096);
            }
            var bytes = original.ToArray();
            bytes[offset] ^= (byte)(1 << random.Next(8));
            await File.WriteAllBytesAsync(flipped, bytes, Ct);
            try
            {
                if ((await EditionVerifier.VerifyAsync(flipped, [_fixture.Trusted], cancellationToken: Ct)).IsValid)
                {
                    unused++;
                    Assert.True(content == await DumpAsync(flipped), $"The flip at {offset} changed the content and was not found.");
                }
            }
            catch (StoreUnavailableException exception) when (exception.ErrorCode == EngineMessageCodes.StoreNotSealed)
            {
                // The mark of a sealed edition itself.
            }
        }
        TestContext.Current.TestOutputHelper?.WriteLine($"{flips} flips, {unused} of them in bytes without a meaning.");
    }

    [Fact]
    public async Task The_store_ignores_files_beside_the_edition()
    {
        var path = await _fixture.SignAsync("side files");
        await AddWriteAheadLogAsync(path);
        await using var edition = new SqliteIndexStore(path);
        await edition.OpenAsync(StoreOpenMode.ReadOnly, cancellationToken: Ct);
        Assert.Equal("value", await edition.GetMetaAsync("host", Ct));
    }

    /// <summary>A new table or column that nobody adds to the digest would be a hole: this test fails then.</summary>
    [Fact]
    public async Task The_content_hash_covers_every_table_and_column()
    {
        await using var store = await _fixture.CreateStoreAsync("source");
        await EditionFixture.ExecuteAsync(store.DatabasePath, "ANALYZE;");
        var path = _fixture.EditionPath("complete");
        await store.SealSignedAsync(path, _fixture.Signing(), Ct);
        Assert.Equal(EditionStatus.Valid, await StatusAsync(path));

        await using var connection = await EditionFixture.OpenAsync(path);
        var tables = await EditionFixture.ReadAsync(connection, "SELECT name FROM sqlite_schema WHERE type = 'table';");
        // The rows of the virtual table are those of its shadow tables; the manifest is signed itself.
        // Only a file of the earlier layout keeps a copy of the text of the keyword index.
        Assert.Equal(
            tables.Select(row => row[0]).Except(["chunks_fts", "edition_manifest"]).Order(StringComparer.Ordinal),
            EditionContent.Tables.Select(table => table.Name).Where(name => name != "chunks_fts_content").Order(StringComparer.Ordinal));
        foreach (var table in EditionContent.Tables.Where(table => tables.Any(row => row[0] == table.Name)))
        {
            var columns = await EditionFixture.ReadAsync(connection, $"SELECT name FROM pragma_table_xinfo('{table.Name}') ORDER BY cid;");
            Assert.Equal(columns.Select(row => row[0]), table.Columns);
            if (!table.Name.StartsWith("sqlite_", StringComparison.Ordinal))
            {
                // Read in the order of the table itself: nothing is sorted, so the memory does not grow with the table.
                var plan = await EditionFixture.ReadAsync(connection, "EXPLAIN QUERY PLAN " + table.Select);
                Assert.DoesNotContain(plan, row => row[3].Contains("TEMP B-TREE", StringComparison.Ordinal));
            }
        }
    }

    public ValueTask DisposeAsync() => _fixture.DisposeAsync();

    // ---------------------------------------------------------------- helpers

    private async Task<EditionStatus> StatusAsync(string path) =>
        (await EditionVerifier.VerifyAsync(path, [_fixture.Trusted], cancellationToken: Ct)).Status;

    private static (EditionStatus, Func<EditionFixture, string, Task>) Sql(
        string sql, EditionStatus expected = EditionStatus.ContentChanged) => (expected, (_, path) => EditionFixture.ExecuteAsync(path, sql));

    private static (EditionStatus, Func<EditionFixture, string, Task>) Manifest(
        Func<string, string> edit, EditionStatus expected = EditionStatus.SignatureInvalid) => (expected, async (_, path) =>
        {
            var before = Encoding.UTF8.GetString(await BlobAsync(path, "manifest"));
            var after = edit(before);
            Assert.NotEqual(before, after);
            await EditionFixture.ExecuteAsync(
                path, "UPDATE edition_manifest SET manifest = @value;", ("@value", Encoding.UTF8.GetBytes(after)));
        });

    private static async Task<byte[]> BlobAsync(string path, string column)
    {
        await using var connection = await EditionFixture.OpenAsync(path);
        return Convert.FromHexString(Assert.Single(await EditionFixture.ReadAsync(connection, $"SELECT {column} FROM edition_manifest;"))[0]);
    }

    private static async Task EditFileAsync(string path, Func<byte[], byte[]> edit) =>
        await File.WriteAllBytesAsync(path, edit(await File.ReadAllBytesAsync(path, Ct)), Ct);

    private static async Task CopyManifestAsync(EditionFixture fixture, string path, params string[] columns)
    {
        var other = await fixture.SignAsync("another edition", text: "another text");
        foreach (var column in columns)
        {
            await EditionFixture.ExecuteAsync(
                path, $"UPDATE edition_manifest SET {column} = @value;", ("@value", await BlobAsync(other, column)));
        }
    }

    /// <summary>The index of the chunk hashes loses its entries, while its table and the text of the schema stay.</summary>
    private static async Task EmptyIndexAsync(string path)
    {
        int page;
        await using (var connection = await EditionFixture.OpenAsync(path))
        {
            var row = Assert.Single(await EditionFixture.ReadAsync(
                connection, "SELECT rootpage FROM sqlite_schema WHERE name = 'chunks_text_hash';"));
            page = int.Parse(row[0], System.Globalization.CultureInfo.InvariantCulture);
        }
        await EditFileAsync(path, bytes =>
        {
            // The number of entries, in the header of the page.
            BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan((page - 1) * 4096 + 3), 0);
            return bytes;
        });
    }

    /// <summary>Puts a write-ahead log beside the edition that changes a value.</summary>
    private static async Task AddWriteAheadLogAsync(string path)
    {
        var work = path + ".work";
        File.Copy(path, work);
        await using (var connection = await EditionFixture.OpenAsync(work))
        {
            await using var command = connection.CreateCommand();
            command.CommandText =
                "PRAGMA journal_mode = WAL; PRAGMA wal_autocheckpoint = 0; UPDATE meta SET value = 'changed' WHERE key = 'host';";
            await command.ExecuteNonQueryAsync(Ct);
            // Copied while the connection is open: closing it would write the log into the file.
            await using var source = new FileStream(work + "-wal", FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            await using var target = File.Create(path + "-wal");
            await source.CopyToAsync(target, Ct);
            Assert.True(target.Length > 0);
        }
        File.Delete(work);
    }

    /// <summary>Everything a host can read: all rows, and the answers that come from the indexes.</summary>
    private static async Task<string> DumpAsync(string path)
    {
        await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = EditionSeal.ImmutableDataSource(path), Mode = SqliteOpenMode.ReadOnly, Pooling = false,
        }.ToString());
        await connection.OpenAsync(Ct);
        var text = new StringBuilder();
        foreach (var sql in EditionContent.Tables.Where(table => table.Name is not ("sqlite_stat1" or "chunks_fts_content")).Select(table => table.Select).Concat(
        [
            "SELECT rowid FROM chunks_fts WHERE chunks_fts MATCH 'alpha' ORDER BY rank",
            "SELECT rowid FROM chunks_fts WHERE chunks_fts MATCH 'beta' ORDER BY rank",
            "SELECT id, text_hash FROM chunks INDEXED BY chunks_text_hash WHERE text_hash > ''",
            "SELECT doc_key FROM documents INDEXED BY documents_collection_kind WHERE collection_id = 'c'",
            "SELECT chunk_id FROM embeddings INDEXED BY embeddings_model WHERE model = 'm'",
        ]))
        {
            foreach (var row in await EditionFixture.ReadAsync(connection, sql))
            {
                text.AppendJoin('|', row).Append('\n');
            }
        }
        return text.ToString();
    }
}
