// Copyright (c) 2026 Husam Ebish. All rights reserved. Licence terms to be added before the repository becomes public.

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
