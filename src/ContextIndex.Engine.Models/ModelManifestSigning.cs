// Copyright (c) 2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;

namespace ContextIndex.Engine.Models;

/// <summary>
/// Signs a model manifest with a private key the engine never sees: it may lie in a vault, on a smart card or in a file of the host.
/// <see cref="EcdsaModelSigner"/> signs with any <see cref="ECDsa"/> of .NET. Checksums (<see cref="ModelFile.Sha256"/>) already prove a
/// downloaded file matches its manifest; a signature proves the manifest itself — its checksums, its licence, its facts — came from a
/// publisher the host trusts, and was not rewritten by whoever serves it.
/// </summary>
public interface IModelSigner
{
    /// <summary>The public half of the key. Its <see cref="ModelPublicKey.KeyId"/> is written into the signed manifest.</summary>
    ModelPublicKey PublicKey { get; }

    /// <summary>
    /// Signs <paramref name="data"/> with ECDSA P-256 over its SHA-256 hash. The result is the 64 bytes r and s one after the other
    /// (IEEE P1363, also called JWS ES256), not the DER form. A service that signs a hash gets the SHA-256 of <paramref name="data"/>.
    /// </summary>
    ValueTask<ReadOnlyMemory<byte>> SignAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken);
}

/// <summary>
/// Signs with an <see cref="ECDsa"/> key of the curve P-256, which may belong to a file, a certificate, a key store of the operating
/// system or a smart card. The key belongs to the caller, who disposes it. One signer makes one signature at a time.
/// </summary>
public sealed class EcdsaModelSigner : IModelSigner
{
    private readonly ECDsa _key;

    /// <param name="key">A private key on the curve P-256.</param>
    /// <exception cref="ArgumentException">The key has another curve.</exception>
    public EcdsaModelSigner(ECDsa key)
    {
        ArgumentNullException.ThrowIfNull(key);
        _key = key;
        PublicKey = ModelPublicKey.FromSubjectPublicKeyInfo(key.ExportSubjectPublicKeyInfo());
    }

    /// <inheritdoc/>
    public ModelPublicKey PublicKey { get; }

    /// <inheritdoc/>
    public ValueTask<ReadOnlyMemory<byte>> SignAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult<ReadOnlyMemory<byte>>(
            _key.SignData(data.Span, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
    }

    /// <summary>The id of the public key; nothing of the private key.</summary>
    public override string ToString() => "ECDSA P-256 signer " + PublicKey.KeyId;
}

/// <summary>The public key of a publisher: ECDSA on the curve P-256. It is no secret.</summary>
public sealed class ModelPublicKey
{
    private const string CurveOid = "1.2.840.10045.3.1.7";
    private const string PemLabel = "PUBLIC KEY";

    private readonly byte[] _info;

    private ModelPublicKey(byte[] info)
    {
        _info = info;
        KeyId = Convert.ToHexStringLower(SHA256.HashData(info));
    }

    /// <summary>
    /// The SHA-256 of the key (its DER SubjectPublicKeyInfo) as 64 lower-case hexadecimal digits. It follows from the key, so two keys
    /// never share an id. Publishers announce it and readers compare it.
    /// </summary>
    public string KeyId { get; }

    /// <summary>Reads the DER form (SubjectPublicKeyInfo), for example of a certificate.</summary>
    /// <exception cref="ArgumentException">It is no public key on the curve P-256.</exception>
    public static ModelPublicKey FromSubjectPublicKeyInfo(ReadOnlySpan<byte> info)
    {
        using var key = ECDsa.Create();
        try
        {
            key.ImportSubjectPublicKeyInfo(info, out var read);
            if (read == info.Length && key.ExportParameters(includePrivateParameters: false).Curve.Oid.Value == CurveOid)
            {
                // Exported again, so that every form of one key has one id.
                return new ModelPublicKey(key.ExportSubjectPublicKeyInfo());
            }
        }
        catch (CryptographicException)
        {
            // Reported below, without the data.
        }
        throw new ArgumentException("The data is not a public key of the curve P-256.", nameof(info));
    }

    /// <summary>Reads the text form, <c>-----BEGIN PUBLIC KEY-----</c>. Text with a private key is refused.</summary>
    /// <exception cref="ArgumentException">It is no public key on the curve P-256. The message does not repeat the text.</exception>
    public static ModelPublicKey FromPem(ReadOnlySpan<char> pem)
    {
        if (PemEncoding.TryFind(pem, out var fields) && pem[fields.Label].SequenceEqual(PemLabel))
        {
            var info = new byte[fields.DecodedDataLength];
            if (Convert.TryFromBase64Chars(pem[fields.Base64Data], info, out var length))
            {
                return FromSubjectPublicKeyInfo(info.AsSpan(0, length));
            }
        }
        throw new ArgumentException("The text has no PEM block PUBLIC KEY at its beginning.", nameof(pem));
    }

    /// <summary>The text form, <c>-----BEGIN PUBLIC KEY-----</c>.</summary>
    public string ToPem() => PemEncoding.WriteString(PemLabel, _info);

    /// <summary>The <see cref="KeyId"/>.</summary>
    public override string ToString() => KeyId;

    internal bool Verify(ReadOnlySpan<byte> data, ReadOnlySpan<byte> signature)
    {
        // A key object per call: ECDsa objects are not made for several threads.
        using var key = ECDsa.Create();
        key.ImportSubjectPublicKeyInfo(_info, out _);
        return key.VerifyData(data, signature, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
    }
}

/// <summary>A key the host trusts for signed model manifests, and whose it is. The list comes from the host, never from a manifest.</summary>
public sealed record TrustedModelKey
{
    /// <param name="key">The public key, obtained from the publisher in a way the host trusts.</param>
    /// <param name="publisher">The name to show for manifests signed with it.</param>
    public TrustedModelKey(ModelPublicKey key, string publisher)
    {
        ArgumentNullException.ThrowIfNull(key);
        Key = key;
        Publisher = ModelPublisherName.Check(publisher);
    }

    /// <summary>The public key.</summary>
    public ModelPublicKey Key { get; }

    /// <summary>The name to show for manifests signed with the key.</summary>
    public string Publisher { get; }

    /// <summary>
    /// The private key is lost or stolen: no manifest signed with it counts any more, whatever its date says, because a thief writes
    /// any date. One revoked entry is enough when the list names a key twice.
    /// </summary>
    public bool IsRevoked { get; init; }

    /// <summary>The first moment the publisher signs with this key; null: no limit.</summary>
    public DateTimeOffset? SignedFrom { get; init; }

    /// <summary>
    /// The last moment the publisher signs with this key, for a key that was replaced; null: no limit. Older manifests stay valid.
    /// </summary>
    public DateTimeOffset? SignedUntil { get; init; }
}

/// <summary>Who signs a manifest, for <see cref="ModelManifestSigner.SignAsync"/>.</summary>
public sealed record ModelSigningOptions
{
    /// <param name="publisher">The name of the publisher, at most 200 characters on one line. It is signed, and everybody can read it.</param>
    /// <param name="signer">Makes the signature.</param>
    public ModelSigningOptions(string publisher, IModelSigner signer)
    {
        ArgumentNullException.ThrowIfNull(signer);
        Publisher = ModelPublisherName.Check(publisher);
        Signer = signer;
    }

    /// <summary>The name of the publisher as it stands in the signed manifest.</summary>
    public string Publisher { get; }

    /// <summary>Makes the signature.</summary>
    public IModelSigner Signer { get; }

    /// <summary>The clock for <see cref="SignedModelManifest.CreatedAt"/>.</summary>
    public TimeProvider TimeProvider { get; init; } = TimeProvider.System;
}

/// <summary>The rules for a publisher's name: a reader sees it next to the word "verified", so it must look like what it is.</summary>
internal static class ModelPublisherName
{
    private const int MaxLength = 200;

    public static string Check(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return IsAllowed(name)
            ? name
            : throw new ArgumentException($"A publisher name has at most {MaxLength} characters, no control characters and no line breaks.", nameof(name));
    }

    public static bool IsAllowed(string name) =>
        !string.IsNullOrWhiteSpace(name) && name.Length <= MaxLength && !name.Any(IsMisleading);

    // Arabic and Persian names need joiners (category Cf), so only the characters that change the direction are refused.
    private static bool IsMisleading(char c) =>
        c is >= '\u202A' and <= '\u202E' or >= '\u2066' and <= '\u2069'
        || char.GetUnicodeCategory(c) is UnicodeCategory.Control or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator;
}

/// <summary>
/// What the publisher signed about a model manifest. Only a manifest whose status is <see cref="ModelManifestStatus.Valid"/>
/// (<see cref="ModelManifestVerification"/>) proves these values; read from an unsigned or untrusted file they are claims only.
/// </summary>
public sealed record SignedModelManifest
{
    /// <summary>The version of this structure and of how it is signed.</summary>
    public required int Format { get; init; }

    /// <summary>How the manifest is signed: <c>ecdsa-p256-sha256</c>.</summary>
    public required string Algorithm { get; init; }

    /// <summary>The <see cref="ModelPublicKey.KeyId"/> of the key.</summary>
    public required string KeyId { get; init; }

    /// <summary>
    /// The name the signer gave. Show <see cref="ModelManifestVerification.Publisher"/> instead: the holder of a trusted key can write
    /// any name here.
    /// </summary>
    public required string Publisher { get; init; }

    /// <summary>When the manifest was signed (UTC), by the clock of the signer.</summary>
    public required DateTimeOffset CreatedAt { get; init; }

    /// <summary>The manifest that is vouched for.</summary>
    public required ModelManifest Manifest { get; init; }
}

/// <summary>What <see cref="ModelManifestVerifier"/> found. Only <see cref="Valid"/> proves anything.</summary>
public enum ModelManifestStatus
{
    /// <summary>The file carries no signature.</summary>
    Unsigned,

    /// <summary>Signed with a trusted key, and the manifest is what was signed.</summary>
    Valid,

    /// <summary>The manifest is not what was signed: the bytes were changed, or the file is damaged.</summary>
    ContentChanged,

    /// <summary>The signature does not belong to the manifest and the named key.</summary>
    SignatureInvalid,

    /// <summary>The key is not in the trust list of the host.</summary>
    UnknownKey,

    /// <summary>The host marked the key as revoked.</summary>
    KeyRevoked,

    /// <summary>The manifest was signed outside the period in which the host accepts the key.</summary>
    Expired,

    /// <summary>The file has another structure format than this engine reads, so it cannot be checked.</summary>
    FormatMismatch,
}

/// <summary>The result of a check (<see cref="ModelManifestVerifier.Verify"/>).</summary>
public sealed record ModelManifestVerification
{
    /// <summary>What was found.</summary>
    public required ModelManifestStatus Status { get; init; }

    /// <summary>Whether the file comes from <see cref="Publisher"/> and is unchanged.</summary>
    public bool IsValid => Status == ModelManifestStatus.Valid;

    /// <summary>The publisher of the key, from the trust list of the host. Null unless the key is trusted and its signature fits.</summary>
    public string? Publisher { get; init; }

    /// <summary>The manifest the file names. Not proven unless <see cref="IsValid"/>.</summary>
    public ModelManifest? Manifest { get; init; }
}

/// <summary>The bytes of a signed manifest: what was signed, and the signature over it, next to each other as they were written.</summary>
internal sealed record ModelManifestSeal
{
    /// <summary>The exact UTF-8 JSON bytes of a <see cref="SignedModelManifest"/>, as <see cref="ModelManifestSigningFormat.Write"/> wrote them.</summary>
    public required byte[] Manifest { get; init; }

    /// <summary>The signature of <see cref="ModelManifestSigningFormat.SignedBytes"/> over <see cref="Manifest"/>.</summary>
    public required byte[] Signature { get; init; }
}

/// <summary>
/// Signs a <see cref="ModelManifest"/>: makes the bytes of a signed file from it, with a new <see cref="ModelPublicKey"/>, and never
/// stores a private key.
/// </summary>
public static class ModelManifestSigner
{
    /// <summary>Signs <paramref name="manifest"/> and returns the bytes of the signed file.</summary>
    /// <exception cref="InvalidOperationException">The signer failed or its signature does not fit its own public key.</exception>
    public static async Task<byte[]> SignAsync(ModelManifest manifest, ModelSigningOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(options);
        var signed = new SignedModelManifest
        {
            Format = ModelManifestSigningFormat.Format,
            Algorithm = ModelManifestSigningFormat.Algorithm,
            KeyId = options.Signer.PublicKey.KeyId,
            Publisher = options.Publisher,
            CreatedAt = options.TimeProvider.GetUtcNow(),
            Manifest = manifest,
        };
        var manifestBytes = ModelManifestSigningFormat.Write(signed);
        var signature = (await options.Signer.SignAsync(ModelManifestSigningFormat.SignedBytes(manifestBytes), cancellationToken)).ToArray();
        if (!options.Signer.PublicKey.Verify(ModelManifestSigningFormat.SignedBytes(manifestBytes), signature))
        {
            throw new InvalidOperationException("The signature does not fit the signer's own public key.");
        }
        return ModelManifestSigningFormat.WriteSeal(new ModelManifestSeal { Manifest = manifestBytes, Signature = signature });
    }
}

/// <summary>Checks a signed manifest against a trust list the host keeps itself.</summary>
public static class ModelManifestVerifier
{
    /// <summary>
    /// The leeway for clock differences between whoever signed the manifest and whoever checks it: a manifest whose
    /// <see cref="SignedModelManifest.CreatedAt"/> lies further in the future than this, relative to <c>now</c>, cannot be genuine.
    /// </summary>
    private static readonly TimeSpan ClockSkew = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Checks the bytes of a signed file (<see cref="ModelManifestSigner.SignAsync"/>) against <paramref name="trustedKeys"/>.
    /// </summary>
    /// <param name="signedBytes">The bytes of the signed file.</param>
    /// <param name="trustedKeys">The keys the host accepts, never read from the file itself.</param>
    /// <param name="now">
    /// The real moment of the check. A manifest timestamped later than this (beyond a small clock-skew allowance) is never valid,
    /// whatever window its key was trusted for; nor is a key whose <see cref="TrustedModelKey.SignedFrom"/> still lies ahead of it.
    /// </param>
    public static ModelManifestVerification Verify(ReadOnlySpan<byte> signedBytes, IReadOnlyList<TrustedModelKey> trustedKeys, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(trustedKeys);
        if (ModelManifestSigningFormat.ReadSeal(signedBytes) is not { } seal)
        {
            return new ModelManifestVerification { Status = ModelManifestStatus.Unsigned };
        }
        if (ModelManifestSigningFormat.Read(seal.Manifest) is not { } signed)
        {
            return new ModelManifestVerification { Status = ModelManifestStatus.ContentChanged };
        }
        if (signed.Format != ModelManifestSigningFormat.Format || signed.Algorithm != ModelManifestSigningFormat.Algorithm)
        {
            return new ModelManifestVerification { Status = ModelManifestStatus.FormatMismatch, Manifest = signed.Manifest };
        }
        var trusted = trustedKeys.Where(entry => entry.Key.KeyId == signed.KeyId).ToList();
        if (trusted.Count == 0)
        {
            return new ModelManifestVerification { Status = ModelManifestStatus.UnknownKey, Manifest = signed.Manifest };
        }
        // Every entry here shares the same key (by KeyId), so any one of them verifies the signature.
        if (!trusted[0].Key.Verify(ModelManifestSigningFormat.SignedBytes(seal.Manifest), seal.Signature))
        {
            return new ModelManifestVerification { Status = ModelManifestStatus.SignatureInvalid, Manifest = signed.Manifest };
        }
        if (trusted.Any(entry => entry.IsRevoked))
        {
            return new ModelManifestVerification { Status = ModelManifestStatus.KeyRevoked, Manifest = signed.Manifest };
        }
        if (signed.CreatedAt > now + ClockSkew)
        {
            // A forged future CreatedAt must not be usable to slip inside a key's signing window.
            return new ModelManifestVerification { Status = ModelManifestStatus.Expired, Manifest = signed.Manifest };
        }
        // The entry whose own window actually covers this manifest, not merely the first entry for this key: several entries can
        // name the same key (a renamed publisher, a transferred key, overlapping windows), each with its own publisher to show.
        var key = trusted.FirstOrDefault(entry =>
            (entry.SignedFrom is not { } from || (signed.CreatedAt >= from && from <= now))
            && (entry.SignedUntil is null || signed.CreatedAt <= entry.SignedUntil));
        if (key is null)
        {
            return new ModelManifestVerification { Status = ModelManifestStatus.Expired, Manifest = signed.Manifest };
        }
        return new ModelManifestVerification { Status = ModelManifestStatus.Valid, Publisher = key.Publisher, Manifest = signed.Manifest };
    }
}

/// <summary>The wire format of a signed manifest: the seal (manifest bytes and signature) and, inside it, the manifest itself.</summary>
internal static class ModelManifestSigningFormat
{
    public const int Format = 1;
    public const string Algorithm = "ecdsa-p256-sha256";

    /// <summary>The longest signed file that is read.</summary>
    public const int MaxBytes = 4 * 1024 * 1024;

    /// <summary>
    /// Says what the signature is for. A key that also signs something else (a sealed edition, of another format) can then never be
    /// made to sign a model manifest by accident, nor the other way round.
    /// </summary>
    private static ReadOnlySpan<byte> Purpose => "ContextIndex.Engine signed model manifest, format 1\0"u8;

    public static byte[] Write(SignedModelManifest manifest) => JsonSerializer.SerializeToUtf8Bytes(manifest, ModelJson.Default.SignedModelManifest);

    /// <summary>The manifest, or null when the bytes are not one.</summary>
    public static SignedModelManifest? Read(ReadOnlySpan<byte> manifest)
    {
        if (manifest.Length > MaxBytes)
        {
            return null;
        }
        try
        {
            return JsonSerializer.Deserialize(manifest, ModelJson.Default.SignedModelManifest);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The bytes that are signed: the purpose, then the manifest.</summary>
    public static byte[] SignedBytes(ReadOnlySpan<byte> manifest) => [.. Purpose, .. manifest];

    public static byte[] WriteSeal(ModelManifestSeal seal) => JsonSerializer.SerializeToUtf8Bytes(seal, ModelJson.Default.ModelManifestSeal);

    public static ModelManifestSeal? ReadSeal(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length > MaxBytes)
        {
            return null;
        }
        try
        {
            return JsonSerializer.Deserialize(bytes, ModelJson.Default.ModelManifestSeal);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
