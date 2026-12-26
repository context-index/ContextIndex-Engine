// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using ContextIndex.Engine.Embeddings;

namespace ContextIndex.Engine.Store.Sqlite;

/// <summary>A collection in a signed edition.</summary>
/// <param name="Id">The id the host searches with. A version that a rebuild left in the index has its stored id.</param>
/// <param name="Documents">Number of documents.</param>
/// <param name="Passages">Number of passages (chunks).</param>
public sealed record EditionCollection(string Id, long Documents, long Passages);

/// <summary>An embedding model whose vectors are in a signed edition.</summary>
/// <param name="Id">
/// The name the vectors are stored under. When the engine embedded them, it is the <see cref="VectorSpace.Id"/>, which names the model, its
/// revision, the vector length, the pooling and the input format.
/// </param>
/// <param name="Dimensions">The length of the vectors.</param>
/// <param name="Vectors">Number of vectors of this model.</param>
/// <param name="Collections">The collections with vectors of this model, ordered by id, with the ids of <see cref="EditionManifest.Collections"/>.</param>
public sealed record EditionEmbeddingModel(string Id, int Dimensions, long Vectors, IReadOnlyList<string> Collections)
{
    /// <summary>
    /// <see cref="Id"/> read as the identity of a model, for its <see cref="VectorSpace.ModelId"/> and <see cref="VectorSpace.Revision"/>.
    /// Null: the application stored the vectors under a name of its own.
    /// </summary>
    [JsonIgnore]
    public VectorSpace? Space => VectorSpace.TryParse(Id, out var space) ? space : null;
}

/// <summary>The roles of the <see cref="EditionManifest.Parts"/>.</summary>
public static class EditionPartRoles
{
    /// <summary>The definitions of all tables and indexes; its hash is the <see cref="EditionManifest.SchemaHash"/>.</summary>
    public const string Schema = "schema";

    /// <summary>The settings and bookkeeping of the store and the meta values of the application.</summary>
    public const string Metadata = "metadata";

    /// <summary>The documents and their passages.</summary>
    public const string Documents = "documents";

    /// <summary>The keyword index. An edition without one in the file has no such part.</summary>
    public const string KeywordIndex = "keyword-index";

    /// <summary>The vectors.</summary>
    public const string Vectors = "vectors";

    /// <summary>The nodes and edges of the graph.</summary>
    public const string Graph = "graph";

    /// <summary>The row counters and query statistics of SQLite. An edition without them has no such part.</summary>
    public const string Statistics = "statistics";

    /// <summary>The facts. An index without facts has no such part.</summary>
    public const string Facts = "facts";
}

/// <summary>
/// The hash of one part of an edition. An edition is one file, so a part is not a file of its own: it is what the edition has for one
/// role, read from its rows. The hash does not depend on their place in the file.
/// </summary>
/// <param name="Role">What the part is (<see cref="EditionPartRoles"/>).</param>
/// <param name="Sha256">SHA-256 of the hashed form of the part, in hexadecimal digits.</param>
/// <param name="SizeBytes">The length of that form. It is not the space the part takes in the file.</param>
public sealed record EditionPart(string Role, string Sha256, long SizeBytes);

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

    /// <summary>
    /// The embedding models with vectors in the edition, ordered by <see cref="EditionEmbeddingModel.Id"/>; empty: it has no vectors. Null: an
    /// engine that did not record them signed the edition.
    /// </summary>
    public IReadOnlyList<EditionEmbeddingModel>? EmbeddingModels { get; init; }

    /// <summary>
    /// SHA-256 and size of every part of the edition, one per role. <see cref="EditionVerifier"/> compares them and names the parts that
    /// differ (<see cref="EditionVerification.ChangedParts"/>). Null: an engine that did not record them signed the edition.
    /// </summary>
    public IReadOnlyList<EditionPart>? Parts { get; init; }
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
        // The manifest, a list, an entry and its list of collections.
        MaxDepth = 5,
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
            var read = JsonSerializer.Deserialize<EditionManifest>(manifest, Json);
            // The serializer does not look into lists.
            return read is null || read.Collections.Any(collection => collection is null)
                || read.EmbeddingModels?.Any(model => model is null || model.Collections.Any(collection => collection is null)) == true
                || read.Parts?.Any(part => part is null) == true
                ? null
                : read;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The bytes that are signed: the purpose, then the manifest.</summary>
    public static byte[] SignedBytes(ReadOnlySpan<byte> manifest) => [.. Purpose, .. manifest];
}
