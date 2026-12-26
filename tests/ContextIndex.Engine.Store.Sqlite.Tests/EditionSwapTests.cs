// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Storage;
using ContextIndex.Engine.Testing;
using Microsoft.Data.Sqlite;

namespace ContextIndex.Engine.Store.Sqlite.Tests;

/// <summary>A file that is exchanged between a check and the open, or in the middle of one.</summary>
[RequiresNative("SQLite")]
public sealed class EditionSwapTests : IAsyncDisposable
{
    private readonly EditionFixture _fixture = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private TrustedEditionKey Trusted => _fixture.Trusted;

    [Fact]
    public async Task A_verified_edition_serves_what_was_checked_although_the_path_is_exchanged_before_the_open()
    {
        var path = await _fixture.SignAsync("swap", text: "alpha");
        var other = await _fixture.SignAsync("intruder", text: "intruder");

        using var verified = await EditionVerifier.VerifyAndHoldAsync(path, [Trusted], cancellationToken: Ct);
        Assert.Equal(EditionStatus.Valid, verified.Verification.Status);
        var swapped = TrySwap(other, path);
        // Windows refuses the exchange while the edition is held; elsewhere the path has another file now.
        Assert.Equal(!OperatingSystem.IsWindows(), swapped);

        await using var store = new SqliteIndexStore(verified);
        var info = await store.OpenAsync(StoreOpenMode.ReadOnly, cancellationToken: Ct);
        Assert.True(info.IsSealed);
        Assert.Equal((1, 0), (await HitsAsync(store, "alpha"), await HitsAsync(store, "intruder")));
    }

    [Fact]
    public async Task A_file_exchanged_in_the_middle_of_the_check_is_neither_checked_nor_served()
    {
        var path = await _fixture.SignAsync("middle", text: "alpha");
        var other = await _fixture.SignAsync("middle intruder", text: "intruder");
        await EditionFixture.ExecuteAsync(other, "UPDATE chunks SET text = 'forged' WHERE id = 1;");
        var swapped = false;
        var options = new EditionVerifyOptions
        {
            AfterFileOpened = () =>
            {
                swapped = TrySwap(other, path);
                return Task.CompletedTask;
            },
        };

        using var verified = await EditionVerifier.VerifyAndHoldAsync(path, [Trusted], options, Ct);

        Assert.Equal(!OperatingSystem.IsWindows(), swapped);
        Assert.Equal(EditionStatus.Valid, verified.Verification.Status);
        await using var store = new SqliteIndexStore(verified);
        await store.OpenAsync(StoreOpenMode.ReadOnly, cancellationToken: Ct);
        Assert.Equal((1, 0), (await HitsAsync(store, "alpha"), await HitsAsync(store, "intruder")));
    }

    [Fact]
    public async Task The_held_file_is_free_again_when_the_edition_and_its_stores_are_disposed()
    {
        var path = await _fixture.SignAsync("released");
        var store = default(SqliteIndexStore);
        using (var verified = await EditionVerifier.VerifyAndHoldAsync(path, [Trusted], cancellationToken: Ct))
        {
            store = new SqliteIndexStore(verified);
        }
        // The store keeps the bytes after the edition object is gone, also in a read snapshot.
        await store.OpenAsync(StoreOpenMode.ReadOnly, cancellationToken: Ct);
        await using (var snapshot = await store.BeginReadSnapshotAsync("c", Ct))
        {
            Assert.Equal(1, await HitsAsync(snapshot.Reader, "alpha"));
        }
        await Assert.ThrowsAsync<StoreUnavailableException>(async () =>
        {
            await using var writer = new SqliteIndexStore(path);
            await writer.OpenAsync(cancellationToken: Ct);
        });
        await store.DisposeAsync();
        SqliteConnection.ClearAllPools();
        File.Delete(path);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public async Task An_edition_that_is_not_valid_is_not_held_and_gives_no_store()
    {
        var path = await _fixture.SignAsync("changed");
        await EditionFixture.ExecuteAsync(path, "UPDATE chunks SET text = 'forged' WHERE id = 1;");

        using var verified = await EditionVerifier.VerifyAndHoldAsync(path, [Trusted], cancellationToken: Ct);

        Assert.Equal(EditionStatus.ContentChanged, verified.Verification.Status);
        Assert.Throws<InvalidOperationException>(() => new SqliteIndexStore(verified));
        File.Delete(path);
    }

    [Fact]
    public async Task A_disposed_verified_edition_gives_no_new_store()
    {
        var path = await _fixture.SignAsync("disposed");
        var verified = await EditionVerifier.VerifyAndHoldAsync(path, [Trusted], cancellationToken: Ct);
        verified.Dispose();
        verified.Dispose();
        Assert.Throws<ObjectDisposedException>(() => new SqliteIndexStore(verified));
    }

    [Fact]
    public async Task An_edition_put_in_place_of_a_live_index_between_the_seal_check_and_the_open_is_not_written()
    {
        var edition = await _fixture.SignAsync("put in place");
        var before = await File.ReadAllBytesAsync(edition, Ct);
        var live = _fixture.PathOf("live");
        await using (var created = await _fixture.CreateStoreAsync("live"))
        {
        }
        SqliteConnection.ClearAllPools();
        await using var store = new SqliteIndexStore(live)
        {
            AfterSealCheck = () =>
            {
                File.Copy(edition, live, overwrite: true);
                return Task.CompletedTask;
            },
        };

        var error = await Assert.ThrowsAsync<StoreUnavailableException>(async () => await store.OpenAsync(cancellationToken: Ct));

        Assert.Equal(EngineMessageCodes.StoreSealed, error.ErrorCode);
        await store.DisposeAsync();
        SqliteConnection.ClearAllPools();
        Assert.Equal(before, await File.ReadAllBytesAsync(live, Ct));
    }

    [Fact]
    public async Task A_live_index_put_in_place_of_an_edition_between_the_seal_check_and_the_open_is_refused()
    {
        var path = await _fixture.SignAsync("replaced");
        await using (var created = await _fixture.CreateStoreAsync("unsealed"))
        {
        }
        SqliteConnection.ClearAllPools();
        await using var store = new SqliteIndexStore(path)
        {
            AfterSealCheck = () =>
            {
                File.Copy(_fixture.PathOf("unsealed"), path, overwrite: true);
                return Task.CompletedTask;
            },
        };

        var error = await Assert.ThrowsAsync<StoreUnavailableException>(
            async () => await store.OpenAsync(StoreOpenMode.ReadOnly, cancellationToken: Ct));

        Assert.Equal(EngineMessageCodes.StoreNotSealed, error.ErrorCode);
    }

    public ValueTask DisposeAsync() => _fixture.DisposeAsync();

    private static bool TrySwap(string from, string to)
    {
        try
        {
            File.Move(from, to, overwrite: true);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static async Task<int> HitsAsync(IndexStoreBase store, string word) =>
        (await store.KeywordSearchAsync(new KeywordQuery(word, [word], new SearchFilter(["c"])), Ct)).Count;
}
