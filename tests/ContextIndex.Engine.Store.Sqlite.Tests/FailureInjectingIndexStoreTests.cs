// Copyright (c) 2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Storage;
using ContextIndex.Engine.Testing;
using Microsoft.Data.Sqlite;

namespace ContextIndex.Engine.Store.Sqlite.Tests;

/// <summary>
/// The public seam an application's own tests use to simulate a full disk against a real, open <see cref="SqliteIndexStore"/>,
/// without filling a real disk: <see cref="FailureInjectingIndexStore"/> (<c>ContextIndex.Engine.Testing</c>) around it, and the
/// inner store's own failure translation turns the injected driver exception into the same <see cref="StoreFailureException"/> a real
/// full disk would cause.
/// </summary>
[RequiresNative("SQLite")]
public sealed class FailureInjectingIndexStoreTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_full_disk_is_simulated_for_one_write_against_a_real_store()
    {
        var path = Path.Combine(Path.GetTempPath(), "contextindex-engine-tests", Guid.NewGuid().ToString("N") + ".db");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await using var real = new SqliteIndexStore(path);
        await using var store = new FailureInjectingIndexStore(real);
        await store.OpenAsync(StoreOpenMode.ReadWrite, StoreUpgradePolicy.AllowUpgrades, Ct);

        store.FailNextWriteWith(new SqliteException("disk full", SQLitePCL.raw.SQLITE_FULL));
        var document = new IndexDocument
        {
            CollectionId = "books",
            SourceId = Guid.NewGuid(),
            Key = "a",
            Kind = DocumentKind.Text,
            ContentHash = ContentHash.Compute("text"),
            Chunks = [new DocumentChunk(0, "text")],
        };
        var failure = await Assert.ThrowsAsync<StoreFailureException>(async () => await store.UpsertDocumentsAsync([document], Ct));
        Assert.Equal(EngineMessageCodes.StoreFull, failure.ErrorCode);

        // One call only: the next write is not affected, and reaches the real store.
        var result = await store.UpsertDocumentsAsync([document], Ct);
        Assert.Empty(result.Rejected);
        Assert.NotNull(await store.FindDocumentAsync("books", document.SourceId, "a", Ct));
    }
}
