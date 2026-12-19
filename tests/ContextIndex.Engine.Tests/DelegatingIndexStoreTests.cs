// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Storage;
using ContextIndex.Engine.Testing;

namespace ContextIndex.Engine.Tests;

/// <summary><see cref="DelegatingIndexStore"/>: forwards every member, applies the entry-point rules once (design 3.3).</summary>
public sealed class DelegatingIndexStoreTests
{
    private static readonly Guid Source = Guid.Parse("6c2b8f0e-1d3a-4f5b-8e7c-9a0b1c2d3e01");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void The_decorator_base_forwards_every_member_of_the_store_contract() =>
        Assert.Empty(StoreCapabilityChecks.MissingOverrides(typeof(DelegatingIndexStore)));

    [Fact]
    public async Task Capabilities_and_open_state_come_from_the_inner_store()
    {
        var inner = new InMemoryIndexStore();
        await using var store = new CallCountingIndexStore(inner);
        Assert.Same(inner.Capabilities, store.Capabilities);
        Assert.Same(inner, store.Inner);
        await Assert.ThrowsAsync<StoreUnavailableException>(async () =>
            await store.OpenAsync(StoreOpenMode.ReadOnly, StoreUpgradePolicy.NoUpgrades, Ct));
        Assert.False(store.IsOpen);
        await store.OpenAsync(cancellationToken: Ct);
        Assert.True(inner.IsOpen);
        Assert.Equal(StoreOpenMode.ReadWrite, inner.OpenMode);
    }

    [Fact]
    public async Task Invalid_input_is_rejected_once_by_the_decorator_and_never_reaches_the_inner_store()
    {
        var inner = new InMemoryIndexStore();
        await using var store = new CallCountingIndexStore(inner);
        await store.OpenAsync(cancellationToken: Ct);
        var result = await store.UpsertDocumentsAsync([Document("a"), Document("")], Ct);
        Assert.Equal(1, result.Written);
        Assert.Equal(EngineMessageCodes.KeyInvalid, Assert.Single(result.Rejected).Reason.Code);
        Assert.Equal(1, store.CallsOf("UpsertDocumentsCoreAsync"));
        await Assert.ThrowsAsync<EngineValidationException>(async () => await store.FindDocumentAsync("c", Source, "a\0", Ct));
        Assert.Equal(0, store.CallsOf("FindDocumentCoreAsync"));
        Assert.NotNull(await store.FindDocumentAsync("c", Source, "a", Ct));
        Assert.Equal(1, store.CallsOf("FindDocumentCoreAsync"));
    }

    [Fact]
    public async Task The_emulated_generation_rises_exactly_once_per_committed_write()
    {
        var inner = new InMemoryIndexStore();
        await using var store = new CallCountingIndexStore(inner);
        await store.OpenAsync(cancellationToken: Ct);
        Assert.Equal(CapabilityLevel.Emulated, store.Capabilities.Generation);
        await store.UpsertDocumentsAsync([Document("a")], Ct);
        await store.UpsertDocumentsAsync([Document("b")], Ct);
        await store.DeleteDocumentsAsync("c", Source, ["a"], Ct);
        Assert.Equal(3, await store.GetGenerationAsync("c", Ct));
        Assert.Equal(3, await inner.GetGenerationAsync("c", Ct));
        Assert.Equal(3, store.CallsOf("SetMetaCoreAsync"));
    }

    [Fact]
    public async Task A_read_only_decorator_rejects_writes_before_the_inner_store()
    {
        var storage = new InMemoryStorage();
        await using (var writer = new InMemoryIndexStore(storage))
        {
            await writer.OpenAsync(cancellationToken: Ct);
            await writer.UpsertDocumentsAsync([Document("a")], Ct);
        }
        await using var store = new CallCountingIndexStore(new InMemoryIndexStore(storage));
        await store.OpenAsync(StoreOpenMode.ReadOnly, cancellationToken: Ct);
        await Assert.ThrowsAsync<StoreReadOnlyException>(async () => await store.UpsertDocumentsAsync([Document("b")], Ct));
        await Assert.ThrowsAsync<StoreReadOnlyException>(async () => await store.DeleteDocumentsAsync("c", Source, ["a"], Ct));
        Assert.Equal(0, store.CallsOf("UpsertDocumentsCoreAsync"));
        Assert.Equal(0, store.CallsOf("DeleteDocumentsCoreAsync"));
        Assert.NotNull(await store.FindDocumentAsync("c", Source, "a", Ct));
    }

    [Fact]
    public async Task Decorators_chain_and_dispose_the_inner_store_unless_told_otherwise()
    {
        var innermost = new InMemoryIndexStore();
        var middle = new CallCountingIndexStore(innermost);
        var outer = new CallCountingIndexStore(middle);
        Assert.Same(innermost, outer.Innermost);
        await outer.OpenAsync(cancellationToken: Ct);
        await outer.UpsertDocumentsAsync([Document("a")], Ct);
        Assert.Equal(1, middle.CallsOf("UpsertDocumentsCoreAsync"));
        await outer.DisposeAsync();
        await Assert.ThrowsAsync<ObjectDisposedException>(async () => await innermost.FindDocumentAsync("c", Source, "a", Ct));

        var kept = new InMemoryIndexStore();
        await using (var decorator = new CallCountingIndexStore(kept, leaveInnerOpen: true))
        {
            await decorator.OpenAsync(cancellationToken: Ct);
        }
        Assert.Null(await kept.FindDocumentAsync("c", Source, "a", Ct));
        await kept.DisposeAsync();
    }

    [Fact]
    public async Task The_reader_of_an_emulated_snapshot_is_the_outermost_decorator()
    {
        await using var store = new CallCountingIndexStore(new CallCountingIndexStore(new InMemoryIndexStore()));
        await store.OpenAsync(cancellationToken: Ct);
        await store.UpsertDocumentsAsync([Document("a")], Ct);
        await using var snapshot = await store.BeginReadSnapshotAsync("c", Ct);
        Assert.Same(store, snapshot.Reader);
        Assert.NotNull(await snapshot.Reader.FindDocumentAsync("c", Source, "a", Ct));
        Assert.Equal(1, store.CallsOf("FindDocumentCoreAsync"));
        Assert.True(await snapshot.IsCurrentAsync(Ct));
        await store.UpsertDocumentsAsync([Document("b")], Ct);
        Assert.False(await snapshot.IsCurrentAsync(Ct));
    }

    [Fact]
    public async Task An_emulated_sweep_started_through_the_decorator_runs_on_the_inner_store()
    {
        await using var store = new CallCountingIndexStore(new InMemoryIndexStore());
        await store.OpenAsync(cancellationToken: Ct);
        await store.UpsertDocumentsAsync([Document("a"), Document("b")], Ct);
        var run = await store.BeginRunAsync("c", Source, Ct);
        await store.MarkSeenAsync(run, ["a"], Ct);
        Assert.Equal(1, await store.RemoveUnseenAsync(run, Ct));
        Assert.Null(await store.FindDocumentAsync("c", Source, "b", Ct));
    }

    private static IndexDocument Document(string key) => new()
    {
        CollectionId = "c",
        SourceId = Source,
        Key = key,
        Kind = DocumentKind.Text,
        ContentHash = ContentHash.Compute(key),
        Chunks = [new DocumentChunk(0, "text " + key)],
    };
}
