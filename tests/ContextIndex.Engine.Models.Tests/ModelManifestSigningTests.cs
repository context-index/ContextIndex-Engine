// Copyright (c) 2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Security.Cryptography;
using System.Text;

namespace ContextIndex.Engine.Models.Tests;

/// <summary>Signing and checking a model manifest: who vouches for its checksums, licence and facts, and since when.</summary>
public sealed class ModelManifestSigningTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ModelManifest Manifest(string id = "test-model") => new()
    {
        Id = id,
        EngineFormat = ModelFormats.GgufChat,
        Licence = new ModelLicence("Apache-2.0"),
        Repository = "owner/name",
        Revision = new string('a', 40),
        Files = [new ModelFile("model.gguf", new string('b', 64), 12_345)],
    };

    private static ECDsa Key() => ECDsa.Create(ECCurve.NamedCurves.nistP256);

    [Fact]
    public async Task A_manifest_signed_with_a_trusted_key_is_valid()
    {
        using var key = Key();
        var signer = new EcdsaModelSigner(key);
        var bytes = await ModelManifestSigner.SignAsync(Manifest(), new ModelSigningOptions("Acme", signer), Ct);

        var verification = ModelManifestVerifier.Verify(bytes, [new TrustedModelKey(signer.PublicKey, "Acme")], DateTimeOffset.UtcNow);

        Assert.Equal(ModelManifestStatus.Valid, verification.Status);
        Assert.True(verification.IsValid);
        Assert.Equal("Acme", verification.Publisher);
        Assert.Equal(Manifest().Id, verification.Manifest?.Id);
        Assert.Equal(Manifest().Files[0], verification.Manifest?.Files[0]);
    }

    [Fact]
    public async Task An_untrusted_key_is_unknown()
    {
        using var signerKey = Key();
        using var otherKey = Key();
        var bytes = await ModelManifestSigner.SignAsync(Manifest(), new ModelSigningOptions("Acme", new EcdsaModelSigner(signerKey)), Ct);

        var verification = ModelManifestVerifier.Verify(
            bytes, [new TrustedModelKey(new EcdsaModelSigner(otherKey).PublicKey, "Other")], DateTimeOffset.UtcNow);

        Assert.Equal(ModelManifestStatus.UnknownKey, verification.Status);
        Assert.Null(verification.Publisher);
        Assert.Equal(Manifest().Id, verification.Manifest?.Id);
    }

    [Fact]
    public async Task A_revoked_key_is_no_longer_trusted()
    {
        using var key = Key();
        var signer = new EcdsaModelSigner(key);
        var bytes = await ModelManifestSigner.SignAsync(Manifest(), new ModelSigningOptions("Acme", signer), Ct);

        var verification = ModelManifestVerifier.Verify(
            bytes, [new TrustedModelKey(signer.PublicKey, "Acme") { IsRevoked = true }], DateTimeOffset.UtcNow);

        Assert.Equal(ModelManifestStatus.KeyRevoked, verification.Status);
    }

    [Theory]
    [InlineData(1, 0)]
    [InlineData(0, -1)]
    public async Task A_key_outside_its_signing_period_is_expired(int fromDays, int untilDays)
    {
        var now = DateTimeOffset.UtcNow;
        using var key = Key();
        var signer = new EcdsaModelSigner(key);
        var bytes = await ModelManifestSigner.SignAsync(Manifest(), new ModelSigningOptions("Acme", signer), Ct);

        var trusted = new TrustedModelKey(signer.PublicKey, "Acme") { SignedFrom = now.AddDays(fromDays), SignedUntil = now.AddDays(untilDays) };
        var verification = ModelManifestVerifier.Verify(bytes, [trusted], now);

        Assert.Equal(ModelManifestStatus.Expired, verification.Status);
    }

    [Fact]
    public async Task The_publisher_of_the_key_that_actually_matches_is_returned_not_the_first_trusted_entry()
    {
        var now = DateTimeOffset.UtcNow;
        using var key = Key();
        var signer = new EcdsaModelSigner(key);
        var bytes = await ModelManifestSigner.SignAsync(Manifest(), new ModelSigningOptions("Acme", signer), Ct);

        // The same physical key is trusted under two entries: the first one's window does not cover this manifest's
        // CreatedAt, the second one's does. Only the second may ever vouch for it.
        var wrongWindow = new TrustedModelKey(signer.PublicKey, "WrongCorp") { SignedUntil = now.AddDays(-1) };
        var rightWindow = new TrustedModelKey(signer.PublicKey, "Acme");

        var verification = ModelManifestVerifier.Verify(bytes, [wrongWindow, rightWindow], now);

        Assert.Equal(ModelManifestStatus.Valid, verification.Status);
        Assert.Equal("Acme", verification.Publisher);
    }

    [Fact]
    public async Task A_manifest_signed_with_a_future_timestamp_is_rejected()
    {
        var now = DateTimeOffset.UtcNow;
        using var key = Key();
        var signer = new EcdsaModelSigner(key);
        var options = new ModelSigningOptions("Acme", signer) { TimeProvider = new FixedTime(now.AddDays(1)) };
        var bytes = await ModelManifestSigner.SignAsync(Manifest(), options, Ct);

        // An unrestricted trusted entry: under the old logic nothing stopped a forged future CreatedAt from passing.
        var verification = ModelManifestVerifier.Verify(bytes, [new TrustedModelKey(signer.PublicKey, "Acme")], now);

        Assert.NotEqual(ModelManifestStatus.Valid, verification.Status);
        Assert.False(verification.IsValid);
    }

    [Fact]
    public async Task A_changed_signature_byte_is_invalid()
    {
        using var key = Key();
        var signer = new EcdsaModelSigner(key);
        var bytes = await ModelManifestSigner.SignAsync(Manifest(), new ModelSigningOptions("Acme", signer), Ct);
        // Flip a bit inside the raw signature bytes themselves, then re-seal: this always lands in the signature
        // and always re-encodes to valid base64, whatever the manifest's serialized length happens to be. A fixed
        // negative offset from the end of the file was flaky: it sometimes flipped a base64 character whose
        // bit-flipped counterpart falls outside the base64 alphabet, which breaks JSON decoding of the signature
        // field itself and reports Unsigned instead of SignatureInvalid.
        var seal = ModelManifestSigningFormat.ReadSeal(bytes)!;
        var tamperedSignature = (byte[])seal.Signature.Clone();
        tamperedSignature[0] ^= 1;
        var tampered = ModelManifestSigningFormat.WriteSeal(seal with { Signature = tamperedSignature });

        var verification = ModelManifestVerifier.Verify(tampered, [new TrustedModelKey(signer.PublicKey, "Acme")], DateTimeOffset.UtcNow);

        Assert.Equal(ModelManifestStatus.SignatureInvalid, verification.Status);
    }

    [Fact]
    public async Task A_manifest_changed_after_signing_is_invalid()
    {
        using var key = Key();
        var signer = new EcdsaModelSigner(key);
        var bytes = await ModelManifestSigner.SignAsync(Manifest(), new ModelSigningOptions("Acme", signer), Ct);
        // Rewrite the inner manifest (still valid JSON) without touching the signature: a renamed id, re-sealed.
        var seal = ModelManifestSigningFormat.ReadSeal(bytes)!;
        var text = Encoding.UTF8.GetString(seal.Manifest).Replace("test-model", "renamed-model", StringComparison.Ordinal);
        var tampered = ModelManifestSigningFormat.WriteSeal(seal with { Manifest = Encoding.UTF8.GetBytes(text) });

        var verification = ModelManifestVerifier.Verify(tampered, [new TrustedModelKey(signer.PublicKey, "Acme")], DateTimeOffset.UtcNow);

        Assert.Equal(ModelManifestStatus.SignatureInvalid, verification.Status);
    }

    [Fact]
    public void Bytes_that_are_not_a_signed_file_are_unsigned()
    {
        var verification = ModelManifestVerifier.Verify("not a signed manifest"u8, [], DateTimeOffset.UtcNow);

        Assert.Equal(ModelManifestStatus.Unsigned, verification.Status);
        Assert.Null(verification.Manifest);
    }

    [Fact]
    public async Task A_damaged_manifest_inside_a_real_seal_has_changed_content()
    {
        using var key = Key();
        var signer = new EcdsaModelSigner(key);
        var bytes = await ModelManifestSigner.SignAsync(Manifest(), new ModelSigningOptions("Acme", signer), Ct);
        // The outer seal (manifest bytes, signature) still parses; the inner manifest no longer does.
        var seal = $$"""{"manifest":"{{Convert.ToBase64String("not json"u8)}}","signature":"{{Convert.ToBase64String(new byte[64])}}"}""";

        var verification = ModelManifestVerifier.Verify(Encoding.UTF8.GetBytes(seal), [new TrustedModelKey(signer.PublicKey, "Acme")], DateTimeOffset.UtcNow);

        Assert.Equal(ModelManifestStatus.ContentChanged, verification.Status);
    }

    [Fact]
    public void A_public_key_round_trips_through_pem()
    {
        using var key = Key();
        var original = new EcdsaModelSigner(key).PublicKey;

        var read = ModelPublicKey.FromPem(original.ToPem());

        Assert.Equal(original.KeyId, read.KeyId);
        Assert.Equal(original.ToPem(), read.ToPem());
    }

    [Fact]
    public void A_key_of_another_curve_is_refused()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP384);

        Assert.Throws<ArgumentException>(() => ModelPublicKey.FromSubjectPublicKeyInfo(key.ExportSubjectPublicKeyInfo()));
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void An_empty_publisher_name_is_refused(string name)
    {
        using var key = Key();
        Assert.Throws<ArgumentException>(() => new ModelSigningOptions(name, new EcdsaModelSigner(key)));
    }

    [Fact]
    public void A_publisher_name_with_a_direction_override_is_refused()
    {
        using var key = Key();
        Assert.Throws<ArgumentException>(() => new ModelSigningOptions("Acme\u202Ecmd.exe", new EcdsaModelSigner(key)));
    }

    /// <summary>A clock stuck at one moment, for signing with a chosen <see cref="SignedModelManifest.CreatedAt"/>.</summary>
    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
