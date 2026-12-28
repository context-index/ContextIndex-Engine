// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using ContextIndex.Engine.Storage;

namespace ContextIndex.Engine.Store.Sqlite;

/// <summary>How a signed edition relates to the newest one that was accepted before.</summary>
public enum EditionAcceptance
{
    /// <summary>Signed before the newest accepted one: a rollback. Not accepted.</summary>
    Older,

    /// <summary>Nothing was accepted under this identity yet.</summary>
    First,

    /// <summary>Signed at the same moment as the newest accepted one, as the same edition is.</summary>
    Same,

    /// <summary>Signed after the newest accepted one.</summary>
    Newer,

    /// <summary>Older than the newest accepted one, and accepted because the caller allowed a downgrade.</summary>
    Downgrade,
}

/// <summary>The decision about a candidate edition.</summary>
/// <param name="Acceptance">How the candidate relates to the newest accepted edition.</param>
/// <param name="Newest">When the newest edition accepted before was signed; null: there was none.</param>
public sealed record EditionDecision(EditionAcceptance Acceptance, DateTimeOffset? Newest)
{
    /// <summary>Whether the host should use the candidate.</summary>
    public bool IsAccepted => Acceptance != EditionAcceptance.Older;
}

/// <summary>
/// Protects a host against a rollback: an old edition keeps its valid signature, so <see cref="EditionVerifier"/> accepts it. The order
/// of editions is <see cref="EditionManifest.CreatedAt"/>, which the signature covers, by the clock of the publisher.
/// <para>
/// The record lies in the meta values of a writable index store of the host, never in an edition. It protects as well as that store is
/// protected, and it is gone when that store is deleted or reset. Use one instance for one store; two processes that accept at the same
/// moment are not ordered.
/// </para>
/// </summary>
public sealed class EditionHistory
{
    private const string KeyPrefix = "engine.edition.newest.";

    private readonly IndexStoreBase _records;
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <param name="records">An open, writable store of the host.</param>
    public EditionHistory(IndexStoreBase records)
    {
        ArgumentNullException.ThrowIfNull(records);
        _records = records;
    }

    /// <summary>The rule alone, for a host that keeps the newest accepted date itself.</summary>
    /// <param name="candidate">When the candidate was signed: the <see cref="EditionManifest.CreatedAt"/> of a valid edition.</param>
    /// <param name="newest">The newest date accepted before under the same identity; null: none.</param>
    /// <param name="allowDowngrade">An administrator wants the older edition. Never set it automatically.</param>
    public static EditionDecision Decide(DateTimeOffset candidate, DateTimeOffset? newest, bool allowDowngrade = false) => new(
        newest is not { } known ? EditionAcceptance.First
        : candidate > known ? EditionAcceptance.Newer
        : candidate == known ? EditionAcceptance.Same
        : allowDowngrade ? EditionAcceptance.Downgrade
        : EditionAcceptance.Older,
        newest);

    /// <summary>Decides about a valid edition and records nothing.</summary>
    /// <param name="identity">
    /// What the edition is an edition of, chosen by the host, for example the id of a book. Never take it from the edition.
    /// </param>
    /// <param name="verification">The result of <see cref="EditionVerifier"/> for the candidate.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <exception cref="ArgumentException">The edition is not valid: its date proves nothing.</exception>
    /// <exception cref="StoreFailureException">The record is damaged.</exception>
    public async ValueTask<EditionDecision> CheckAsync(
        string identity, EditionVerification verification, CancellationToken cancellationToken = default)
    {
        var signed = SignedAt(identity, verification);
        return Decide(signed, await ReadAsync(Key(identity), cancellationToken));
    }

    /// <summary>
    /// Decides about a valid edition and records its date when it is accepted. Open the edition only when the decision
    /// <see cref="EditionDecision.IsAccepted"/>. After an allowed downgrade the older date is the recorded one.
    /// </summary>
    /// <param name="identity">As in <see cref="CheckAsync"/>.</param>
    /// <param name="verification">The result of <see cref="EditionVerifier"/> for the candidate.</param>
    /// <param name="allowDowngrade">
    /// An administrator wants this edition although it is older; it also replaces a damaged record. Never set it automatically.
    /// </param>
    /// <param name="cancellationToken">Cancels the read and the write.</param>
    /// <exception cref="ArgumentException">The edition is not valid: its date proves nothing.</exception>
    /// <exception cref="StoreFailureException">The record is damaged.</exception>
    public async ValueTask<EditionDecision> AcceptAsync(
        string identity, EditionVerification verification, bool allowDowngrade = false, CancellationToken cancellationToken = default)
    {
        var signed = SignedAt(identity, verification);
        var key = Key(identity);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            DateTimeOffset? newest;
            try
            {
                newest = await ReadAsync(key, cancellationToken);
            }
            catch (StoreFailureException exception) when (allowDowngrade && exception.ErrorCode == EngineMessageCodes.StoreDamaged)
            {
                newest = null;
            }
            var decision = Decide(signed, newest, allowDowngrade);
            if (decision.IsAccepted && decision.Acceptance != EditionAcceptance.Same)
            {
                await _records.SetMetaAsync(key, signed.UtcTicks.ToString(CultureInfo.InvariantCulture), cancellationToken);
            }
            return decision;
        }
        finally
        {
            _gate.Release();
        }
    }

    private static DateTimeOffset SignedAt(string identity, EditionVerification verification)
    {
        ArgumentException.ThrowIfNullOrEmpty(identity);
        ArgumentNullException.ThrowIfNull(verification);
        return verification is { IsValid: true, Manifest: { } manifest }
            ? manifest.CreatedAt
            : throw new ArgumentException("Only a valid edition has a date that counts.", nameof(verification));
    }

    // Hashed: whatever the host calls the identity, the key in the store has one form.
    private static string Key(string identity) => KeyPrefix + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));

    private async ValueTask<DateTimeOffset?> ReadAsync(string key, CancellationToken cancellationToken)
    {
        var value = await _records.GetMetaAsync(key, cancellationToken);
        if (value is null)
        {
            return null;
        }
        return long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var ticks) && ticks <= DateTimeOffset.MaxValue.Ticks
            ? new DateTimeOffset(ticks, TimeSpan.Zero)
            : throw new StoreFailureException(new EngineMessage(EngineMessageCodes.StoreDamaged));
    }
}
