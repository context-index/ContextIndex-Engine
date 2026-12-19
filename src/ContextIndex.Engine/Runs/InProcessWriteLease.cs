// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Collections.Concurrent;

namespace ContextIndex.Engine.Runs;

/// <summary>The default <see cref="IWriteLease"/>: one index run per store and collection inside this process.</summary>
public sealed class InProcessWriteLease : IWriteLease
{
    private readonly ConcurrentDictionary<(string StoreId, string CollectionId), byte> _held = new();

    private InProcessWriteLease()
    {
    }

    /// <summary>The one instance, so that every pipeline of the process sees the same leases.</summary>
    public static InProcessWriteLease Instance { get; } = new();

    /// <inheritdoc/>
    public ValueTask<WriteLeaseResult> TryAcquireAsync(
        string storeId, string collectionId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(storeId);
        ArgumentNullException.ThrowIfNull(collectionId);
        cancellationToken.ThrowIfCancellationRequested();
        var key = (storeId, collectionId);
        return ValueTask.FromResult(_held.TryAdd(key, 0) ? WriteLeaseResult.Acquired(new Lease(this, key)) : WriteLeaseResult.Busy());
    }

    private sealed class Lease(InProcessWriteLease owner, (string StoreId, string CollectionId) key) : IAsyncDisposable
    {
        private int _released;

        public ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
            {
                owner._held.TryRemove(key, out _);
            }
            return ValueTask.CompletedTask;
        }
    }
}

/// <summary>Ends a run whose collection another run writes to: <see cref="IndexRunner"/> records it as cancelled.</summary>
internal sealed class WriteLeaseBusyException(EngineMessage message)
    : InvalidOperationException(message.EnglishText), IEngineMessageException
{
    /// <summary>The message with its stable code.</summary>
    public EngineMessage EngineMessage { get; } = message;
}
