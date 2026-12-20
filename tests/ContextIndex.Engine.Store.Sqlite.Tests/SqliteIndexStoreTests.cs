// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Storage;
using ContextIndex.Engine.Testing;
using ContextIndex.Engine.Vectors;
using Microsoft.Data.Sqlite;

namespace ContextIndex.Engine.Store.Sqlite.Tests;

/// <summary>Reference-store completeness and the SQLite-specific open rules.</summary>
[RequiresNative("SQLite")]
public sealed class SqliteIndexStoreTests : IAsyncDisposable
{
    private static readonly Guid Source = Guid.Parse("c5a0f7a2-1d3b-4f0e-8b6c-2e9d4a7b1c01");
    private readonly SqliteStoreFactory _factory = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void Every_virtual_member_of_the_store_contract_is_overridden()
    {
        Assert.Empty(StoreCapabilityChecks.MissingOverrides(typeof(SqliteIndexStore)));
    }

    [Fact]
    public void Every_feature_is_native()
    {
        var store = new SqliteIndexStore(_factory.PathOf("unused"));
        Assert.All(Enum.GetValues<StoreFeature>(), feature => Assert.Equal(CapabilityLevel.Native, store.Capabilities.Get(feature)));
        Assert.Empty(StoreCapabilityChecks.FindInconsistencies(typeof(SqliteIndexStore), store.Capabilities));
        Assert.False(File.Exists(_factory.PathOf("unused")));
    }

    [Fact]
    public async Task Content_survives_reopening_the_file()
    {
        var path = _factory.PathOf("persist");
        await using (var store = new SqliteIndexStore(path))
        {
            await store.OpenAsync(cancellationToken: Ct);
            await store.UpsertDocumentsAsync([Document("ملف 😀")], Ct);
        }
        await using var again = new SqliteIndexStore(path);
        var info = await again.OpenAsync(cancellationToken: Ct);
        Assert.False(info.WasReset);
        Assert.Equal(SqliteIndexStore.SchemaVersion, info.SchemaVersion);
        Assert.NotNull(await again.FindDocumentAsync("c", Source, "ملف 😀", Ct));
    }

    [Fact]
    public async Task An_outdated_schema_is_reset_and_reported_never_migrated()
    {
        var path = await CreateWithDocumentAsync("outdated");
        await SetUserVersionAsync(path, -1);

        await using (var noUpgrades = new SqliteIndexStore(path))
        {
            var error = await Assert.ThrowsAsync<StoreUnavailableException>(async () =>
                await noUpgrades.OpenAsync(StoreOpenMode.ReadWrite, StoreUpgradePolicy.NoUpgrades, Ct));
            Assert.Equal(EngineMessageCodes.StoreSchemaOutdated, error.EngineMessage.Code);
        }
        Assert.Equal(-1, await GetUserVersionAsync(path));
        Assert.Equal(1, await CountDocumentsAsync(path));

        await using var store = new SqliteIndexStore(path);
        var info = await store.OpenAsync(StoreOpenMode.ReadWrite, StoreUpgradePolicy.AllowUpgrades, Ct);
        Assert.True(info.WasReset);
        Assert.Null(await store.FindDocumentAsync("c", Source, "doc", Ct));
        Assert.Equal(SqliteIndexStore.SchemaVersion, await GetUserVersionAsync(path));
    }

    [Fact]
    public async Task A_newer_schema_is_never_opened()
    {
        var path = await CreateWithDocumentAsync("newer");
        await SetUserVersionAsync(path, SqliteIndexStore.SchemaVersion + 1);
        await using var store = new SqliteIndexStore(path);
        var error = await Assert.ThrowsAsync<StoreUnavailableException>(async () => await store.OpenAsync(cancellationToken: Ct));
        Assert.Equal(EngineMessageCodes.StoreSchemaNewer, error.EngineMessage.Code);
        Assert.Equal(1, await CountDocumentsAsync(path));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_reset_by_another_store_during_the_open_is_not_repeated(bool outdated)
    {
        var path = outdated ? await CreateOutdatedAsync("raced") : _factory.PathOf("raced-new");
        await using var first = new SqliteIndexStore(path);
        StoreInfo? firstInfo = null;
        await using var second = new SqliteIndexStore(path)
        {
            // The second store has read the old version; the first one now opens completely and writes.
            BeforeSchemaReset = async () =>
            {
                firstInfo = await first.OpenAsync(cancellationToken: Ct);
                await first.SetFormatFingerprintAsync("format", Ct);
                await first.UpsertDocumentsAsync([Document("first")], Ct);
            },
        };
        var secondInfo = await second.OpenAsync(cancellationToken: Ct);

        Assert.Equal(outdated, firstInfo!.WasReset);
        Assert.False(secondInfo.WasReset);
        Assert.Equal("format", secondInfo.FormatFingerprint);
        Assert.NotNull(await second.FindDocumentAsync("c", Source, "first", Ct));
        Assert.Null(await second.FindDocumentAsync("c", Source, "doc", Ct));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Stores_opening_the_same_file_together_reset_it_once(bool outdated)
    {
        var path = outdated ? await CreateOutdatedAsync("together") : _factory.PathOf("together-new");
        // Every store has read the old version before any of them resets.
        var waiting = 0;
        var allRead = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        const int count = 4;
        var opens = Enumerable.Range(0, count).Select(i => Task.Run(async () =>
        {
            await using var store = new SqliteIndexStore(path)
            {
                BeforeSchemaReset = () =>
                {
                    if (Interlocked.Increment(ref waiting) == count)
                    {
                        allRead.SetResult();
                    }
                    return allRead.Task.WaitAsync(TimeSpan.FromSeconds(60), Ct);
                },
            };
            var info = await store.OpenAsync(cancellationToken: Ct);
            await store.UpsertDocumentsAsync([Document($"store {i}")], Ct);
            return info.WasReset;
        }, Ct)).ToArray();
        var resets = await Task.WhenAll(opens);

        Assert.Equal(outdated ? 1 : 0, resets.Count(wasReset => wasReset));
        Assert.Equal(count, await CountDocumentsAsync(path));
    }

    [Fact]
    public async Task A_newer_schema_written_during_the_open_is_kept()
    {
        var path = await CreateOutdatedAsync("raced-newer");
        await using var store = new SqliteIndexStore(path)
        {
            BeforeSchemaReset = () => WriteUserVersionAsync(path, SqliteIndexStore.SchemaVersion + 1),
        };
        var error = await Assert.ThrowsAsync<StoreUnavailableException>(async () => await store.OpenAsync(cancellationToken: Ct));
        Assert.Equal(EngineMessageCodes.StoreSchemaNewer, error.EngineMessage.Code);
        Assert.Equal(SqliteIndexStore.SchemaVersion + 1, await GetUserVersionAsync(path));
        Assert.Equal(1, await CountDocumentsAsync(path));
    }

    [Fact]
    public async Task Read_only_and_NoUpgrades_never_create_a_file()
    {
        var path = _factory.PathOf("missing");
        await using var store = new SqliteIndexStore(path);
        await Assert.ThrowsAsync<StoreUnavailableException>(async () =>
            await store.OpenAsync(StoreOpenMode.ReadOnly, StoreUpgradePolicy.AllowUpgrades, Ct));
        await using var noUpgrades = new SqliteIndexStore(path);
        await Assert.ThrowsAsync<StoreUnavailableException>(async () =>
            await noUpgrades.OpenAsync(StoreOpenMode.ReadWrite, StoreUpgradePolicy.NoUpgrades, Ct));
        Assert.False(File.Exists(path));
    }

    [Fact]
    public async Task Vector_search_sees_writes_of_another_store_instance_on_the_same_file()
    {
        var path = _factory.PathOf("shared");
        await using var reader = new SqliteIndexStore(path);
        await using var writer = new SqliteIndexStore(path);
        await reader.OpenAsync(cancellationToken: Ct);
        await writer.OpenAsync(cancellationToken: Ct);
        float[] vector = [1, 0, 0, 0];

        await writer.UpsertDocumentsAsync([Document("a")], Ct);
        await EmbedAsync(writer, vector);
        var query = new VectorQuery("m", vector, 10, new SearchFilter(["c"]));
        Assert.Single(await reader.SearchVectorsAsync(query, Ct));

        await writer.UpsertDocumentsAsync([Document("b")], Ct);
        await EmbedAsync(writer, vector);
        Assert.Equal(2, (await reader.SearchVectorsAsync(query, Ct)).Count);
    }

    [Fact]
    public async Task Vector_indexes_unload_on_request_and_load_again()
    {
        await using var store = new SqliteIndexStore(_factory.PathOf("trim"));
        await store.OpenAsync(cancellationToken: Ct);
        float[] vector = [0, 1, 0, 0];
        await store.UpsertDocumentsAsync([Document("a")], Ct);
        await EmbedAsync(store, vector);
        var query = new VectorQuery("m", vector, 10, new SearchFilter(["c"]));
        Assert.Equal(1.0, Assert.Single(await store.SearchVectorsAsync(query, Ct)).Score, 1e-9);
        Assert.Equal(0, store.TrimVectorIndexes(VectorIndexTrimReason.Idle));
        Assert.Equal(1, store.TrimVectorIndexes(VectorIndexTrimReason.MemoryPressure));
        Assert.Equal(0, store.TrimVectorIndexes(VectorIndexTrimReason.MemoryPressure));
        Assert.Single(await store.SearchVectorsAsync(query, Ct));
    }

    [Fact]
    public async Task Keys_are_stored_as_exact_text()
    {
        var path = _factory.PathOf("exact");
        await using (var store = new SqliteIndexStore(path))
        {
            await store.OpenAsync(cancellationToken: Ct);
            await store.UpsertDocumentsAsync([.. KeyVectors.Valid.Values.Select(Document)], Ct);
        }
        SqliteConnection.ClearAllPools();
        await using var connection = new SqliteConnection($"Data Source={path};Mode=ReadOnly");
        await connection.OpenAsync(Ct);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT doc_key FROM documents ORDER BY id;";
        var keys = new List<string>();
        await using var dataReader = await command.ExecuteReaderAsync(Ct);
        while (await dataReader.ReadAsync(Ct))
        {
            keys.Add(dataReader.GetString(0));
        }
        Assert.Equal(KeyVectors.Valid.Values, keys);
    }

    public async ValueTask DisposeAsync() => await _factory.DisposeAsync();

    private async Task<string> CreateWithDocumentAsync(string name)
    {
        var path = _factory.PathOf(name);
        await using var store = new SqliteIndexStore(path);
        await store.OpenAsync(cancellationToken: Ct);
        await store.UpsertDocumentsAsync([Document("doc")], Ct);
        return path;
    }

    private async Task<string> CreateOutdatedAsync(string name)
    {
        var path = await CreateWithDocumentAsync(name);
        await WriteUserVersionAsync(path, SqliteIndexStore.SchemaVersion - 1);
        return path;
    }

    private static async Task EmbedAsync(IndexStoreBase store, float[] vector)
    {
        var pending = (await store.GetPendingEmbeddingsPageAsync("c", "m", null, 100, Ct)).Items;
        await store.StoreEmbeddingsAsync("c", "m", [.. pending.Select(p => new ChunkEmbedding(p.ChunkId, vector))], Ct);
    }

    private static async Task SetUserVersionAsync(string path, int version)
    {
        SqliteConnection.ClearAllPools();
        await WriteUserVersionAsync(path, version);
    }

    private static async Task WriteUserVersionAsync(string path, int version)
    {
        await using var connection = new SqliteConnection($"Data Source={path};Pooling=False");
        await connection.OpenAsync(Ct);
        await using var command = connection.CreateCommand();
        command.CommandText = $"PRAGMA user_version = {version};";
        await command.ExecuteNonQueryAsync(Ct);
    }

    private static async Task<long> GetUserVersionAsync(string path) => await ScalarAsync(path, "PRAGMA user_version;");

    private static async Task<long> CountDocumentsAsync(string path) => await ScalarAsync(path, "SELECT COUNT(*) FROM documents;");

    private static async Task<long> ScalarAsync(string path, string sql)
    {
        await using var connection = new SqliteConnection($"Data Source={path};Mode=ReadOnly;Pooling=False");
        await connection.OpenAsync(Ct);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt64(await command.ExecuteScalarAsync(Ct), System.Globalization.CultureInfo.InvariantCulture);
    }

    private static IndexDocument Document(string key) => new()
    {
        CollectionId = "c",
        SourceId = Source,
        Key = key,
        Kind = DocumentKind.Text,
        ContentHash = ContentHash.Compute(key),
        Chunks = [new DocumentChunk(0, "text of " + key)],
    };
}
