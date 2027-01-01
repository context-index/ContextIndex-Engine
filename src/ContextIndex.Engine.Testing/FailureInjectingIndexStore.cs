// Copyright (c) 2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Storage;

namespace ContextIndex.Engine.Testing;

/// <summary>
/// A decorator whose next write (<see cref="IndexStoreBase.UpsertDocumentsAsync"/>) throws a given exception instead of reaching the
/// inner store. The inner store's own <c>TranslateFailure</c> still runs on it, exactly as for a real failure: an application can give
/// a driver exception with the inner store's own "disk full" error code (for example <c>new Microsoft.Data.Sqlite.SqliteException("disk
/// full", SQLitePCL.raw.SQLITE_FULL)</c> for <c>SqliteIndexStore</c>, or the matching <c>Npgsql.PostgresException</c> for
/// <c>PostgreSqlIndexStore</c>) and get back the same <see cref="StoreFailureException"/> a real full disk would produce, in its own
/// test suite, without filling a real disk or holding a real lock.
/// </summary>
public sealed class FailureInjectingIndexStore(IndexStoreBase inner, bool leaveInnerOpen = false) : DelegatingIndexStore(inner, leaveInnerOpen)
{
    private Exception? _pending;

    /// <summary>The next write throws <paramref name="exception"/>. One call only; call again to fail another write.</summary>
    public void FailNextWriteWith(Exception exception) => Volatile.Write(ref _pending, exception ?? throw new ArgumentNullException(nameof(exception)));

    protected override ValueTask UpsertDocumentsCoreAsync(IReadOnlyList<IndexDocument> documents, CancellationToken cancellationToken) =>
        Interlocked.Exchange(ref _pending, null) is { } exception
            ? throw exception
            : base.UpsertDocumentsCoreAsync(documents, cancellationToken);
}
