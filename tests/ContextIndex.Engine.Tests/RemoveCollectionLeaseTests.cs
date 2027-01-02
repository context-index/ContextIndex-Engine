// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Events;
using ContextIndex.Engine.Indexing;
using ContextIndex.Engine.Runs;
using ContextIndex.Engine.Testing;

namespace ContextIndex.Engine.Tests;

/// <summary>
/// RemoveCollectionAsync holds the collection's write lease from before it resolves the stored id to after it deletes (and purges,
/// when asked), the same as ConfirmRebuildAsync and RevertRebuildAsync: a run that writes to the collection must never race it.
/// </summary>
public sealed class RemoveCollectionLeaseTests : StoreTestBase<InMemoryStoreFactory>
{
    [Fact]
    public async Task A_sync_run_holding_the_lease_makes_RemoveCollectionAsync_fail_with_IndexingElsewhere_instead_of_racing_it()
    {
        await using var engine = await EngineBuilder.Create().UseStore(Factory.Create("main")).OpenAsync(Ct);
        var connector = new ScriptedConnector();
        connector.Set("a", "alpha");
        engine.SetCollection(new CollectionSpec(CollectionA, [ConnectorSource.Create(SourceA, connector)]));
        var holding = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        connector.BeforeRead = _ =>
        {
            holding.TrySetResult();
            release.Task.GetAwaiter().GetResult();
        };

        var sync = engine.SyncAsync(CollectionA, cancellationToken: Ct).AsTask();
        await holding.Task.WaitAsync(Ct);
        try
        {
            var busy = await Assert.ThrowsAnyAsync<InvalidOperationException>(
                async () => await engine.RemoveCollectionAsync(CollectionA, cancellationToken: Ct));
            Assert.Equal(EngineMessageCodes.IndexingElsewhere, ((IEngineMessageException)busy).ErrorCode);
            // Still set: a write lease conflict never half-removes the collection.
            Assert.Contains(CollectionA, engine.Collections.Select(c => c.Id));
        }
        finally
        {
            release.SetResult();
        }
        Assert.Equal(IndexRunState.Completed, (await sync).Run.State);

        // Free of the lease, the same call now succeeds normally.
        await engine.RemoveCollectionAsync(CollectionA, cancellationToken: Ct);
        Assert.DoesNotContain(CollectionA, engine.Collections.Select(c => c.Id));
    }
}
