// Copyright (c) 2026 Husam Ebish. All rights reserved. Licence terms to be added before the repository becomes public.

using ContextIndex.Engine.Storage;
using ContextIndex.Engine.Testing;

namespace ContextIndex.Engine.Tests;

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

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

/// <summary>REQUIRED contract tests against the store that runs every optional feature on the engine-shipped defaults.</summary>
public sealed class InMemoryStoreRequiredContractTests : RequiredStoreContractTests<InMemoryStoreFactory>;

/// <summary>OPTIONAL contract tests against the defaults: Emulated, NoOp and NotSupported paths.</summary>
public sealed class InMemoryStoreOptionalContractTests : OptionalStoreContractTests<InMemoryStoreFactory>;

/// <summary>Creates <see cref="CallCountingIndexStore"/> decorators over in-memory stores (decorator contract coverage).</summary>
public sealed class DecoratedInMemoryStoreFactory : IStoreFactory
{
    private readonly InMemoryStoreFactory _inner = new();

    public IndexStoreBase Create(string storage) => new CallCountingIndexStore(_inner.Create(storage));

    public ValueTask DisposeAsync() => _inner.DisposeAsync();
}

/// <summary>REQUIRED contract tests through a decorator over the in-memory store.</summary>
public sealed class DecoratedInMemoryStoreRequiredContractTests : RequiredStoreContractTests<DecoratedInMemoryStoreFactory>;

/// <summary>OPTIONAL contract tests through a decorator over the in-memory store.</summary>
public sealed class DecoratedInMemoryStoreOptionalContractTests : OptionalStoreContractTests<DecoratedInMemoryStoreFactory>;
