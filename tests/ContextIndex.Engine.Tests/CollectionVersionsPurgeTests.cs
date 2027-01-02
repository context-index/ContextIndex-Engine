// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Indexing;
using ContextIndex.Engine.Rebuilding;
using ContextIndex.Engine.Storage;
using ContextIndex.Engine.Testing;

namespace ContextIndex.Engine.Tests;

/// <summary>The additive, explicit purge of a collection's version-tracking record (<see cref="CollectionVersions"/>).</summary>
public sealed class CollectionVersionsPurgeTests : StoreTestBase<InMemoryStoreFactory>
{
    [Fact]
    public async Task PurgeAsync_deletes_the_previous_and_obsolete_versions_but_never_the_live_one()
    {
        var store = await OpenStoreAsync();
        await WriteAsync(store, Doc("p", ["previous content"], collectionId: "previous-id"));
        await WriteAsync(store, Doc("o", ["obsolete content"], collectionId: "obsolete-id"));
        await WriteAsync(store, Doc("l", ["live content"], collectionId: "live-id"));
        var versions = new CollectionVersions(new CollectionVersion("live-id", null))
        {
            Previous = new CollectionVersion("previous-id", null),
            Obsolete = ["obsolete-id"],
            LastNumber = 2,
        };
        await versions.WriteAsync(store, CollectionA, Ct);

        await CollectionVersions.PurgeAsync(store, CollectionA, Ct);

        Assert.Null(await store.GetMetaAsync(IndexStoreBase.CollectionVersionsMetaKey(CollectionA), Ct));
        Assert.Empty(await ListAllAsync(store, new DocumentListQuery("previous-id")));
        Assert.Empty(await ListAllAsync(store, new DocumentListQuery("obsolete-id")));
        // The live version is this method's caller's job (RemoveCollectionAsync deletes it before purging); PurgeAsync leaves it alone.
        Assert.Single(await ListAllAsync(store, new DocumentListQuery("live-id")));
    }

    [Fact]
    public async Task PurgeAsync_without_a_recorded_version_only_clears_the_meta_key()
    {
        var store = await OpenStoreAsync();
        await CollectionVersions.PurgeAsync(store, CollectionA, Ct);
        Assert.Null(await store.GetMetaAsync(IndexStoreBase.CollectionVersionsMetaKey(CollectionA), Ct));
    }

    [Fact]
    public async Task RemoveCollectionAsync_with_purgeVersions_also_deletes_the_previous_version_and_resets_the_counter()
    {
        var rawStore = Factory.Create("main");
        await rawStore.OpenAsync(cancellationToken: Ct);
        await WriteAsync(rawStore, Doc("p", ["previous content"], collectionId: "previous-id"));
        var versions = new CollectionVersions(new CollectionVersion(CollectionA, null))
        {
            Previous = new CollectionVersion("previous-id", null),
            LastNumber = 1,
        };
        await versions.WriteAsync(rawStore, CollectionA, Ct);
        await rawStore.DisposeAsync();

        await using var engine = await EngineBuilder.Create().UseStore(Factory.Create("main")).OpenAsync(Ct);
        engine.SetCollection(new CollectionSpec(CollectionA, [ConnectorSource.Create(SourceA, new ScriptedConnector())]));

        await engine.RemoveCollectionAsync(CollectionA, cancellationToken: Ct, purgeVersions: true);

        var store = await OpenStoreAsync();
        Assert.Null(await store.GetMetaAsync(IndexStoreBase.CollectionVersionsMetaKey(CollectionA), Ct));
        Assert.Empty(await ListAllAsync(store, new DocumentListQuery("previous-id")));
    }

    [Fact]
    public async Task RemoveCollectionAsync_without_purgeVersions_keeps_the_write_counter_recorded()
    {
        await using var engine = await EngineBuilder.Create().UseStore(Factory.Create("main")).OpenAsync(Ct);
        var connector = new ScriptedConnector();
        connector.Set("a", "alpha");
        engine.SetCollection(new CollectionSpec(CollectionA, [ConnectorSource.Create(SourceA, connector)]));
        await engine.SyncAsync(CollectionA, cancellationToken: Ct);
        var store = await OpenStoreAsync();
        var kept = new CollectionVersions(new CollectionVersion(CollectionA, null)) { LastNumber = 5 };
        await kept.WriteAsync(store, CollectionA, Ct);

        await engine.RemoveCollectionAsync(CollectionA, cancellationToken: Ct);

        Assert.Equal(5, (await CollectionVersions.ReadAsync(store, CollectionA, Ct))?.LastNumber);
    }
}
