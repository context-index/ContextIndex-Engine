// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Events;
using ContextIndex.Engine.Storage;
using ContextIndex.Engine.Testing;
using Microsoft.Data.Sqlite;

namespace ContextIndex.Engine.Store.Sqlite.Tests;

/// <summary>The SQLite store's open results become engine events: WasReset → IndexReset, another format → RebuildRequired.</summary>
[RequiresNative("SQLite")]
public sealed class SqliteEngineEventTests : IAsyncDisposable
{
    private static readonly Guid Source = Guid.Parse("a1b2c3d4-e5f6-4a7b-8c9d-0e1f2a3b4c01");
    private readonly SqliteStoreFactory _factory = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_file_of_an_older_schema_is_reset_and_raises_IndexReset_once()
    {
        var path = _factory.PathOf("older");
        await using (var store = new SqliteIndexStore(path))
        {
            await EngineStoreOpener.OpenAsync(store, cancellationToken: Ct);
            await store.UpsertDocumentsAsync([Document("a")], Ct);
        }
        await EditionFixture.ExecuteAsync(path, SqliteStoreFactory.MakeUnconvertible);

        var events = new RecordingEventSink();
        await using (var store = new SqliteIndexStore(path))
        {
            var result = await EngineStoreOpener.OpenAsync(store, events: events, cancellationToken: Ct);
            Assert.True(result.Info.WasReset);
            Assert.False(result.RebuildRequired);
            Assert.Null(await store.FindDocumentAsync("c", Source, "a", Ct));
            Assert.Equal(EngineFormat.Current, await store.GetFormatFingerprintAsync(Ct));
        }
        await using (var store = new SqliteIndexStore(path))
        {
            await EngineStoreOpener.OpenAsync(store, events: events, cancellationToken: Ct);
        }
        Assert.Equal(SqliteIndexStore.SchemaVersion, Assert.IsType<IndexReset>(Assert.Single(events.Events)).SchemaVersion);
    }

    [Fact]
    public async Task A_file_of_another_engine_format_raises_RebuildRequired_in_both_modes_and_is_not_changed()
    {
        var path = _factory.PathOf("format");
        await using (var store = new SqliteIndexStore(path))
        {
            await EngineStoreOpener.OpenAsync(store, new EngineStoreOpenOptions { EngineFormat = "format-0" }, cancellationToken: Ct);
            await store.UpsertDocumentsAsync([Document("a")], Ct);
        }
        foreach (var mode in new[] { StoreOpenMode.ReadOnly, StoreOpenMode.ReadWrite })
        {
            var events = new RecordingEventSink();
            await using var store = new SqliteIndexStore(path);
            var result = await EngineStoreOpener.OpenAsync(store, new EngineStoreOpenOptions { Mode = mode }, events, Ct);
            Assert.True(result.RebuildRequired);
            Assert.Equal(
                new RebuildRequired(EngineFormat.Current, HasStoredFormat: true) { InstanceId = result.Info.InstanceId },
                Assert.Single(events.Events));
            Assert.Equal("format-0", await store.GetFormatFingerprintAsync(Ct));
            Assert.NotNull(await store.FindDocumentAsync("c", Source, "a", Ct));
        }
    }

    public ValueTask DisposeAsync() => _factory.DisposeAsync();

    private static async Task SetUserVersionAsync(string path, int version)
    {
        await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        await connection.OpenAsync(Ct);
        await using var command = connection.CreateCommand();
        command.CommandText = $"PRAGMA user_version = {version};";
        await command.ExecuteNonQueryAsync(Ct);
    }

    private static IndexDocument Document(string key) => new()
    {
        CollectionId = "c",
        SourceId = Source,
        Key = key,
        Kind = DocumentKind.Text,
        ContentHash = ContentHash.Compute(key),
        Chunks = [new DocumentChunk(0, key)],
    };
}
