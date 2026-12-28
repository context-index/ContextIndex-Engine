// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Storage;
using ContextIndex.Engine.Testing;
using Microsoft.Data.Sqlite;

namespace ContextIndex.Engine.Store.Sqlite.Tests;

/// <summary>An older edition with a valid signature, offered after a newer one.</summary>
[RequiresNative("SQLite")]
public sealed class EditionRollbackTests : IAsyncDisposable
{
    private readonly EditionFixture _fixture = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static DateTimeOffset Old => EditionFixture.SignedAt;

    private static DateTimeOffset New => EditionFixture.SignedAt.AddDays(1);

    [Fact]
    public async Task An_older_signed_edition_is_refused_after_a_newer_one_also_after_a_restart()
    {
        var old = await SignAsync("old", Old);
        var current = await SignAsync("new", New);
        Assert.True(old.IsValid);
        var records = _fixture.PathOf("records");
        await using (var store = await OpenRecordsAsync(records))
        {
            var history = new EditionHistory(store);
            Assert.Equal(new EditionDecision(EditionAcceptance.First, null), await history.AcceptAsync("book", old, cancellationToken: Ct));
            Assert.Equal(new EditionDecision(EditionAcceptance.Newer, Old), await history.AcceptAsync("book", current, cancellationToken: Ct));
        }
        SqliteConnection.ClearAllPools();
        await using var reopened = await OpenRecordsAsync(records);
        var again = new EditionHistory(reopened);

        var refused = await again.AcceptAsync("book", old, cancellationToken: Ct);

        Assert.Equal((EditionAcceptance.Older, false, New), (refused.Acceptance, refused.IsAccepted, refused.Newest));
        Assert.Equal(EditionAcceptance.Same, (await again.AcceptAsync("book", current, cancellationToken: Ct)).Acceptance);
        // Another identity has a history of its own.
        Assert.Equal(EditionAcceptance.First, (await again.CheckAsync("another book", old, Ct)).Acceptance);
    }

    [Fact]
    public async Task A_downgrade_that_an_administrator_allows_becomes_the_record()
    {
        var old = await SignAsync("old", Old);
        var current = await SignAsync("new", New);
        await using var store = await OpenRecordsAsync(_fixture.PathOf("records"));
        var history = new EditionHistory(store);
        await history.AcceptAsync("book", current, cancellationToken: Ct);

        var allowed = await history.AcceptAsync("book", old, allowDowngrade: true, Ct);

        Assert.Equal((EditionAcceptance.Downgrade, true), (allowed.Acceptance, allowed.IsAccepted));
        Assert.Equal(EditionAcceptance.Same, (await history.AcceptAsync("book", old, cancellationToken: Ct)).Acceptance);
    }

    [Fact]
    public async Task Only_a_valid_edition_counts_and_a_damaged_record_refuses()
    {
        var path = await SignFileAsync("forged", New);
        await EditionFixture.ExecuteAsync(path, "UPDATE chunks SET text = 'forged' WHERE id = 1;");
        var forged = await EditionVerifier.VerifyAsync(path, [_fixture.Trusted], cancellationToken: Ct);
        var old = await SignAsync("old", Old);
        await using var store = await OpenRecordsAsync(_fixture.PathOf("records"));
        var history = new EditionHistory(store);

        await Assert.ThrowsAsync<ArgumentException>(async () => await history.AcceptAsync("book", forged, cancellationToken: Ct));
        await history.AcceptAsync("book", old, cancellationToken: Ct);
        var key = await ReadKeyAsync(_fixture.PathOf("records"));
        await store.SetMetaAsync(key, "not a date", Ct);

        var error = await Assert.ThrowsAsync<StoreFailureException>(async () => await history.AcceptAsync("book", old, cancellationToken: Ct));
        Assert.Equal(EngineMessageCodes.StoreDamaged, error.ErrorCode);
        Assert.Equal(EditionAcceptance.First, (await history.AcceptAsync("book", old, allowDowngrade: true, Ct)).Acceptance);
    }

    [Fact]
    public async Task The_date_that_orders_editions_is_signed()
    {
        var path = await SignFileAsync("redated", Old);
        await using (var connection = await EditionFixture.OpenAsync(path))
        {
            var manifest = System.Text.Encoding.UTF8.GetString(Convert.FromHexString(
                (await EditionFixture.ReadAsync(connection, "SELECT manifest FROM edition_manifest;"))[0][0]));
            var redated = manifest.Replace("2026-12-20", "2027-12-20", StringComparison.Ordinal);
            Assert.NotEqual(manifest, redated);
            await using var command = connection.CreateCommand();
            command.CommandText = "UPDATE edition_manifest SET manifest = @manifest;";
            command.Parameters.AddWithValue("@manifest", System.Text.Encoding.UTF8.GetBytes(redated));
            await command.ExecuteNonQueryAsync(Ct);
        }

        var result = await EditionVerifier.VerifyAsync(path, [_fixture.Trusted], cancellationToken: Ct);

        Assert.Equal(EditionStatus.SignatureInvalid, result.Status);
    }

    public ValueTask DisposeAsync() => _fixture.DisposeAsync();

    private async Task<string> SignFileAsync(string name, DateTimeOffset at)
    {
        await using var store = await _fixture.CreateStoreAsync("source of " + name);
        var path = _fixture.EditionPath(name);
        await store.SealSignedAsync(path, _fixture.Signing(at: at), Ct);
        return path;
    }

    private async Task<EditionVerification> SignAsync(string name, DateTimeOffset at) =>
        await EditionVerifier.VerifyAsync(await SignFileAsync(name, at), [_fixture.Trusted], cancellationToken: Ct);

    private static async Task<SqliteIndexStore> OpenRecordsAsync(string path)
    {
        var store = new SqliteIndexStore(path);
        await store.OpenAsync(cancellationToken: Ct);
        return store;
    }

    private static async Task<string> ReadKeyAsync(string path)
    {
        await using var connection = await EditionFixture.OpenAsync(path);
        return (await EditionFixture.ReadAsync(connection, "SELECT key FROM meta WHERE key LIKE 'engine.edition.%';"))[0][0];
    }
}
