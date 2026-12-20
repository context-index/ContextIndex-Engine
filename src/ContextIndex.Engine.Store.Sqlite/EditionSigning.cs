// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Globalization;
using System.Security.Cryptography;

namespace ContextIndex.Engine.Store.Sqlite;

/// <summary>
/// Signs editions with a private key the engine never sees: it may lie in a vault, on a smart card or in a file of the host.
/// <see cref="EcdsaEditionSigner"/> signs with any <see cref="ECDsa"/> of .NET.
/// </summary>
public interface IEditionSigner
{
    /// <summary>The public half of the key. Its <see cref="EditionPublicKey.KeyId"/> is written into the edition.</summary>
    EditionPublicKey PublicKey { get; }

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
public sealed class EcdsaEditionSigner : IEditionSigner
{
    private readonly ECDsa _key;

    /// <param name="key">A private key on the curve P-256.</param>
    /// <exception cref="ArgumentException">The key has another curve.</exception>
    public EcdsaEditionSigner(ECDsa key)
    {
        ArgumentNullException.ThrowIfNull(key);
        _key = key;
        PublicKey = EditionPublicKey.FromSubjectPublicKeyInfo(key.ExportSubjectPublicKeyInfo());
    }

    /// <inheritdoc/>
    public EditionPublicKey PublicKey { get; }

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
public sealed class EditionPublicKey
{
    private const string CurveOid = "1.2.840.10045.3.1.7";
    private const string PemLabel = "PUBLIC KEY";

    private readonly byte[] _info;

    private EditionPublicKey(byte[] info)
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
    public static EditionPublicKey FromSubjectPublicKeyInfo(ReadOnlySpan<byte> info)
    {
        using var key = ECDsa.Create();
        try
        {
            key.ImportSubjectPublicKeyInfo(info, out var read);
            if (read == info.Length && key.ExportParameters(includePrivateParameters: false).Curve.Oid.Value == CurveOid)
            {
                // Exported again, so that every form of one key has one id.
                return new EditionPublicKey(key.ExportSubjectPublicKeyInfo());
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
    public static EditionPublicKey FromPem(ReadOnlySpan<char> pem)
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

/// <summary>Who signs an edition, for <see cref="SqliteIndexStore.SealSignedAsync"/>.</summary>
public sealed record EditionSigningOptions
{
    /// <param name="publisher">The name of the publisher, at most 200 characters on one line. It is signed, and everybody can read it.</param>
    /// <param name="signer">Makes the signature.</param>
    public EditionSigningOptions(string publisher, IEditionSigner signer)
    {
        ArgumentNullException.ThrowIfNull(signer);
        Publisher = PublisherName.Check(publisher);
        Signer = signer;
    }

    /// <summary>The name of the publisher as it stands in the edition.</summary>
    public string Publisher { get; }

    /// <summary>Makes the signature.</summary>
    public IEditionSigner Signer { get; }

    /// <summary>The clock for <see cref="EditionManifest.CreatedAt"/>.</summary>
    public TimeProvider TimeProvider { get; init; } = TimeProvider.System;
}

/// <summary>The rules for a publisher's name: a reader sees it next to the word "verified", so it must look like what it is.</summary>
internal static class PublisherName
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
