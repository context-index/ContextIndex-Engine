// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Events;
using ContextIndex.Engine.Storage;

namespace ContextIndex.Engine.Runs;

/// <summary>
/// Host port that keeps two index runs from writing to one collection at the same time. The engine's default works inside
/// one process; a host whose index is opened by several processes sets another one, for example <c>FileWriteLease</c>.
/// </summary>
public interface IWriteLease
{
    /// <summary>
    /// Takes the lease without waiting for another holder. <paramref name="storeId"/> is <see cref="StoreInfo.InstanceId"/>, or empty
    /// when the store has none.
    /// </summary>
    ValueTask<WriteLeaseResult> TryAcquireAsync(string storeId, string collectionId, CancellationToken cancellationToken = default);
}

/// <summary>The answer of <see cref="IWriteLease.TryAcquireAsync"/>.</summary>
public sealed class WriteLeaseResult
{
    private WriteLeaseResult(IAsyncDisposable? lease, string? holder)
    {
        Lease = lease;
        Holder = holder;
    }

    /// <summary>The lease; disposing it releases the collection. Null: somebody else holds it.</summary>
    public IAsyncDisposable? Lease { get; }

    /// <summary>Who holds the lease, as the host wants it shown (<see cref="IndexingElsewhere.Holder"/>), or null.</summary>
    public string? Holder { get; }

    /// <summary>The lease was granted.</summary>
    public static WriteLeaseResult Acquired(IAsyncDisposable lease)
    {
        ArgumentNullException.ThrowIfNull(lease);
        return new WriteLeaseResult(lease, null);
    }

    /// <summary>Somebody else holds the lease.</summary>
    public static WriteLeaseResult Busy(string? holder = null) => new(null, holder);
}
