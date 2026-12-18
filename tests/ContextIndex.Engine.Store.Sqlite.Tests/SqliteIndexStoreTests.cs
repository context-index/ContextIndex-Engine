// Copyright (c) 2026 Husam Ebish. All rights reserved. Licence terms to be added before the repository becomes public.

using ContextIndex.Engine.Storage;
using ContextIndex.Engine.Testing;
using ContextIndex.Engine.Vectors;
using Microsoft.Data.Sqlite;

namespace ContextIndex.Engine.Store.Sqlite.Tests;

/// <summary>Reference-store completeness (design 3.3, 6) and the SQLite-specific open rules.</summary>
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

    private static async Task EmbedAsync(IndexStoreBase store, float[] vector)
    {
        var pending = (await store.GetPendingEmbeddingsPageAsync("c", "m", null, 100, Ct)).Items;
        await store.StoreEmbeddingsAsync("c", "m", [.. pending.Select(p => new ChunkEmbedding(p.ChunkId, vector))], Ct);
    }

    private static async Task SetUserVersionAsync(string path, int version)
    {
        SqliteConnection.ClearAllPools();
        await using var connection = new SqliteConnection($"Data Source={path}");
        await connection.OpenAsync(Ct);
        await using var command = connection.CreateCommand();
        command.CommandText = $"PRAGMA user_version = {version};";
        await command.ExecuteNonQueryAsync(Ct);
        SqliteConnection.ClearPool(connection);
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
