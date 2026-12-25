// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Storage;
using Dapper;
using Microsoft.Data.Sqlite;

namespace ContextIndex.Engine.Store.Sqlite;

/// <summary>Where the keyword index is, and what deleting leaves behind.</summary>
public sealed partial class SqliteIndexStore : IMemoryKeywordIndexStore
{
    // Null while the keyword index is in the file. The reader of a snapshot has one of its own, which it fills only when the live one is ahead.
    private MemoryKeywordIndex? _keywords;
    private Func<string, string?, string> _readKeywordText = static (text, searchText) => searchText ?? text;
    private bool _loadsKeywordsLater;

    /// <summary>
    /// Where the keyword index is. With <see cref="SqliteKeywordIndexLocation.Memory"/> no word of it is written to the file: it is built from all
    /// passages when the store opens (<c>docs/LIMITS.md</c> has the cost) and follows later writes, also those of other processes, at the next
    /// search. Found passages, order and scores are the same. Below a <see cref="ValueProtectingIndexStore"/> it is built from the decrypted
    /// texts. The passages themselves are in the file as before; only that decorator encrypts them.
    /// <para>
    /// A file is made for one location. Opening an index that has passages with the other one fails with
    /// <see cref="EngineMessageCodes.StoreKeywordIndexMismatch"/>; only a read-only open may build the index in memory over a file that has one.
    /// </para>
    /// </summary>
    public SqliteKeywordIndexLocation KeywordIndex
    {
        get;
        init => field = Enum.IsDefined(value) ? value : throw new ArgumentOutOfRangeException(nameof(value));
    }

    /// <summary>
    /// Overwrites deleted content with zeros (<c>PRAGMA secure_delete</c>), and removes the words of deleted passages from the keyword index at once
    /// instead of at a later merge. Writes that delete take longer. Older states can stay in the write-ahead log beside the file until SQLite
    /// has moved it into the file, at the latest when the last connection closes, and in what the file system and the drive keep. Off by default.
    /// The setting of the keyword index stays in the file for every later store.
    /// </summary>
    public bool SecureDelete { get; init; }

    /// <summary>
    /// False: SQLite does not trust the definitions in the file (<c>PRAGMA trusted_schema = OFF</c>), so a view, trigger or computed column that
    /// somebody added cannot call functions with side effects. Set it for files that others can write to. True by default: the setting of SQLite
    /// stays as it is.
    /// </summary>
    public bool TrustedSchema { get; init; } = true;

    /// <summary>
    /// Called when an open is about to discard the content of an older <see cref="SchemaVersion"/> that cannot be converted (a damaged file), before
    /// anything is deleted; the host can keep a copy
    /// (<see cref="SqliteOutdatedIndex.CopyToAsync"/>). The write lock is held until the callback ends: return soon, and do not open the same file
    /// for writing. When it throws, nothing is discarded and the open fails with that exception. Of several stores that open the same file
    /// together only the one that discards the content calls it.
    /// </summary>
    public Func<SqliteOutdatedIndex, CancellationToken, ValueTask>? BeforeReset { get; init; }

    private bool HasKeywordsInFile => KeywordIndex == SqliteKeywordIndexLocation.File;

    /// <inheritdoc/>
    bool IMemoryKeywordIndexStore.KeepsKeywordIndexInMemory => !HasKeywordsInFile;

    /// <inheritdoc/>
    void IMemoryKeywordIndexStore.UseKeywordTextReader(Func<string, string?, string> readText)
    {
        ArgumentNullException.ThrowIfNull(readText);
        if (IsOpen)
        {
            throw new InvalidOperationException("The index store is already open.");
        }
        _readKeywordText = readText;
        _loadsKeywordsLater = true;
    }

    /// <inheritdoc/>
    async ValueTask IMemoryKeywordIndexStore.LoadKeywordIndexAsync(CancellationToken cancellationToken)
    {
        if (_keywords is null)
        {
            return;
        }
        try
        {
            await using var connection = await OpenConnectionAsync(cancellationToken);
            await _keywords.LoadAsync(connection, cancellationToken);
        }
        catch (SqliteException exception)
        {
            throw SqliteFailures.Translate(exception)!;
        }
    }

    /// <summary>What every connection of the store sets first; empty without the options.</summary>
    private string ConnectionSettings =>
        (SecureDelete ? "PRAGMA secure_delete = ON;" : "") + (TrustedSchema ? "" : "PRAGMA trusted_schema = OFF;");

    /// <summary>
    /// Makes sure that the file is made for <see cref="KeywordIndex"/>: a file whose keyword index is in memory has no table for it, so no
    /// engine can write words into it. An index without passages is changed when the mode allows it.
    /// </summary>
    private async Task PrepareKeywordIndexAsync(
        SqliteConnection connection, StoreOpenMode mode, StoreUpgradePolicy policy, CancellationToken cancellationToken)
    {
        var fits = await SqliteSchema.HasKeywordIndexAsync(connection, null) == HasKeywordsInFile;
        if (!fits && !(mode == StoreOpenMode.ReadOnly && !HasKeywordsInFile))
        {
            if (mode == StoreOpenMode.ReadOnly || policy == StoreUpgradePolicy.NoUpgrades
                || !await SqliteSchema.TryMoveKeywordIndexAsync(connection, HasKeywordsInFile, cancellationToken))
            {
                throw new StoreUnavailableException(new EngineMessage(EngineMessageCodes.StoreKeywordIndexMismatch));
            }
        }
        if (SecureDelete && HasKeywordsInFile && mode == StoreOpenMode.ReadWrite)
        {
            // Otherwise the words of a deleted passage stay in the index until SQLite merges its parts.
            await connection.ExecuteAsync(new CommandDefinition(
                "INSERT INTO chunks_fts(chunks_fts, rank) SELECT 'secure-delete', 1 " +
                "WHERE NOT EXISTS (SELECT 1 FROM chunks_fts_config WHERE k = 'secure-delete' AND v = 1);",
                cancellationToken: cancellationToken));
        }
    }

    /// <summary>
    /// Keyword search with the index in memory. A snapshot uses the live index while that is not ahead of it; otherwise it builds one of its own,
    /// which goes when it ends, as with vectors.
    /// </summary>
    private async ValueTask<IReadOnlyList<KeywordHit>> SearchKeywordsInMemoryAsync(
        ReadLease lease, KeywordQuery query, IReadOnlyList<string> phrases, CancellationToken cancellationToken)
    {
        Task<IReadOnlyList<string>> Choose(SqliteConnection memory) =>
            query.LeaveOutCommonTerms ? WithoutCommonAsync(memory, phrases, cancellationToken) : Task.FromResult(phrases);

        if (_live?._keywords is { } live
            && await live.SearchAsync(lease.Connection, isHeld: true, mustFollow: false, query, Choose, cancellationToken) is { } shared)
        {
            return shared;
        }
        return (await _keywords!.SearchAsync(lease.Connection, lease.IsHeld, mustFollow: true, query, Choose, cancellationToken))!;
    }
}
