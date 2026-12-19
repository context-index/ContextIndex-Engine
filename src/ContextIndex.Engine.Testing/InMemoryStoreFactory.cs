// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Storage;

namespace ContextIndex.Engine.Testing;

/// <summary>Creates <see cref="InMemoryIndexStore"/>s; the same storage name shares one <see cref="InMemoryStorage"/>.</summary>
public sealed class InMemoryStoreFactory : IStoreFactory
{
    private readonly Dictionary<string, InMemoryStorage> _storages = new(StringComparer.Ordinal);

    public IndexStoreBase Create(string storage)
    {
        if (!_storages.TryGetValue(storage, out var shared))
        {
            _storages[storage] = shared = new InMemoryStorage();
        }
        return new InMemoryIndexStore(shared);
    }

    public ValueTask<bool> MarkSchemaOutdatedAsync(string storage, CancellationToken cancellationToken)
    {
        _storages[storage].MarkSchemaOutdated();
        return ValueTask.FromResult(true);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
