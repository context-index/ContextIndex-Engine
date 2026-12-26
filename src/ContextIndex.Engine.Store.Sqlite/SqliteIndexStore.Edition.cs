// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Reflection;
using Dapper;
using Microsoft.Data.Sqlite;

namespace ContextIndex.Engine.Store.Sqlite;

/// <summary>Sealed read-only editions.</summary>
public sealed partial class SqliteIndexStore
{
    /// <summary>Default of <see cref="MaxEditionStreamBytes"/>: 256 MiB.</summary>
    public const int DefaultMaxEditionStreamBytes = 256 * 1024 * 1024;

    // Set only on a store that reads its edition from a stream.
    private readonly Func<CancellationToken, ValueTask<Stream>>? _openEdition;
    private EditionImage? _image;
    private bool _sealed;
    // The image is one that was verified, held from the constructor on.
    private readonly bool _verified;

    /// <summary>For tests: runs after an open read the seal of a file and before SQLite opens the file.</summary>
    internal Func<Task>? AfterSealCheck { get; init; }

    /// <summary>
    /// A store over a sealed edition that is not a file, for example one the host decrypts. <see cref="Storage.IndexStoreBase.OpenAsync"/>
    /// calls <paramref name="openEdition"/>, reads the stream to its end and disposes it; the whole edition then stays in memory until
    /// the store is disposed. Use it for small editions (<see cref="MaxEditionStreamBytes"/>) and a file for larger ones. It opens only
    /// with <see cref="Storage.StoreOpenMode.ReadOnly"/>.
    /// </summary>
    public SqliteIndexStore(Func<CancellationToken, ValueTask<Stream>> openEdition)
    {
        ArgumentNullException.ThrowIfNull(openEdition);
        _path = string.Empty;
        _openEdition = openEdition;
    }

    /// <summary>
    /// A store over a verified edition (<see cref="EditionVerifier.VerifyAndHoldAsync"/>): it serves the bytes that were checked and does
    /// not open the path again. It opens only with <see cref="Storage.StoreOpenMode.ReadOnly"/>. <see cref="DatabasePath"/> is the path
    /// that was checked.
    /// </summary>
    /// <exception cref="InvalidOperationException">The edition is not valid.</exception>
    /// <exception cref="ObjectDisposedException">The edition is disposed.</exception>
    public SqliteIndexStore(VerifiedEdition edition)
    {
        ArgumentNullException.ThrowIfNull(edition);
        _image = edition.Acquire();
        _verified = true;
        _path = edition.Path;
    }

    /// <summary>The largest edition read from a stream; a larger one fails with <see cref="EngineMessageCodes.EditionTooLarge"/>.</summary>
    public int MaxEditionStreamBytes
    {
        get;
        init => field = value >= 1 && value <= Array.MaxLength ? value : throw new ArgumentOutOfRangeException(nameof(value));
    } = DefaultMaxEditionStreamBytes;

    /// <summary>
    /// Writes the content of this open store as a sealed edition: one compact file without side files, in the state of this moment.
    /// The store itself is not changed. An edition opens only with <see cref="Storage.StoreOpenMode.ReadOnly"/> and is then never
    /// written, also in a read-only folder; every copy has the same <see cref="Storage.StoreInfo.InstanceId"/>. A run journal in the index
    /// file is left out. Opening checks only the schema of an edition (<see cref="EngineMessageCodes.StoreDamaged"/>), not its content, and the
    /// seal does not prove who made the file: for an edition that others receive use <see cref="SealSignedAsync"/>.
    /// </summary>
    /// <param name="editionPath">The new file; an existing one is never replaced. It appears only when it is complete.</param>
    /// <param name="cancellationToken">Cancels the copy; no file is left behind.</param>
    public ValueTask SealAsync(string editionPath, CancellationToken cancellationToken = default) =>
        SealAsync(editionPath, null, cancellationToken);

    /// <summary>
    /// As <see cref="SealAsync(string, CancellationToken)"/>, and signed: <see cref="EditionVerifier"/> then shows who published the
    /// edition and finds every later change. Opening an edition does not check the signature. The finished file is checked once
    /// completely before it appears.
    /// </summary>
    /// <param name="editionPath">The new file; an existing one is never replaced. It appears only when it is complete.</param>
    /// <param name="signing">The name of the publisher and the key.</param>
    /// <param name="cancellationToken">Cancels the copy; no file is left behind.</param>
    /// <exception cref="InvalidOperationException">
    /// The signer failed or its signature does not fit its public key, or the index file has tables of the host, which an edition must
    /// not contain.
    /// </exception>
    public ValueTask SealSignedAsync(string editionPath, EditionSigningOptions signing, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(signing);
        return SealAsync(editionPath, signing, cancellationToken);
    }

    private async ValueTask SealAsync(string editionPath, EditionSigningOptions? signing, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(editionPath);
        if (!IsOpen)
        {
            throw new StoreNotOpenException();
        }
        if (_held is not null)
        {
            throw new InvalidOperationException("An edition is made from a store, not from the reader of a read snapshot.");
        }
        var target = Path.GetFullPath(editionPath);
        if (File.Exists(target))
        {
            throw new StoreUnavailableException(new EngineMessage(EngineMessageCodes.EditionExists));
        }
        // A name of its own, so that two builds do not disturb each other.
        var temporary = target + "." + Guid.NewGuid().ToString("N") + ".sealing";
        try
        {
            await using (var lease = await OpenReadAsync(cancellationToken))
            {
                await lease.Connection.ExecuteAsync(new CommandDefinition(
                    "VACUUM INTO @temporary;", new { temporary }, commandTimeout: 0, cancellationToken: cancellationToken));
            }
            await WriteSealAsync(temporary, signing is not null, cancellationToken);
            if (signing is not null)
            {
                await SignAsync(temporary, signing, cancellationToken);
            }
            File.Move(temporary, target);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw File.Exists(target)
                ? new StoreUnavailableException(new EngineMessage(EngineMessageCodes.EditionExists))
                : SqliteFailures.AccessFailed(exception);
        }
        catch (SqliteException exception)
        {
            throw SqliteFailures.Translate(exception)!;
        }
        finally
        {
            DeleteQuietly(temporary);
        }
    }

    private static async Task WriteSealAsync(string path, bool withManifest, CancellationToken cancellationToken)
    {
        await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path, Mode = SqliteOpenMode.ReadWrite, Pooling = false,
        }.ToString());
        await connection.OpenAsync(cancellationToken);
        await SqliteFactSchema.CleanCopyAsync(connection, cancellationToken);
        // The history of index runs names the computer that built the edition, and conversations are private. The signature of an edition that is sealed again goes too.
        await connection.ExecuteAsync(new CommandDefinition(
            $"PRAGMA journal_mode = DELETE; DROP TABLE IF EXISTS {SqliteRunJournal.TableName}; DROP TABLE IF EXISTS {SqliteConversationStore.TableName}; " +
            $"DROP TABLE IF EXISTS {EditionContent.ManifestTable}; {(withManifest ? EditionContent.CreateManifestTable + ";" : "")} " +
            $"PRAGMA application_id = {EditionSeal.ApplicationId}; VACUUM;",
            commandTimeout: 0, cancellationToken: cancellationToken));
    }

    private static async Task SignAsync(string path, EditionSigningOptions signing, CancellationToken cancellationToken)
    {
        var key = signing.Signer.PublicKey;
        // Reading every row takes a while: not on the caller's thread.
        var manifest = await Task.Run(async () =>
        {
            await using var content = await EditionContent.OpenAsync(path, cancellationToken);
            var (collections, vectors) = content.Count();
            var schema = content.HashSchema();
            var (rows, parts) = content.HashRows();
            return EditionManifestFormat.Write(new EditionManifest
            {
                Format = EditionManifestFormat.Format,
                Algorithm = EditionManifestFormat.Algorithm,
                KeyId = key.KeyId,
                Publisher = signing.Publisher,
                // Whole seconds: the date is shown to people and compared with the period of a key.
                CreatedAt = DateTimeOffset.FromUnixTimeSeconds(signing.TimeProvider.GetUtcNow().ToUnixTimeSeconds()),
                EngineVersion = EngineVersion,
                SchemaVersion = SchemaVersion,
                Collections = collections,
                Vectors = vectors,
                SchemaHash = schema.Sha256,
                ContentHash = rows,
                EmbeddingModels = content.EmbeddingModels(),
                Parts = [schema, .. parts],
            });
        }, cancellationToken);
        if (manifest.Length > EditionManifestFormat.MaxBytes)
        {
            throw new InvalidOperationException("The index has too many collections for a signed edition.");
        }

        byte[] signature;
        try
        {
            signature = (await signing.Signer.SignAsync(EditionManifestFormat.SignedBytes(manifest), cancellationToken)).ToArray();
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            throw new InvalidOperationException("The signer failed.", exception);
        }
        await using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path, Mode = SqliteOpenMode.ReadWrite, Pooling = false,
        }.ToString()))
        {
            await connection.OpenAsync(cancellationToken);
            await connection.ExecuteAsync(new CommandDefinition(
                $"INSERT INTO {EditionContent.ManifestTable}(id, manifest, signature) VALUES(1, @manifest, @signature);",
                new { manifest, signature }, cancellationToken: cancellationToken));
        }

        // What every reader will do: a signature that does not fit must never be published.
        var result = await EditionVerifier.VerifyAsync(
            path, [new TrustedEditionKey(key, signing.Publisher)], cancellationToken: cancellationToken);
        if (!result.IsValid)
        {
            throw new InvalidOperationException($"The signed edition does not pass its own check ({result.Status}): {result.Detail}");
        }
    }

    /// <summary>The version of this package without the commit behind the plus sign.</summary>
    private static string EngineVersion =>
        typeof(SqliteIndexStore).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion.Split('+')[0];

    private static void DeleteQuietly(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // The reason why sealing failed matters more than a left-over temporary file.
        }
    }

    /// <summary>Finds out whether the store is a sealed edition and returns its connection string.</summary>
    private async ValueTask<string> OpenEditionAsync(bool readOnly, CancellationToken cancellationToken)
    {
        if (!readOnly)
        {
            throw new StoreUnavailableException(new EngineMessage(EngineMessageCodes.StoreSealed));
        }
        if (_openEdition is not null)
        {
            await using var stream = await _openEdition(cancellationToken);
            _image = await EditionImage.ReadAsync(stream, MaxEditionStreamBytes, cancellationToken);
        }
        return new SqliteConnectionStringBuilder
        {
            DataSource = _image is null ? EditionSeal.ImmutableDataSource(_path) : ":memory:",
            Mode = _image is null ? SqliteOpenMode.ReadOnly : SqliteOpenMode.Memory,
            Pooling = _image is null,
        }.ToString();
    }
}
