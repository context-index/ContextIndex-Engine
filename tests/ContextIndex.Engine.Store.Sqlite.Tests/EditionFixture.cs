// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Security.Cryptography;
using ContextIndex.Engine.Storage;
using ContextIndex.Engine.Events;
using ContextIndex.Engine.Testing;
using Microsoft.Data.Sqlite;

namespace ContextIndex.Engine.Store.Sqlite.Tests;

/// <summary>A small index, a key that exists only in memory for one test, and signed editions made with both.</summary>
internal sealed class EditionFixture : IAsyncDisposable
{
    public const string Press = "Example University Press";
    public static readonly Guid Source = Guid.Parse("5b0c8f0e-77a1-4d52-9d3e-1c0a9b8f7e01");
    public static readonly DateTimeOffset SignedAt = new(2026, 12, 20, 10, 0, 0, TimeSpan.Zero);
    private readonly SqliteStoreFactory _factory = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ECDsa Key { get; } = NewKey();

    public TrustedEditionKey Trusted => new(new EcdsaEditionSigner(Key).PublicKey, Press);

    public string Folder => _factory.Directory;

    public static ECDsa NewKey() => ECDsa.Create(ECCurve.NamedCurves.nistP256);

    public string PathOf(string storage) => _factory.PathOf(storage);

    /// <summary>A path in a folder of its own, so that a test sees every file beside the edition.</summary>
    public string EditionPath(string name)
    {
        var folder = Path.Combine(Folder, "editions", name);
        Directory.CreateDirectory(folder);
        return Path.Combine(folder, name + ".db");
    }

    public EditionSigningOptions Signing(IEditionSigner? signer = null, DateTimeOffset? at = null, string publisher = Press) =>
        new(publisher, signer ?? new EcdsaEditionSigner(Key)) { TimeProvider = new VirtualTimeProvider(at ?? SignedAt) };

    public async Task<string> SignAsync(string name, string publisher = Press, string text = "alpha")
    {
        await using var store = await CreateStoreAsync("source of " + name, text);
        var path = EditionPath(name);
        await store.SealSignedAsync(path, Signing(publisher: publisher), Ct);
        return path;
    }

    public async Task<SqliteIndexStore> CreateStoreAsync(string name, string text = "alpha")
    {
        var store = new SqliteIndexStore(PathOf(name));
        await EngineStoreOpener.OpenAsync(store, cancellationToken: Ct);
        await store.UpsertDocumentsAsync([Document("a", text), Document("ملف", "النص beta")], Ct);
        var pending = (await store.GetPendingEmbeddingsPageAsync("c", "m", null, 100, Ct)).Items;
        await store.StoreEmbeddingsAsync(
            "c", "m", [.. pending.Select((p, i) => new ChunkEmbedding(p.ChunkId, new float[] { 1, i, 0, 0 }))], Ct);
        await store.SetMetaAsync("host", "value", Ct);
        return store;
    }

    public static IndexDocument Document(string key, string text) => new()
    {
        CollectionId = "c",
        SourceId = Source,
        Key = key,
        Kind = DocumentKind.Text,
        ContentHash = ContentHash.Compute(text),
        Title = "title of " + key,
        Chunks = [new DocumentChunk(0, text)],
    };

    /// <summary>A plain SQLite connection, as anybody can open the file.</summary>
    public static async Task<SqliteConnection> OpenAsync(string path)
    {
        var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        await connection.OpenAsync(Ct);
        return connection;
    }

    public static async Task ExecuteAsync(string path, string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = await OpenAsync(path);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }
        await command.ExecuteNonQueryAsync(Ct);
    }

    public static async Task<List<string[]>> ReadAsync(SqliteConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var rows = new List<string[]>();
        while (await reader.ReadAsync(Ct))
        {
            rows.Add([.. Enumerable.Range(0, reader.FieldCount).Select(i =>
                reader.GetValue(i) is byte[] blob ? Convert.ToHexString(blob) : reader.GetValue(i).ToString()!)]);
        }
        return rows;
    }

    public async ValueTask DisposeAsync()
    {
        Key.Dispose();
        await _factory.DisposeAsync();
    }
}
