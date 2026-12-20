// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Security.Cryptography;
using ContextIndex.Engine.Files;
using ContextIndex.Engine.Storage;
using ContextIndex.Engine.Testing;
using Microsoft.Data.Sqlite;

namespace ContextIndex.Engine.Store.Sqlite.Tests;

/// <summary>Signed editions: signing, the trust list, keys and the known file hash. Changed files: <see cref="EditionTamperTests"/>.</summary>
[RequiresNative("SQLite")]
public sealed class SignedEditionTests : IAsyncDisposable
{
    private readonly EditionFixture _fixture = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private TrustedEditionKey Trusted => _fixture.Trusted;

    // ---------------------------------------------------------------- what a valid edition says

    [Fact]
    public async Task A_signed_edition_is_valid_and_says_who_published_it()
    {
        var path = await _fixture.SignAsync("valid");
        var result = await EditionVerifier.VerifyAsync(path, [Trusted], cancellationToken: Ct);

        Assert.Equal((EditionStatus.Valid, true, null), (result.Status, result.IsValid, result.Detail));
        Assert.Equal(EditionFixture.Press, result.Publisher);
        Assert.True(result.IsContentRead);
        Assert.Null(result.FileHash);
        var manifest = result.Manifest!;
        Assert.Equal(
            (EditionFixture.Press, Trusted.Key.KeyId, EditionFixture.SignedAt), (manifest.Publisher, manifest.KeyId, manifest.CreatedAt));
        Assert.Equal(
            (1, "ecdsa-p256-sha256", SqliteIndexStore.SchemaVersion), (manifest.Format, manifest.Algorithm, manifest.SchemaVersion));
        Assert.Equal([new EditionCollection("c", 2, 2)], manifest.Collections);
        Assert.Equal(2, manifest.Vectors);
        Assert.Equal((64, 64), (manifest.ContentHash.Length, manifest.SchemaHash.Length));
        Assert.DoesNotContain('+', manifest.EngineVersion);
        Assert.Equal([path], Directory.GetFiles(Path.GetDirectoryName(path)!));
    }

    [Fact]
    public async Task A_signed_edition_opens_and_searches_like_an_unsigned_one()
    {
        var path = await _fixture.SignAsync("opens");
        await using var edition = new SqliteIndexStore(path);
        Assert.True((await edition.OpenAsync(StoreOpenMode.ReadOnly, cancellationToken: Ct)).IsSealed);
        Assert.Single(await edition.KeywordSearchAsync(new KeywordQuery("alpha", ["alpha"], new SearchFilter(["c"])), Ct));
    }

    [Fact]
    public async Task A_signed_edition_with_another_schema_is_refused_also_by_a_host_that_does_not_verify()
    {
        var path = await _fixture.SignAsync("changed schema");
        await EditionFixture.ExecuteAsync(path, "CREATE VIEW extra AS SELECT 1 AS a;");
        await using var edition = new SqliteIndexStore(path);
        var error = await Assert.ThrowsAsync<StoreFailureException>(
            async () => await edition.OpenAsync(StoreOpenMode.ReadOnly, cancellationToken: Ct));
        Assert.Equal(EngineMessageCodes.StoreDamaged, error.ErrorCode);
    }

    [Fact]
    public async Task The_publisher_shown_is_the_one_of_the_trust_list_not_the_name_in_the_file()
    {
        var path = await _fixture.SignAsync("claims another name", "Some Other University");
        var result = await EditionVerifier.VerifyAsync(path, [Trusted], cancellationToken: Ct);
        Assert.Equal((EditionStatus.Valid, EditionFixture.Press), (result.Status, result.Publisher));
        Assert.Equal("Some Other University", result.Manifest!.Publisher);

        var unknown = await EditionVerifier.VerifyAsync(path, [], cancellationToken: Ct);
        Assert.Equal((EditionStatus.UnknownKey, null), (unknown.Status, unknown.Publisher));
        Assert.Equal("Some Other University", unknown.Manifest!.Publisher);
    }

    [Fact]
    public async Task The_same_rows_in_other_pages_are_still_the_signed_content()
    {
        var path = await _fixture.SignAsync("layout");
        var before = new FileInfo(path).Length;
        await EditionFixture.ExecuteAsync(path, "PRAGMA page_size = 1024; VACUUM;");
        Assert.NotEqual(before, new FileInfo(path).Length);
        Assert.Equal(EditionStatus.Valid, (await EditionVerifier.VerifyAsync(path, [Trusted], cancellationToken: Ct)).Status);
    }

    [Fact]
    public async Task A_rebuilt_collection_is_listed_under_the_id_the_host_knows()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_fixture.Folder, "book")).FullName;
        await File.WriteAllTextAsync(Path.Combine(folder, "chapter.txt"), "A chapter about rivers.", Ct);
        await using var store = new SqliteIndexStore(_fixture.PathOf("built"));
        var built = await IndexBuilder.Create("book")
            .AddSource(FileSource.Create(EditionFixture.Source, folder, ScanPolicy.Documents))
            .UseStore(store)
            .BuildAsync(cancellationToken: Ct);
        Assert.True(built.IsSwapped);
        var path = _fixture.EditionPath("built");
        await store.SealSignedAsync(path, _fixture.Signing(), Ct);
        var result = await EditionVerifier.VerifyAsync(path, [Trusted], cancellationToken: Ct);
        Assert.Equal(EditionStatus.Valid, result.Status);
        Assert.Equal([new EditionCollection("book", 1, 1)], result.Manifest!.Collections);
    }

    // ---------------------------------------------------------------- other files

    [Fact]
    public async Task An_edition_without_a_signature_is_unsigned()
    {
        await using var store = await _fixture.CreateStoreAsync("source");
        var path = _fixture.EditionPath("unsigned");
        await store.SealAsync(path, Ct);
        var result = await EditionVerifier.VerifyAsync(path, [Trusted], cancellationToken: Ct);
        Assert.Equal((EditionStatus.Unsigned, null, null), (result.Status, result.Manifest, result.Publisher));
        // A status that was never set is not "valid".
        Assert.Equal(EditionStatus.Unsigned, default);
    }

    [Fact]
    public async Task Sealing_a_signed_edition_again_does_not_keep_the_old_signature()
    {
        var path = await _fixture.SignAsync("first");
        await using var edition = new SqliteIndexStore(path);
        await edition.OpenAsync(StoreOpenMode.ReadOnly, cancellationToken: Ct);
        var again = _fixture.EditionPath("again");
        await edition.SealAsync(again, Ct);
        Assert.Equal(EditionStatus.Unsigned, (await EditionVerifier.VerifyAsync(again, [Trusted], cancellationToken: Ct)).Status);

        using var other = EditionFixture.NewKey();
        var signer = new EcdsaEditionSigner(other);
        var byAnother = _fixture.EditionPath("by another");
        await edition.SealSignedAsync(byAnother, _fixture.Signing(signer), Ct);
        var result = await EditionVerifier.VerifyAsync(
            byAnother, [Trusted, new TrustedEditionKey(signer.PublicKey, "Another Press")], cancellationToken: Ct);
        Assert.Equal((EditionStatus.Valid, "Another Press"), (result.Status, result.Publisher));
    }

    [Fact]
    public async Task A_file_that_is_no_edition_or_is_missing_fails()
    {
        await using (await _fixture.CreateStoreAsync("working"))
        {
        }
        SqliteConnection.ClearAllPools();
        var garbage = _fixture.EditionPath("garbage");
        await File.WriteAllTextAsync(garbage, "no database", Ct);
        foreach (var path in new[] { _fixture.PathOf("working"), garbage })
        {
            var error = await Assert.ThrowsAsync<StoreUnavailableException>(
                () => EditionVerifier.VerifyAsync(path, [Trusted], cancellationToken: Ct));
            Assert.Equal(EngineMessageCodes.StoreNotSealed, error.ErrorCode);
        }
        var missing = await Assert.ThrowsAsync<StoreFailureException>(
            () => EditionVerifier.VerifyAsync(_fixture.EditionPath("missing"), [Trusted], cancellationToken: Ct));
        Assert.Equal(EngineMessageCodes.StoreAccessFailed, missing.ErrorCode);
    }

    // ---------------------------------------------------------------- trust list

    [Fact]
    public async Task After_a_key_rotation_old_and_new_editions_are_valid_and_late_ones_of_the_old_key_are_expired()
    {
        using var next = EditionFixture.NewKey();
        var rotation = EditionFixture.SignedAt.AddDays(10);
        TrustedEditionKey[] trusted =
        [
            Trusted with { SignedUntil = rotation },
            new(new EcdsaEditionSigner(next).PublicKey, EditionFixture.Press) { SignedFrom = rotation },
        ];
        await using var store = await _fixture.CreateStoreAsync("source");

        async Task<EditionStatus> StatusAsync(string name, ECDsa key, DateTimeOffset signedAt)
        {
            var path = _fixture.EditionPath(name);
            await store.SealSignedAsync(path, _fixture.Signing(new EcdsaEditionSigner(key), signedAt), Ct);
            return (await EditionVerifier.VerifyAsync(path, trusted, cancellationToken: Ct)).Status;
        }

        Assert.Equal(EditionStatus.Valid, await StatusAsync("old key", _fixture.Key, EditionFixture.SignedAt));
        Assert.Equal(EditionStatus.Valid, await StatusAsync("new key", next, rotation));
        Assert.Equal(EditionStatus.Expired, await StatusAsync("old key too late", _fixture.Key, rotation.AddSeconds(1)));
        Assert.Equal(EditionStatus.Expired, await StatusAsync("new key too early", next, EditionFixture.SignedAt));
    }

    [Fact]
    public async Task A_revoked_key_is_refused_also_when_the_list_names_it_twice()
    {
        var path = await _fixture.SignAsync("revoked");
        var revoked = Trusted with { IsRevoked = true };
        foreach (var trusted in new TrustedEditionKey[][] { [revoked], [Trusted, revoked], [revoked, Trusted] })
        {
            var result = await EditionVerifier.VerifyAsync(path, trusted, cancellationToken: Ct);
            Assert.Equal((EditionStatus.KeyRevoked, false), (result.Status, result.IsContentRead));
        }
    }

    [Fact]
    public async Task A_wrong_or_empty_trust_list_gives_an_unknown_key()
    {
        using var other = EditionFixture.NewKey();
        var path = await _fixture.SignAsync("unknown");
        TrustedEditionKey[][] lists = [[], [new TrustedEditionKey(new EcdsaEditionSigner(other).PublicKey, EditionFixture.Press)]];
        foreach (var trusted in lists)
        {
            Assert.Equal(EditionStatus.UnknownKey, (await EditionVerifier.VerifyAsync(path, trusted, cancellationToken: Ct)).Status);
        }
        await Assert.ThrowsAsync<ArgumentNullException>(() => EditionVerifier.VerifyAsync(path, null!, cancellationToken: Ct));
    }

    // ---------------------------------------------------------------- known file hash

    [Fact]
    public async Task A_known_file_hash_replaces_reading_the_content_but_not_the_check_of_the_key()
    {
        var path = await _fixture.SignAsync("known");
        var first = await EditionVerifier.VerifyAsync(path, [Trusted], new EditionVerifyOptions { ComputeFileHash = true }, Ct);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(await File.ReadAllBytesAsync(path, Ct))), first.FileHash);
        var known = new EditionVerifyOptions { KnownFileHash = first.FileHash };

        var second = await EditionVerifier.VerifyAsync(path, [Trusted], known, Ct);
        Assert.Equal((EditionStatus.Valid, false, first.FileHash), (second.Status, second.IsContentRead, second.FileHash));
        var revoked = await EditionVerifier.VerifyAsync(path, [Trusted with { IsRevoked = true }], known, Ct);
        Assert.Equal((EditionStatus.KeyRevoked, null), (revoked.Status, revoked.FileHash));

        await EditionFixture.ExecuteAsync(path, "UPDATE chunks SET text = 'gamma' WHERE id = 1;");
        var changed = await EditionVerifier.VerifyAsync(path, [Trusted], known, Ct);
        Assert.Equal((EditionStatus.ContentChanged, true, null), (changed.Status, changed.IsContentRead, changed.FileHash));
        Assert.Throws<ArgumentException>(() => new EditionVerifyOptions { KnownFileHash = "short" });
    }

    // ---------------------------------------------------------------- signing

    [Fact]
    public async Task A_failing_or_wrong_signer_leaves_no_file()
    {
        await using var store = await _fixture.CreateStoreAsync("source");
        var path = _fixture.EditionPath("no file");
        using var other = EditionFixture.NewKey();
        using var cancelled = new CancellationTokenSource();

        async Task<InvalidOperationException> FailAsync(Func<byte[], byte[]> sign) =>
            await Assert.ThrowsAsync<InvalidOperationException>(
                async () => await store.SealSignedAsync(path, _fixture.Signing(new FakeSigner(Trusted.Key, sign)), Ct));

        var failed = await FailAsync(_ => throw new IOException("card removed"));
        Assert.IsType<IOException>(failed.InnerException);
        Assert.DoesNotContain("card removed", failed.Message);
        await FailAsync(data => other.SignData(data, HashAlgorithmName.SHA256));
        await FailAsync(_ => []);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await store.SealSignedAsync(
            path,
            _fixture.Signing(new FakeSigner(Trusted.Key, _ =>
            {
                cancelled.Cancel();
                throw new OperationCanceledException(cancelled.Token);
            })),
            cancelled.Token));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(path)!));

        await File.WriteAllTextAsync(path, "mine", Ct);
        var exists = await Assert.ThrowsAsync<StoreUnavailableException>(
            async () => await store.SealSignedAsync(path, _fixture.Signing(), Ct));
        Assert.Equal(EngineMessageCodes.EditionExists, exists.ErrorCode);
        Assert.Equal("mine", await File.ReadAllTextAsync(path, Ct));
    }

    [Fact]
    public async Task An_index_with_tables_of_the_host_cannot_be_signed()
    {
        await using var store = await _fixture.CreateStoreAsync("source");
        await EditionFixture.ExecuteAsync(store.DatabasePath, "CREATE TABLE host_table(x);");
        var path = _fixture.EditionPath("host table");
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await store.SealSignedAsync(path, _fixture.Signing(), Ct));
        Assert.False(File.Exists(path));
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("two\nlines")]
    [InlineData("turned \u202Earound")]
    public void A_publisher_name_that_could_mislead_is_refused(string name)
    {
        Assert.ThrowsAny<ArgumentException>(() => new EditionSigningOptions(name, new EcdsaEditionSigner(_fixture.Key)));
        Assert.ThrowsAny<ArgumentException>(() => new TrustedEditionKey(Trusted.Key, name));
    }

    [Fact]
    public async Task A_publisher_name_in_another_script_stays_unchanged()
    {
        const string name = "جامعة المثال";
        var path = await _fixture.SignAsync("arabic", name);
        Assert.Equal(name, (await EditionVerifier.VerifyAsync(path, [Trusted], cancellationToken: Ct)).Manifest!.Publisher);
    }

    // ---------------------------------------------------------------- keys

    [Fact]
    public void A_public_key_has_one_id_in_every_form()
    {
        var key = Trusted.Key;
        var exported = _fixture.Key.ExportSubjectPublicKeyInfo();
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(exported)), key.KeyId);
        Assert.Equal(key.KeyId, EditionPublicKey.FromPem(key.ToPem()).KeyId);
        Assert.Equal(key.KeyId, EditionPublicKey.FromPem("A comment\n" + _fixture.Key.ExportSubjectPublicKeyInfoPem()).KeyId);
        Assert.Equal(key.KeyId, EditionPublicKey.FromSubjectPublicKeyInfo(exported).KeyId);
        Assert.Equal(key.KeyId, key.ToString());
    }

    [Fact]
    public void Private_keys_other_curves_and_garbage_are_refused_without_showing_them()
    {
        using var p384 = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        using var rsa = RSA.Create(2048);
        var secret = _fixture.Key.ExportPkcs8PrivateKeyPem();
        foreach (var pem in new[]
        {
            secret, secret + "\n" + _fixture.Key.ExportSubjectPublicKeyInfoPem(), p384.ExportSubjectPublicKeyInfoPem(),
            rsa.ExportSubjectPublicKeyInfoPem(), "", "garbage", "-----BEGIN PUBLIC KEY-----\nAAAA\n-----END PUBLIC KEY-----",
        })
        {
            var error = Assert.Throws<ArgumentException>(() => EditionPublicKey.FromPem(pem));
            Assert.DoesNotContain(secret.Split('\n')[1].Trim(), error.ToString());
        }
        Assert.Throws<ArgumentException>(() => new EcdsaEditionSigner(p384));
    }

    [Fact]
    public void Nothing_that_is_printed_shows_the_private_key()
    {
        var signer = new EcdsaEditionSigner(_fixture.Key);
        var secret = _fixture.Key.ExportParameters(includePrivateParameters: true).D!;
        foreach (var text in new[] { signer.ToString(), _fixture.Signing().ToString(), Trusted.ToString() })
        {
            Assert.DoesNotContain(Convert.ToHexString(secret), text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(Convert.ToBase64String(secret)[..20], text, StringComparison.Ordinal);
        }
        Assert.Equal($"ECDSA P-256 signer {signer.PublicKey.KeyId}", signer.ToString());
    }

    // ---------------------------------------------------------------- beside others

    [Fact]
    public async Task Many_checks_run_beside_open_stores()
    {
        var path = await _fixture.SignAsync("concurrent");
        await using var edition = new SqliteIndexStore(path);
        await edition.OpenAsync(StoreOpenMode.ReadOnly, cancellationToken: Ct);
        await Task.WhenAll(Enumerable.Range(0, 8).Select(async _ =>
        {
            for (var i = 0; i < 5; i++)
            {
                Assert.True((await EditionVerifier.VerifyAsync(path, [Trusted], cancellationToken: Ct)).IsValid);
                await using var another = new SqliteIndexStore(path);
                await another.OpenAsync(StoreOpenMode.ReadOnly, cancellationToken: Ct);
                Assert.Equal("value", await another.GetMetaAsync("host", Ct));
                Assert.Equal("value", await edition.GetMetaAsync("host", Ct));
            }
        }));
    }

    [Fact]
    public async Task A_cancelled_check_leaves_the_file_free()
    {
        var path = await _fixture.SignAsync("cancelled");
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => EditionVerifier.VerifyAsync(path, [Trusted], cancellationToken: cancelled.Token));
        File.Delete(path);
        Assert.False(File.Exists(path));
    }

    public ValueTask DisposeAsync() => _fixture.DisposeAsync();

    private sealed class FakeSigner(EditionPublicKey key, Func<byte[], byte[]> sign) : IEditionSigner
    {
        public EditionPublicKey PublicKey => key;

        public ValueTask<ReadOnlyMemory<byte>> SignAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken) =>
            ValueTask.FromResult<ReadOnlyMemory<byte>>(sign(data.ToArray()));
    }
}
