// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Security.AccessControl;
using System.Security.Principal;
using ContextIndex.Engine.Events;
using ContextIndex.Engine.Searching;
using ContextIndex.Engine.Storage;
using ContextIndex.Engine.Stores;
using ContextIndex.Engine.Testing;
using Microsoft.Data.Sqlite;

namespace ContextIndex.Engine.Store.Sqlite.Tests;

/// <summary>Sealed read-only editions: from a file and from a stream.</summary>
[RequiresNative("SQLite")]
public sealed class SqliteEditionTests : IAsyncDisposable
{
    private static readonly Guid Source = Guid.Parse("5b0c8f0e-77a1-4d52-9d3e-1c0a9b8f7e01");
    private static readonly float[] Query = [1, 0, 0, 0];
    private readonly SqliteStoreFactory _factory = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public enum From
    {
        File,
        Stream,
        UnseekableStream,
    }

    [Fact]
    public async Task Sealing_writes_one_compact_file_and_leaves_the_store_usable()
    {
        await using var store = await CreateStoreAsync("source");
        var path = EditionPath("one file");
        await store.SealAsync(path, Ct);

        Assert.Equal([path], Directory.GetFiles(Path.GetDirectoryName(path)!));
        var header = (await File.ReadAllBytesAsync(path, Ct))[..100];
        Assert.Equal("CIXE"u8.ToArray(), header[68..72]);
        Assert.Equal([1, 1], header[18..20]); // Not in write-ahead-log mode.
        await store.UpsertDocumentsAsync([Document("later", "later")], Ct);

        var error = await Assert.ThrowsAsync<StoreUnavailableException>(async () => await store.SealAsync(path, Ct));
        Assert.Equal(EngineMessageCodes.EditionExists, error.ErrorCode);
        var missingFolder = await Assert.ThrowsAsync<StoreFailureException>(async () =>
            await store.SealAsync(Path.Combine(_factory.Directory, "missing", "x.db"), Ct));
        Assert.Equal(EngineMessageCodes.StoreAccessFailed, missingFolder.ErrorCode);
        Assert.Equal([path], Directory.GetFiles(Path.GetDirectoryName(path)!));
    }

    [Theory]
    [InlineData(From.File)]
    [InlineData(From.Stream)]
    [InlineData(From.UnseekableStream)]
    public async Task An_edition_answers_everything_its_source_does_and_stays_byte_identical(From from)
    {
        await using var source = await CreateStoreAsync("source");
        var path = EditionPath("identical #1 100%?".Replace("?", OperatingSystem.IsWindows() ? "" : "?", StringComparison.Ordinal));
        await source.SealAsync(path, Ct);
        var before = await File.ReadAllBytesAsync(path, Ct);

        await using (var edition = Open(path, from))
        {
            var opened = await EngineStoreOpener.OpenAsync(edition, ReadOnly, cancellationToken: Ct);
            Assert.True(opened.Info.IsSealed);
            Assert.False(opened.RebuildRequired);
            Assert.Equal(SqliteIndexStore.SchemaVersion, opened.Info.SchemaVersion);
            Assert.Equal(await IdOfAsync("source"), opened.Info.InstanceId);

            Assert.Equal(await ReadAllAsync(source), await ReadAllAsync(edition));
            await using (var snapshot = await edition.BeginReadSnapshotAsync("c", Ct))
            {
                Assert.Equal(await ReadAllAsync(source), await ReadAllAsync(snapshot.Reader));
                Assert.True(await snapshot.IsCurrentAsync(Ct));
            }
            await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(async () => await ReadAllAsync(edition), Ct)));
            GC.Collect();
            Assert.Equal(await ReadAllAsync(source), await ReadAllAsync(edition));
        }
        Assert.Equal(before, await File.ReadAllBytesAsync(path, Ct));
        Assert.Equal([path], Directory.GetFiles(Path.GetDirectoryName(path)!));
    }

    [Theory]
    [InlineData(From.File)]
    [InlineData(From.Stream)]
    public async Task Every_write_to_an_edition_is_refused_with_StoreReadOnly(From from)
    {
        await using var source = await CreateStoreAsync("source");
        var path = EditionPath("writes");
        await source.SealAsync(path, Ct);
        await using var edition = Open(path, from);
        await edition.OpenAsync(StoreOpenMode.ReadOnly, cancellationToken: Ct);
        Func<Task>[] writes =
        [
            async () => await edition.UpsertDocumentsAsync([Document("x", "x")], Ct),
            async () => await edition.UpsertStreamedDocumentAsync(Document("x", "x") with { Chunks = [] }, NoChunks(), Ct),
            async () => await edition.UpdateRevisionsAsync("c", [new RevisionUpdate(Source, "a", "t")], Ct),
            async () => await edition.StoreEmbeddingsAsync("c", "m", [new ChunkEmbedding(1, Query)], Ct),
            async () => await edition.MaintainVectorIndexAsync("c", "m", Ct),
            async () => await edition.PruneEmbeddingsAsync([], Ct),
            async () => await edition.ReuseEmbeddingsAsync("c", "m", Ct),
            async () => await edition.DeleteDocumentsAsync("c", Source, ["a"], Ct),
            async () => await edition.DeleteSourceAsync("c", Source, Ct),
            async () => await edition.DeleteCollectionAsync("c", Ct),
            async () => await edition.BeginRunAsync("c", Source, Ct),
            async () => await edition.MarkSeenAsync(new SweepRun("c", Source, 1), ["a"], Ct),
            async () => await edition.RemoveUnseenAsync(new SweepRun("c", Source, 1), Ct),
            async () => await edition.ImportAsync(new NoImport(), Ct),
            async () => await edition.ReplaceGraphAsync("c", GraphData.Empty, Ct),
            async () => await edition.SetMetaAsync("k", "v", Ct),
            async () => await edition.SetFormatFingerprintAsync("f", Ct),
            async () => await edition.RenewInstanceIdAsync(Ct),
        ];
        foreach (var write in writes)
        {
            var error = await Assert.ThrowsAsync<StoreReadOnlyException>(write);
            Assert.Equal(EngineMessageCodes.StoreReadOnly, error.ErrorCode);
        }
        Assert.NotNull(await edition.FindDocumentAsync("c", Source, "a", Ct));
    }

    [Theory]
    [InlineData(From.File)]
    [InlineData(From.Stream)]
    public async Task An_edition_never_opens_for_writing_and_is_never_reset(From from)
    {
        await using var source = await CreateStoreAsync("source");
        var path = EditionPath("read-write");
        await source.SealAsync(path, Ct);
        await SetUserVersionAsync(path, SqliteIndexStore.SchemaVersion - 1);
        var before = await File.ReadAllBytesAsync(path, Ct);

        await using (var writable = Open(path, from))
        {
            var sealedError = await Assert.ThrowsAsync<StoreUnavailableException>(async () => await writable.OpenAsync(cancellationToken: Ct));
            Assert.Equal(EngineMessageCodes.StoreSealed, sealedError.ErrorCode);
        }
        await using (var outdated = Open(path, from))
        {
            var error = await Assert.ThrowsAsync<StoreUnavailableException>(async () =>
                await outdated.OpenAsync(StoreOpenMode.ReadOnly, cancellationToken: Ct));
            Assert.Equal(EngineMessageCodes.StoreSchemaOutdated, error.ErrorCode);
        }
        SqliteConnection.ClearAllPools();
        Assert.Equal(before, await File.ReadAllBytesAsync(path, Ct));
    }

    [Fact]
    public async Task An_edition_opens_from_a_folder_nobody_may_write_to()
    {
        await using var source = await CreateStoreAsync("source");
        var path = EditionPath("locked folder");
        await source.SealAsync(path, Ct);
        var folder = Path.GetDirectoryName(path)!;
        using (DenyWrites(folder))
        {
            var denied = Record.Exception(() => File.WriteAllText(Path.Combine(folder, "probe"), "x"));
            Assert.SkipWhen(denied is null, "This account may write everywhere.");
            await using var edition = new SqliteIndexStore(path);
            await edition.OpenAsync(StoreOpenMode.ReadOnly, cancellationToken: Ct);
            Assert.Equal(await ReadAllAsync(source), await ReadAllAsync(edition));
        }
    }

    [Fact]
    public async Task A_stream_over_the_limit_or_without_a_seal_is_refused_and_every_stream_is_disposed()
    {
        await using var source = await CreateStoreAsync("source");
        var path = EditionPath("limits");
        await source.SealAsync(path, Ct);
        var bytes = await File.ReadAllBytesAsync(path, Ct);
        var opened = new List<MemoryStream>();

        async Task<string> FailAsync(byte[] content, int maxBytes, bool seekable)
        {
            await using var store = new SqliteIndexStore(_ =>
            {
                MemoryStream stream = seekable ? new MemoryStream(content) : new UnseekableStream(content);
                opened.Add(stream);
                return ValueTask.FromResult<Stream>(stream);
            })
            { MaxEditionStreamBytes = maxBytes };
            return (await Assert.ThrowsAsync<StoreUnavailableException>(async () =>
                await store.OpenAsync(StoreOpenMode.ReadOnly, cancellationToken: Ct))).ErrorCode;
        }

        foreach (var seekable in new[] { true, false })
        {
            Assert.Equal(EngineMessageCodes.EditionTooLarge, await FailAsync(bytes, bytes.Length - 1, seekable));
            Assert.Equal(EngineMessageCodes.StoreNotSealed, await FailAsync([1, 2, 3], 1_000, seekable));
            Assert.Equal(EngineMessageCodes.StoreNotSealed, await FailAsync([], 1_000, seekable));
            Assert.Equal(EngineMessageCodes.StoreNotSealed, await FailAsync(WithoutSeal(bytes), bytes.Length, seekable));
        }
        Assert.Equal(8, opened.Count);
        Assert.All(opened, stream => Assert.False(stream.CanRead));

        await using var exact = new SqliteIndexStore(_ => ValueTask.FromResult<Stream>(new UnseekableStream(bytes)))
        {
            MaxEditionStreamBytes = bytes.Length,
        };
        await exact.OpenAsync(StoreOpenMode.ReadOnly, cancellationToken: Ct);
        Assert.NotNull(await exact.FindDocumentAsync("c", Source, "a", Ct));
        Assert.Empty(exact.DatabasePath);
    }

    [Fact]
    public async Task A_truncated_edition_fails_with_StoreDamaged()
    {
        await using var source = await CreateStoreAsync("source");
        var path = EditionPath("truncated");
        await source.SealAsync(path, Ct);
        var bytes = (await File.ReadAllBytesAsync(path, Ct))[..8192];
        await using var edition = new SqliteIndexStore(_ => ValueTask.FromResult<Stream>(new MemoryStream(bytes)));
        var error = await Assert.ThrowsAsync<StoreFailureException>(async () =>
        {
            await edition.OpenAsync(StoreOpenMode.ReadOnly, cancellationToken: Ct);
            await ReadAllAsync(edition);
        });
        Assert.Equal(EngineMessageCodes.StoreDamaged, error.ErrorCode);
    }

    [Fact]
    public async Task The_run_history_in_the_index_file_is_not_shipped()
    {
        await using var source = await CreateStoreAsync("with-journal");
        await using var journal = new SqliteRunJournal(source.DatabasePath);
        await journal.StartAsync(new Runs.IndexRun
        {
            Id = Guid.NewGuid(), CollectionId = "c", Owner = "build-computer-name", StartedAt = DateTimeOffset.UtcNow,
        }, Ct);
        var path = EditionPath("journal");
        await source.SealAsync(path, Ct);
        Assert.True((await File.ReadAllBytesAsync(path, Ct)).AsSpan().IndexOf("build-computer-name"u8) < 0);
        Assert.Single(await journal.ListAsync(new Runs.RunListQuery(), Ct));
    }

    [Fact]
    public async Task Editions_and_a_writable_store_answer_one_search_together()
    {
        await using (var source = await CreateStoreAsync("source"))
        {
            await source.SealAsync(EditionPath("set"), Ct);
        }
        await using var set = new StoreSet(new StoreSetOptions { IdleTimeout = Timeout.InfiniteTimeSpan });
        set.Register(new StoreRegistration("writable", _ => new SqliteIndexStore(_factory.PathOf("source"))));
        set.Register(new StoreRegistration("file", _ => Open(EditionPath("set"), From.File)) { Mode = StoreOpenMode.ReadOnly });
        set.Register(new StoreRegistration("stream", _ => Open(EditionPath("set"), From.Stream)) { Mode = StoreOpenMode.ReadOnly });
        var result = await set.SearchAsync(new SearchQuery("alpha", ["c"], SearchMode.Keyword), cancellationToken: Ct);
        Assert.Empty(result.Failures);
        Assert.Equal(["file", "stream", "writable"], result.Hits.Select(hit => hit.StoreId));
        Assert.Single(set.Stores.Select(store => store.InstanceId).Distinct());
    }

    /// <summary>
    /// The schema of a file is code that SQLite runs. In an edition from elsewhere, a view in the place of a table could compute without
    /// end at the first question.
    /// </summary>
    [Theory]
    [InlineData("DROP TABLE documents; CREATE VIEW documents AS WITH RECURSIVE n(id) AS (SELECT 1 UNION ALL SELECT id + 1 FROM n) SELECT id FROM n;")]
    [InlineData("CREATE VIEW extra AS SELECT 1 AS a;")]
    [InlineData("DROP VIEW chunk_search; CREATE VIEW chunk_search(id, search_text) AS SELECT id, hex(randomblob(400000000)) FROM chunks;")]
    [InlineData("DROP VIEW chunk_search;")]
    [InlineData("CREATE TRIGGER extra AFTER INSERT ON meta BEGIN DELETE FROM documents; END;")]
    [InlineData("CREATE INDEX extra ON documents(hex(randomblob(title)));", false)]
    [InlineData("CREATE INDEX extra ON documents(upper(title));")]
    [InlineData("DROP TABLE meta; CREATE TABLE meta(key TEXT PRIMARY KEY, value TEXT AS (hex(zeroblob(400000000)))) WITHOUT ROWID;")]
    [InlineData("DROP TABLE meta;")]
    public async Task An_edition_with_another_schema_is_refused(string change, bool isPossible = true)
    {
        await using (var source = await CreateStoreAsync("source"))
        {
            await source.SealAsync(EditionPath("changed"), Ct);
        }
        if (!isPossible)
        {
            await Assert.ThrowsAsync<SqliteException>(() => ExecuteAsync(EditionPath("changed"), change));
            return;
        }
        await ExecuteAsync(EditionPath("changed"), change);
        foreach (var from in (From[])[From.File, From.Stream])
        {
            await using var edition = Open(EditionPath("changed"), from);
            var error = await Assert.ThrowsAsync<StoreFailureException>(async () => await edition.OpenAsync(StoreOpenMode.ReadOnly, cancellationToken: Ct));
            Assert.Equal(EngineMessageCodes.StoreDamaged, error.ErrorCode);
        }
    }

    [Fact]
    public async Task Tables_of_the_host_do_not_make_an_edition_unusable()
    {
        await using (var source = await CreateStoreAsync("source"))
        {
            await source.SealAsync(EditionPath("host"), Ct);
        }
        await ExecuteAsync(EditionPath("host"), "CREATE TABLE host(a TEXT PRIMARY KEY, b TEXT); CREATE INDEX host_b ON host(b); ANALYZE;");
        await using var edition = Open(EditionPath("host"), From.File);
        Assert.True((await edition.OpenAsync(StoreOpenMode.ReadOnly, cancellationToken: Ct)).IsSealed);
    }

    public ValueTask DisposeAsync() => _factory.DisposeAsync();

    private static EngineStoreOpenOptions ReadOnly => new() { Mode = StoreOpenMode.ReadOnly };

    private string EditionPath(string name)
    {
        var folder = Path.Combine(_factory.Directory, "editions", name);
        Directory.CreateDirectory(folder);
        return Path.Combine(folder, name + ".db");
    }

    private static SqliteIndexStore Open(string path, From from) => from switch
    {
        From.File => new SqliteIndexStore(path),
        From.Stream => new SqliteIndexStore(_ => ValueTask.FromResult<Stream>(File.OpenRead(path))),
        _ => new SqliteIndexStore(async ct => new UnseekableStream(await File.ReadAllBytesAsync(path, ct))),
    };

    private async Task<SqliteIndexStore> CreateStoreAsync(string name)
    {
        var store = new SqliteIndexStore(_factory.PathOf(name));
        await EngineStoreOpener.OpenAsync(store, cancellationToken: Ct);
        await store.UpsertDocumentsAsync([Document("a", "alpha"), Document("ملف", "النص beta"), Document("gone", "gone")], Ct);
        var pending = (await store.GetPendingEmbeddingsPageAsync("c", "m", null, 100, Ct)).Items;
        await store.StoreEmbeddingsAsync(
            "c", "m", [.. pending.Select((p, i) => new ChunkEmbedding(p.ChunkId, new float[] { 1, i, 0, 0 }))], Ct);
        await store.DeleteDocumentsAsync("c", Source, ["gone"], Ct);
        await store.SetMetaAsync("host", "value", Ct);
        return store;
    }

    private async Task<string?> IdOfAsync(string name)
    {
        await using var store = new SqliteIndexStore(_factory.PathOf(name));
        return (await store.OpenAsync(cancellationToken: Ct)).InstanceId;
    }

    private static async Task<string> ReadAllAsync(IndexStoreBase store)
    {
        var lines = new List<string>();
        foreach (var document in (await store.ListDocumentsAsync(new DocumentListQuery("c"), Ct)).Items)
        {
            lines.Add($"{document.Id} {document.Key} {await store.GetDocumentContentAsync(document.Id, Ct)}");
        }
        foreach (var term in new[] { "alpha", "beta", "gone" })
        {
            var hits = await store.KeywordSearchAsync(new KeywordQuery(term, [term], new SearchFilter(["c"])), Ct);
            lines.Add(term + ": " + string.Join(",", hits.Select(hit => hit.ChunkId)));
        }
        var vectors = await store.SearchVectorsAsync(new VectorQuery("m", Query, 10, new SearchFilter(["c"])), Ct);
        lines.Add(string.Join(",", vectors.Select(hit => $"{hit.ChunkId}={hit.Score}")));
        lines.Add($"{await store.GetGenerationAsync("c", Ct)} {await store.GetMetaAsync("host", Ct)} {await store.GetStatisticsAsync("c", Ct)}");
        return string.Join("\n", lines);
    }

    private static byte[] WithoutSeal(byte[] edition)
    {
        var copy = edition.ToArray();
        copy[71] ^= 1;
        return copy;
    }

    private static Task SetUserVersionAsync(string path, int version) => ExecuteAsync(path, $"PRAGMA user_version = {version};");

    private static async Task ExecuteAsync(string path, string sql)
    {
        await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        await connection.OpenAsync(Ct);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(Ct);
    }

    private static IDisposable DenyWrites(string folder)
    {
        var directory = new DirectoryInfo(folder);
        if (!OperatingSystem.IsWindows())
        {
            var mode = directory.UnixFileMode;
            directory.UnixFileMode = UnixFileMode.UserRead | UnixFileMode.UserExecute;
            return new Undo(() =>
            {
                if (!OperatingSystem.IsWindows())
                {
                    File.SetUnixFileMode(folder, mode);
                }
            });
        }
        var rule = new FileSystemAccessRule(
            WindowsIdentity.GetCurrent().User!, FileSystemRights.CreateFiles | FileSystemRights.CreateDirectories, AccessControlType.Deny);
        var access = directory.GetAccessControl();
        access.AddAccessRule(rule);
        directory.SetAccessControl(access);
        return new Undo(() =>
        {
            if (OperatingSystem.IsWindows())
            {
                access.RemoveAccessRule(rule);
                directory.SetAccessControl(access);
            }
        });
    }

    private static async IAsyncEnumerable<DocumentChunk> NoChunks()
    {
        await Task.Yield();
        yield break;
    }

    private static IndexDocument Document(string key, string text) => new()
    {
        CollectionId = "c",
        SourceId = Source,
        Key = key,
        Kind = DocumentKind.Text,
        ContentHash = ContentHash.Compute(text),
        Chunks = [new DocumentChunk(0, text)],
    };

    private sealed class Undo(Action action) : IDisposable
    {
        public void Dispose() => action();
    }

    private sealed class UnseekableStream(byte[] content) : MemoryStream(content)
    {
        public override bool CanSeek => false;
    }

    private sealed class NoImport : IStoreImportReader
    {
        public async IAsyncEnumerable<ExportedDocument> ReadAsync(
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await Task.Yield();
            yield break;
        }
    }
}
