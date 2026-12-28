// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Facts;
using ContextIndex.Engine.Storage;
using Npgsql;

namespace ContextIndex.Engine.Store.PostgreSql.Tests;

/// <summary>A role that can only read an index, set up with the statements of <c>docs/PACKAGES.md</c>.</summary>
public sealed class PostgreSqlReadOnlyRoleTests : IAsyncDisposable
{
    private static readonly Guid Source = Guid.Parse("9a1d3c52-6f0b-4a8e-9d2b-3f5c7e1a0b44");

    private readonly PostgreSqlStoreFactory _factory = new();
    private readonly PostgreSqlReader _reader = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_role_with_select_only_opens_and_searches_an_index_and_cannot_write_it()
    {
        await using var owner = (PostgreSqlIndexStore)_factory.Create("readonly");
        await owner.OpenAsync(cancellationToken: Ct);
        await owner.SetFormatFingerprintAsync(Events.EngineFormat.Current, Ct);
        await owner.UpsertDocumentsAsync([Document("a", "the river flows north")], Ct);
        var pending = (await owner.GetPendingEmbeddingsPageAsync("c", "m", null, 10, Ct)).Items;
        await owner.StoreEmbeddingsAsync("c", "m", [new ChunkEmbedding(pending[0].ChunkId, new float[] { 1, 0, 0 })], Ct);
        await using var source = await _reader.CreateAsync(owner.Schema);
        // After the grants: the tables of the facts are new, so the default privileges have to cover them.
        await owner.UpsertDocumentsAsync(
            [Document("b", "a bridge over the river") with { FactSets = [new FactSet("reader", "1", [new DocumentFact("thing", "bridge")])] }],
            Ct);

        // ReadWrite with NoUpgrades and ReadOnly: neither open writes anything.
        foreach (var mode in new[] { StoreOpenMode.ReadWrite, StoreOpenMode.ReadOnly })
        {
            await using var store = new PostgreSqlIndexStore(source, owner.Schema) { ApproximateVectorSearchThreshold = 0 };
            var info = await store.OpenAsync(mode, StoreUpgradePolicy.NoUpgrades, Ct);
            Assert.Equal(Events.EngineFormat.Current, info.FormatFingerprint);
            await using var snapshot = await store.BeginReadSnapshotAsync("c", Ct);
            foreach (var reader in new[] { store, snapshot.Reader })
            {
                Assert.Equal(2, (await reader.ListDocumentsAsync(new DocumentListQuery("c"), Ct)).Items.Count);
                Assert.Equal(2, (await reader.KeywordSearchAsync(new KeywordQuery("river", ["river"], new SearchFilter(["c"])), Ct)).Count);
                Assert.Single(await reader.SearchVectorsAsync(new VectorQuery("m", new float[] { 1, 0, 0 }, 10, new SearchFilter(["c"])), Ct));
                Assert.Single((await reader.FindFactsAsync(new FactQuery(new SearchFilter(["c"])), Ct)).Items);
                Assert.Equal(2, (await reader.GetStatisticsAsync("c", Ct)).Documents);
                await reader.GetGraphAsync("c", Ct);
                Assert.Equal(["c"], await reader.ListCollectionsAsync(Ct));
            }
        }

        await using var writer = new PostgreSqlIndexStore(source, owner.Schema);
        await writer.OpenAsync(StoreOpenMode.ReadWrite, StoreUpgradePolicy.NoUpgrades, Ct);
        Func<Task>[] writes =
        [
            async () => await writer.UpsertDocumentsAsync([Document("c", "new")], Ct),
            async () => await writer.SetMetaAsync("host", "x", Ct),
            async () => await writer.SetFormatFingerprintAsync("x", Ct),
            async () => await writer.DeleteCollectionAsync("c", Ct),
        ];
        foreach (var write in writes)
        {
            var failure = await Assert.ThrowsAsync<StoreFailureException>(write);
            Assert.Equal(EngineMessageCodes.StoreAccessFailed, failure.ErrorCode);
        }

        // The grants alone refuse, also when a session switches its read-only default off.
        await using var connection = await source.OpenConnectionAsync(Ct);
        await using (var off = new NpgsqlCommand("SET default_transaction_read_only = off", connection))
        {
            await off.ExecuteNonQueryAsync(Ct);
        }
        foreach (var sql in new[]
        {
            "INSERT INTO {0}.meta_2(key, value) VALUES ('k', 'v')",
            "UPDATE {0}.documents_2 SET title = 'x'",
            "DELETE FROM {0}.facts_2",
            "TRUNCATE {0}.chunks_2",
            "SELECT nextval('{0}.chunk_ids')",
            "CREATE TABLE {0}.other(id integer)",
            "DROP TABLE {0}.meta_2",
        })
        {
            await using var command = new NpgsqlCommand(string.Format(sql, owner.Schema), connection);
            var refused = await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteNonQueryAsync(Ct));
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, refused.SqlState);
        }
        Assert.Equal(2, (await owner.GetStatisticsAsync("c", Ct)).Documents);
    }

    [Fact]
    public async Task A_read_only_engine_searches_with_the_role()
    {
        await using var owner = (PostgreSqlIndexStore)_factory.Create("engine");
        await owner.OpenAsync(cancellationToken: Ct);
        await owner.SetFormatFingerprintAsync(Events.EngineFormat.Current, Ct);
        await owner.UpsertDocumentsAsync([Document("a", "the river flows north")], Ct);
        await using var source = await _reader.CreateAsync(owner.Schema);

        await using var engine = await EngineBuilder.Create()
            .UseStore(new PostgreSqlIndexStore(source, owner.Schema), StoreOpenMode.ReadOnly)
            .OpenAsync(Ct);
        var result = await engine.SearchAsync(new SearchQuery("river", ["c"], SearchMode.Keyword), Ct);

        Assert.Single(result.Hits);
    }

    public async ValueTask DisposeAsync()
    {
        await _factory.DisposeAsync();
        await _reader.DisposeAsync();
    }

    private static IndexDocument Document(string key, string text) => new()
    {
        CollectionId = "c", SourceId = Source, Key = key, Kind = DocumentKind.Text, ContentHash = ContentHash.Compute(text),
        Chunks = [new DocumentChunk(0, text)],
    };
}
