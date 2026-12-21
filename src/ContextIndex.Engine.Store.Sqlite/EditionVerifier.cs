// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;

namespace ContextIndex.Engine.Store.Sqlite;

/// <summary>What <see cref="EditionVerifier"/> found. Only <see cref="Valid"/> proves anything.</summary>
public enum EditionStatus
{
    /// <summary>The edition carries no signature. Also what is left when somebody removes the signature of a changed file.</summary>
    Unsigned,

    /// <summary>Signed with a trusted key, and the content is what was signed.</summary>
    Valid,

    /// <summary>The content is not what was signed: changed rows, added objects, files beside the edition, or a damaged file.</summary>
    ContentChanged,

    /// <summary>The signature does not belong to the manifest and the named key.</summary>
    SignatureInvalid,

    /// <summary>The key is not in the trust list of the host.</summary>
    UnknownKey,

    /// <summary>The host marked the key as revoked.</summary>
    KeyRevoked,

    /// <summary>The edition was signed outside the period in which the host accepts the key.</summary>
    Expired,

    /// <summary>The edition has another schema version or manifest format than this engine reads, so it cannot be checked.</summary>
    SchemaMismatch,
}

/// <summary>A key the host trusts, and whose it is. The list comes from the host, never from an edition.</summary>
public sealed record TrustedEditionKey
{
    /// <param name="key">The public key, obtained from the publisher in a way the host trusts.</param>
    /// <param name="publisher">The name to show for editions signed with it.</param>
    public TrustedEditionKey(EditionPublicKey key, string publisher)
    {
        ArgumentNullException.ThrowIfNull(key);
        Key = key;
        Publisher = PublisherName.Check(publisher);
    }

    /// <summary>The public key.</summary>
    public EditionPublicKey Key { get; }

    /// <summary>The name to show for editions signed with the key.</summary>
    public string Publisher { get; }

    /// <summary>
    /// The private key is lost or stolen: no edition signed with it counts any more, whatever its date says, because a thief writes
    /// any date. One revoked entry is enough when the list names a key twice.
    /// </summary>
    public bool IsRevoked { get; init; }

    /// <summary>The first moment the publisher signs with this key; null: no limit.</summary>
    public DateTimeOffset? SignedFrom { get; init; }

    /// <summary>
    /// The last moment the publisher signs with this key, for a key that was replaced; null: no limit. Older editions stay valid.
    /// </summary>
    public DateTimeOffset? SignedUntil { get; init; }
}

/// <summary>Options of <see cref="EditionVerifier.VerifyAsync"/>.</summary>
public sealed record EditionVerifyOptions
{
    /// <summary>
    /// The <see cref="EditionVerification.FileHash"/> of an earlier full check, which the host kept in its own data. When the file
    /// still has this hash, its rows are not read again; key, revocation and signature are checked as always. Otherwise the
    /// full check runs.
    /// </summary>
    /// <exception cref="ArgumentException">It is not a SHA-256 in 64 hexadecimal digits.</exception>
    public string? KnownFileHash
    {
        get;
        init => field = value is null || (value.Length == 64 && value.All(char.IsAsciiHexDigit))
            ? value
            : throw new ArgumentException("A file hash has 64 hexadecimal digits.", nameof(value));
    }

    /// <summary>Returns the hash of the file when it is valid, for <see cref="KnownFileHash"/>. The file is read once more for it.</summary>
    public bool ComputeFileHash { get; init; }
}

/// <summary>The result of a check.</summary>
public sealed record EditionVerification
{
    /// <summary>What was found.</summary>
    public required EditionStatus Status { get; init; }

    /// <summary>Whether the edition comes from <see cref="Publisher"/> and is unchanged.</summary>
    public bool IsValid => Status == EditionStatus.Valid;

    /// <summary>The publisher of the key, from the trust list of the host. Null unless the key is trusted and its signature fits.</summary>
    public string? Publisher { get; init; }

    /// <summary>What the edition says about itself, when it could be read. Not proven unless <see cref="IsValid"/>.</summary>
    public EditionManifest? Manifest { get; init; }

    /// <summary>Whether every row was read: false for a <see cref="EditionVerifyOptions.KnownFileHash"/> and when an earlier step failed.</summary>
    public bool IsContentRead { get; init; }

    /// <summary>SHA-256 of the valid file in hexadecimal digits, when the options asked for it.</summary>
    public string? FileHash { get; init; }

    /// <summary>Why the edition is not valid, in English for a log. It contains nothing from the file and no path.</summary>
    public string? Detail { get; init; }
}

/// <summary>
/// Checks who published a sealed edition and whether it is unchanged. Nothing in the file is trusted: the keys come from the host, and the
/// hashes are computed again from the rows. Run it before opening a file that came from somewhere else, and open the same file: between
/// the two steps nobody else may be able to write to its folder.
/// </summary>
public static class EditionVerifier
{
    private const int HeaderLength = 100;

    /// <summary>
    /// Checks the edition at <paramref name="path"/>. The full check reads the whole file; memory does not grow with its size. It runs on
    /// a thread of the thread pool.
    /// </summary>
    /// <param name="path">The edition. It is opened read-only.</param>
    /// <param name="trustedKeys">The keys the host trusts. With an empty list every signed edition is <see cref="EditionStatus.UnknownKey"/>.</param>
    /// <param name="options">The known file hash; null: a full check.</param>
    /// <param name="cancellationToken">Ends the check, also in the middle of a large table.</param>
    /// <exception cref="StoreUnavailableException"><see cref="EngineMessageCodes.StoreNotSealed"/>: the file is no sealed edition at all.</exception>
    /// <exception cref="StoreFailureException">The file cannot be read.</exception>
    public static Task<EditionVerification> VerifyAsync(
        string path,
        IReadOnlyCollection<TrustedEditionKey> trustedKeys,
        EditionVerifyOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentNullException.ThrowIfNull(trustedKeys);
        var full = Path.GetFullPath(path);
        return Task.Run(() => RunAsync(full, [.. trustedKeys], options ?? new EditionVerifyOptions(), cancellationToken), cancellationToken);
    }

    private static async Task<EditionVerification> RunAsync(
        string path, TrustedEditionKey[] trustedKeys, EditionVerifyOptions options, CancellationToken cancellationToken)
    {
        try
        {
            // Open until the end: on Windows nobody can write to, replace or delete the file during the check.
            // No wait for a lock here, unlike EditionSeal.IsSealedAsync, which every open of a live store runs while others write. This
            // open fails while another program has the file open for writing (Windows: FileShare.Read) or holds its write lock (Linux and
            // macOS: the shared flock of .NET), and it should: a file that somebody writes cannot be verified. The engine itself never
            // holds a lock on a sealed file (it opens editions as immutable), and SignAsync verifies its own temporary file after it
            // closed its connections (no pooling). The failure is StoreFailure, never a wrong result.
            await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 1);
            var header = new byte[HeaderLength];
            if (!EditionSeal.IsSealed(header.AsSpan(0, file.ReadAtLeast(header, HeaderLength, throwOnEndOfStream: false))))
            {
                throw new StoreUnavailableException(new EngineMessage(EngineMessageCodes.StoreNotSealed));
            }
            try
            {
                return await CheckAsync(path, file, header, trustedKeys, options, cancellationToken);
            }
            catch (SqliteException exception) when (exception.SqliteErrorCode == SQLitePCL.raw.SQLITE_INTERRUPT)
            {
                cancellationToken.ThrowIfCancellationRequested();
                throw;
            }
            catch (Exception exception) when (IsDamage(exception))
            {
                return Failed(EditionStatus.ContentChanged, "The file is damaged.");
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw SqliteFailures.AccessFailed(exception);
        }
        catch (SqliteException exception)
        {
            throw SqliteFailures.Translate(exception)!;
        }
    }

    /// <summary>The cheap steps first: content of a file that nobody trusted has signed is never read.</summary>
    private static async Task<EditionVerification> CheckAsync(
        string path, FileStream file, byte[] header, TrustedEditionKey[] trustedKeys, EditionVerifyOptions options, CancellationToken cancellationToken)
    {
        if (new[] { "-journal", "-wal", "-shm" }.Any(suffix => File.Exists(path + suffix)))
        {
            return Failed(EditionStatus.ContentChanged, "A journal lies beside the file. The engine ignores it, other programs would apply it.");
        }
        // Bytes 18 and 19: 1 for a rollback journal, 2 for a write-ahead log.
        if (header[18] != 1 || header[19] != 1)
        {
            return Failed(EditionStatus.ContentChanged, "The file is not in the mode of a sealed edition.");
        }
        var schemaVersion = BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(60));
        if (schemaVersion != SqliteIndexStore.SchemaVersion)
        {
            return Failed(EditionStatus.SchemaMismatch, "The index has another schema version.");
        }

        await using var content = await EditionContent.OpenAsync(path, cancellationToken);
        if (content.HasUnexpectedObjects())
        {
            return Failed(EditionStatus.ContentChanged, "The file has a table, index, view or trigger that does not belong to an edition.");
        }
        var (state, bytes, signature) = content.ReadManifest();
        if (state != EditionContent.ManifestState.Found)
        {
            return state == EditionContent.ManifestState.Missing
                ? Failed(EditionStatus.Unsigned, "The edition has no signature.")
                : Failed(EditionStatus.ContentChanged, "The table of the signature is not as the engine writes it.");
        }
        if (EditionManifestFormat.Read(bytes) is not { } manifest)
        {
            return Failed(EditionStatus.SignatureInvalid, "The manifest cannot be read.");
        }
        if (manifest.Format != EditionManifestFormat.Format || manifest.SchemaVersion != schemaVersion)
        {
            return Failed(EditionStatus.SchemaMismatch, "The manifest has another format or schema version.", manifest);
        }

        // The key id of the file only selects among the keys of the host.
        var keys = trustedKeys.Where(trusted => trusted.Key.KeyId == manifest.KeyId).ToArray();
        if (keys.Length == 0)
        {
            return Failed(EditionStatus.UnknownKey, "The key is not in the trust list.", manifest);
        }
        if (manifest.Algorithm != EditionManifestFormat.Algorithm || !keys[0].Key.Verify(EditionManifestFormat.SignedBytes(bytes), signature))
        {
            return Failed(EditionStatus.SignatureInvalid, "The signature does not fit the manifest and the key.", manifest);
        }
        if (keys.Any(trusted => trusted.IsRevoked))
        {
            return Failed(EditionStatus.KeyRevoked, "The key is revoked.", manifest, keys[0].Publisher);
        }
        var key = keys.FirstOrDefault(trusted =>
            (trusted.SignedFrom is null || manifest.CreatedAt >= trusted.SignedFrom)
            && (trusted.SignedUntil is null || manifest.CreatedAt <= trusted.SignedUntil));
        if (key is null)
        {
            return Failed(EditionStatus.Expired, "The edition was signed outside the period of the key.", manifest, keys[0].Publisher);
        }

        if (!AreEqual(content.HashSchema(), manifest.SchemaHash))
        {
            return Failed(EditionStatus.ContentChanged, "The tables and indexes are not those that were signed.", manifest, key.Publisher);
        }
        var fileHash = options.KnownFileHash is not null || options.ComputeFileHash ? await HashAsync(file, cancellationToken) : null;
        var isKnown = fileHash is not null && options.KnownFileHash is not null && AreEqual(fileHash, options.KnownFileHash);
        if (!isKnown)
        {
            var detail = !content.IsStructureSound() ? "The structure of the file is damaged."
                : !AreEqual(content.HashRows(), manifest.ContentHash) ? "The rows are not those that were signed."
                : null;
            if (detail is not null)
            {
                return Failed(EditionStatus.ContentChanged, detail, manifest, key.Publisher) with { IsContentRead = true };
            }
        }
        return new EditionVerification
        {
            Status = EditionStatus.Valid, Publisher = key.Publisher, Manifest = manifest, IsContentRead = !isKnown, FileHash = fileHash,
        };
    }

    private static EditionVerification Failed(
        EditionStatus status, string detail, EditionManifest? manifest = null, string? publisher = null) =>
        new() { Status = status, Detail = detail, Manifest = manifest, Publisher = publisher };

    private static async Task<string> HashAsync(FileStream file, CancellationToken cancellationToken)
    {
        file.Position = 0;
        return Convert.ToHexStringLower(await SHA256.HashDataAsync(file, cancellationToken));
    }

    /// <summary>Compares two hashes in hexadecimal digits. They are no secrets; the constant time costs nothing.</summary>
    private static bool AreEqual(string computed, string expected) =>
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(computed), Encoding.UTF8.GetBytes(expected.ToLowerInvariant()));

    /// <summary>
    /// Whether an error comes from what is in the file. An error of the disk, missing rights or missing memory says nothing about the
    /// edition and is thrown.
    /// </summary>
    private static bool IsDamage(Exception exception) => exception switch
    {
        SqliteException sqlite => sqlite.SqliteErrorCode
                is SQLitePCL.raw.SQLITE_CORRUPT or SQLitePCL.raw.SQLITE_NOTADB or SQLitePCL.raw.SQLITE_ERROR or SQLitePCL.raw.SQLITE_TOOBIG
                or SQLitePCL.raw.SQLITE_SCHEMA or SQLitePCL.raw.SQLITE_MISMATCH or SQLitePCL.raw.SQLITE_CONSTRAINT or SQLitePCL.raw.SQLITE_AUTH
            || sqlite.SqliteExtendedErrorCode == SQLitePCL.raw.SQLITE_IOERR_SHORT_READ,
        InvalidCastException or DecoderFallbackException => true,
        _ => false,
    };
}
