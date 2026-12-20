// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ContextIndex.Engine.Store.Sqlite;

/// <summary>A collection in a signed edition.</summary>
/// <param name="Id">The id the host searches with. A version that a rebuild left in the index has its stored id.</param>
/// <param name="Documents">Number of documents.</param>
/// <param name="Passages">Number of passages (chunks).</param>
public sealed record EditionCollection(string Id, long Documents, long Passages);

/// <summary>
/// What the publisher signed. Only an edition with the status <see cref="EditionStatus.Valid"/> proves these values; with any other
/// status they are claims of the file.
/// </summary>
public sealed record EditionManifest
{
    /// <summary>The version of the manifest and of the content hash.</summary>
    public required int Format { get; init; }

    /// <summary>How the edition is signed: <c>ecdsa-p256-sha256</c>.</summary>
    public required string Algorithm { get; init; }

    /// <summary>The <see cref="EditionPublicKey.KeyId"/> of the key.</summary>
    public required string KeyId { get; init; }

    /// <summary>
    /// The name the signer gave. Show <see cref="EditionVerification.Publisher"/> instead: the holder of a trusted key can write any
    /// name here.
    /// </summary>
    public required string Publisher { get; init; }

    /// <summary>When the edition was signed (UTC), by the clock of the signer.</summary>
    public required DateTimeOffset CreatedAt { get; init; }

    /// <summary>The version of the engine that made the edition.</summary>
    public required string EngineVersion { get; init; }

    /// <summary>The <see cref="SqliteIndexStore.SchemaVersion"/> of the index.</summary>
    public required int SchemaVersion { get; init; }

    /// <summary>The collections with documents, ordered by id.</summary>
    public required IReadOnlyList<EditionCollection> Collections { get; init; }

    /// <summary>Number of vectors.</summary>
    public required long Vectors { get; init; }

    /// <summary>SHA-256 of the definitions of all tables and indexes, in hexadecimal digits.</summary>
    public required string SchemaHash { get; init; }

    /// <summary>SHA-256 of all rows in the order of their keys, in hexadecimal digits. It does not depend on their place in the file.</summary>
    public required string ContentHash { get; init; }
}

/// <summary>
/// The bytes of a manifest. They are stored as they were signed and checked before they are read, so no second writer has to produce
/// the same bytes again.
/// </summary>
internal static class EditionManifestFormat
{
    public const int Format = 1;
    public const string Algorithm = "ecdsa-p256-sha256";

    /// <summary>The longest manifest that is read. One with ten thousand collections is below 2 MiB.</summary>
    public const int MaxBytes = 4 * 1024 * 1024;

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        MaxDepth = 4,
        // Names stay readable in the file. It is never put into HTML as it is.
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>
    /// Says what the signature is for. A key that also signs something else can then never be made to sign an edition by accident, nor
    /// the other way round.
    /// </summary>
    private static ReadOnlySpan<byte> Purpose => "ContextIndex.Engine signed edition, manifest format 1\0"u8;

    public static byte[] Write(EditionManifest manifest) => JsonSerializer.SerializeToUtf8Bytes(manifest, Json);

    /// <summary>The manifest, or null when the bytes are none.</summary>
    public static EditionManifest? Read(ReadOnlySpan<byte> manifest)
    {
        try
        {
            return JsonSerializer.Deserialize<EditionManifest>(manifest, Json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The bytes that are signed: the purpose, then the manifest.</summary>
    public static byte[] SignedBytes(ReadOnlySpan<byte> manifest) => [.. Purpose, .. manifest];
}
