// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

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

    /// <summary>The largest edition read from a stream; a larger one fails with <see cref="EngineMessageCodes.EditionTooLarge"/>.</summary>
    public int MaxEditionStreamBytes
    {
        get;
        init => field = value >= 1 && value <= Array.MaxLength ? value : throw new ArgumentOutOfRangeException(nameof(value));
    } = DefaultMaxEditionStreamBytes;

    /// <summary>
    /// Writes the content of this open store as a sealed edition: one compact file without side files, in the state of this moment.
    /// The store itself is not changed. An edition opens only with <see cref="Storage.StoreOpenMode.ReadOnly"/> and is then never
    /// written, also in a read-only folder; every copy has the same <see cref="Storage.StoreInfo.InstanceId"/>. The engine checks
    /// only the schema of an edition (<see cref="EngineMessageCodes.StoreDamaged"/>), not its content: the host verifies its checksum or
    /// signature before it opens the same bytes. A run journal in the index file is left out.
    /// </summary>
    /// <param name="editionPath">The new file; an existing one is never replaced. It appears only when it is complete.</param>
    /// <param name="cancellationToken">Cancels the copy; no file is left behind.</param>
    public async ValueTask SealAsync(string editionPath, CancellationToken cancellationToken = default)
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
            await WriteSealAsync(temporary, cancellationToken);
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

    private static async Task WriteSealAsync(string path, CancellationToken cancellationToken)
    {
        await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path, Mode = SqliteOpenMode.ReadWrite, Pooling = false,
        }.ToString());
        await connection.OpenAsync(cancellationToken);
        // The history of index runs names the computer that built the edition.
        await connection.ExecuteAsync(new CommandDefinition(
            $"PRAGMA journal_mode = DELETE; DROP TABLE IF EXISTS {SqliteRunJournal.TableName}; " +
            $"PRAGMA application_id = {EditionSeal.ApplicationId}; VACUUM;",
            commandTimeout: 0, cancellationToken: cancellationToken));
    }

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
