// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Indexing;
using ContextIndex.Engine.Storage;
using ContextIndex.Engine.Testing;

namespace ContextIndex.Engine.Tests;

/// <summary>The entry-point rules of <see cref="IndexStoreBase"/>: validation before the store, generation, capability gating.</summary>
public sealed class IndexStoreBaseTests
{
    private static readonly Guid Source = Guid.Parse("4b0d3f5e-7c41-4e4b-9b1a-6a1d1f3e2c01");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [MemberData(nameof(KeyVectors.InvalidNames), MemberType = typeof(KeyVectors))]
    public async Task Invalid_keys_never_reach_the_store(string name)
    {
        var (key, code) = KeyVectors.Invalid[name];
        await using var store = await OpenAsync(new SpyStore());
        var result = await store.UpsertDocumentsAsync([Document(key)], Ct);
        Assert.Equal(code, Assert.Single(result.Rejected).Reason.Code);
        Assert.Equal(0, store.UpsertCalls);
        await Assert.ThrowsAsync<EngineValidationException>(async () => await store.FindDocumentAsync("c", Source, key, Ct));
        await Assert.ThrowsAsync<EngineValidationException>(async () => await store.DeleteDocumentsAsync("c", Source, [key], Ct));
        await Assert.ThrowsAsync<EngineValidationException>(async () =>
            await store.UpdateRevisionsAsync("c", [new RevisionUpdate(Source, key, null)], Ct));
        Assert.Equal(0, store.FindCalls);
        Assert.Equal(0, store.DeleteCalls);
    }

    [Fact]
    public async Task Valid_documents_of_a_mixed_batch_are_written_in_one_store_call()
    {
        await using var store = await OpenAsync(new SpyStore());
        var result = await store.UpsertDocumentsAsync([Document("a"), Document(""), Document("b")], Ct);
        Assert.Equal(2, result.Written);
        Assert.Equal(1, store.UpsertCalls);
    }

    [Fact]
    public async Task Emulated_generation_rises_in_meta_after_committed_writes_only()
    {
        await using var store = await OpenAsync(new InMemoryIndexStore());
        Assert.Equal(CapabilityLevel.Emulated, store.Capabilities.Generation);
        Assert.Equal(0, await store.GetGenerationAsync("c", Ct));
        await store.UpsertDocumentsAsync([Document("a")], Ct);
        Assert.Equal(1, await store.GetGenerationAsync("c", Ct));
        Assert.Equal("1", await store.GetMetaAsync(IndexStoreBase.GenerationMetaKeyPrefix + "c", Ct));
        await store.UpsertDocumentsAsync([Document("")], Ct);
        Assert.Equal(1, await store.GetGenerationAsync("c", Ct));
        await store.DeleteDocumentsAsync("c", Source, [], Ct);
        Assert.Equal(1, await store.GetGenerationAsync("c", Ct));
    }

    [Fact]
    public async Task Stores_opening_a_new_storage_together_agree_on_the_emulated_instance_id()
    {
        var storage = new InMemoryStorage();
        await using var first = new SlowIdStore(storage);
        await using var second = new InMemoryIndexStore(storage);
        var opening = first.OpenAsync(cancellationToken: Ct).AsTask();
        await first.Writing.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        // The first store has seen that there is no id and has not written one yet.
        var openingToo = second.OpenAsync(cancellationToken: Ct).AsTask();
        first.Proceed.SetResult();
        var id = (await opening).InstanceId;
        Assert.NotNull(id);
        Assert.Equal(id, (await openingToo).InstanceId);
        Assert.Equal(id, await second.GetMetaAsync(IndexStoreBase.InstanceIdMetaKey, Ct));
    }

    [Fact]
    public async Task NotSupported_features_throw_before_the_store_is_called()
    {
        var capabilities = StoreCapabilities.Defaults with
        {
            Sweep = CapabilityLevel.NotSupported,
            Statistics = CapabilityLevel.NotSupported,
            StreamedWrite = CapabilityLevel.NotSupported,
            Generation = CapabilityLevel.NotSupported,
        };
        await using var store = await OpenAsync(new SpyStore { Declared = capabilities });
        await Assert.ThrowsAsync<StoreFeatureNotSupportedException>(async () => await store.BeginRunAsync("c", Source, Ct));
        await Assert.ThrowsAsync<StoreFeatureNotSupportedException>(async () => await store.GetStatisticsAsync("c", Ct));
        await Assert.ThrowsAsync<StoreFeatureNotSupportedException>(async () => await store.GetGenerationAsync("c", Ct));
        await Assert.ThrowsAsync<StoreFeatureNotSupportedException>(async () =>
            await store.UpsertStreamedDocumentAsync(Document("s"), Chunks(), Ct));
        await Assert.ThrowsAsync<StoreFeatureNotSupportedException>(async () => await store.BeginReadSnapshotAsync("c", Ct));
        Assert.Equal(0, store.UpsertCalls);
        // Without generation, writes still work and nothing is written to meta.
        await store.UpsertDocumentsAsync([Document("a")], Ct);
        Assert.Null(await store.GetMetaAsync(IndexStoreBase.GenerationMetaKeyPrefix + "c", Ct));
    }

    [Fact]
    public async Task Synchroniser_deletes_missing_documents_when_sweep_is_not_supported_and_keeps_them_when_NoOp()
    {
        foreach (var (level, expectedRemoved) in new[] { (CapabilityLevel.NotSupported, 1), (CapabilityLevel.NoOp, 0) })
        {
            await using var store = await OpenAsync(new SpyStore { Declared = StoreCapabilities.Defaults with { Sweep = level } });
            await SyncAsync(store, "a", "b");
            var result = await SyncAsync(store, "a");
            Assert.Equal(expectedRemoved, result.Removed);
        }
    }

    [Fact]
    public async Task Synchroniser_rejects_invalid_and_duplicate_keys_without_extracting_them()
    {
        await using var store = await OpenAsync(new InMemoryIndexStore());
        var extracted = new List<string>();
        var result = await SourceSynchronizer.SyncAsync(store, "c", Source, Items(("a", null), ("a\0", null), ("a", null), ("b", "t")),
            (item, _) =>
            {
                extracted.Add(item.Key);
                return ValueTask.FromResult(new ExtractedDocument(DocumentKind.Text, item.Key, [new DocumentChunk(0, item.Key)]));
            }, cancellationToken: Ct);
        Assert.Equal(["a", "b"], extracted);
        Assert.Equal([EngineMessageCodes.KeyInvalid, EngineMessageCodes.DuplicateKeyInBatch], result.Rejected.Select(r => r.Reason.Code));
        Assert.Equal(2, result.Reindexed);
    }

    [Fact]
    public async Task Open_twice_and_use_after_dispose_fail()
    {
        var store = await OpenAsync(new InMemoryIndexStore());
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await store.OpenAsync(cancellationToken: Ct));
        await store.DisposeAsync();
        await store.DisposeAsync();
        await Assert.ThrowsAsync<ObjectDisposedException>(async () => await store.GetMetaAsync("k", Ct));
    }

    [Fact]
    public async Task Read_only_open_never_creates_a_schema()
    {
        var storage = new InMemoryStorage();
        await using var store = new InMemoryIndexStore(storage);
        await Assert.ThrowsAsync<StoreUnavailableException>(async () =>
            await store.OpenAsync(StoreOpenMode.ReadOnly, StoreUpgradePolicy.AllowUpgrades, Ct));
        Assert.False(store.IsOpen);
        Assert.False(storage.HasSchema);
    }

    [Fact]
    public async Task Emulated_sweep_rejects_a_run_of_another_store()
    {
        await using var first = await OpenAsync(new InMemoryIndexStore());
        await using var second = await OpenAsync(new InMemoryIndexStore());
        var run = await first.BeginRunAsync("c", Source, Ct);
        await Assert.ThrowsAsync<ArgumentException>(async () => await second.RemoveUnseenAsync(run, Ct));
    }

    [Fact]
    public void Construction_never_touches_capabilities_or_storage()
    {
        var store = new SpyStore { Declared = StoreCapabilities.Defaults with { Graph = CapabilityLevel.NotSupported } };
        Assert.False(store.IsOpen);
        Assert.Null(store.OpenMode);
    }

    private static async Task<T> OpenAsync<T>(T store)
        where T : IndexStoreBase
    {
        await store.OpenAsync(StoreOpenMode.ReadWrite, StoreUpgradePolicy.AllowUpgrades, Ct);
        return store;
    }

    private static IndexDocument Document(string key) => new()
    {
        CollectionId = "c",
        SourceId = Source,
        Key = key,
        Kind = DocumentKind.Text,
        ContentHash = ContentHash.Compute(key),
        Chunks = [new DocumentChunk(0, "text")],
    };

    private static async ValueTask<SyncResult> SyncAsync(IndexStoreBase store, params string[] keys) =>
        await SourceSynchronizer.SyncAsync(store, "c", Source, Items([.. keys.Select(k => (k, (string?)"t"))]),
            (item, _) => ValueTask.FromResult(new ExtractedDocument(DocumentKind.Text, item.Key, [new DocumentChunk(0, item.Key)])),
            cancellationToken: Ct);

    private static async IAsyncEnumerable<SourceItem> Items(params (string Key, string? Token)[] items)
    {
        foreach (var (key, token) in items)
        {
            await Task.Yield();
            yield return new SourceItem(key, token);
        }
    }

    private static async IAsyncEnumerable<DocumentChunk> Chunks()
    {
        await Task.Yield();
        yield return new DocumentChunk(0, "x");
    }

    /// <summary>The in-memory store with call counters and configurable declared capabilities.</summary>
    private sealed class SpyStore : InMemoryIndexStore
    {
        public StoreCapabilities Declared { get; init; } = StoreCapabilities.Defaults;

        public override StoreCapabilities Capabilities => Declared;

        public int UpsertCalls { get; private set; }

        public int FindCalls { get; private set; }

        public int DeleteCalls { get; private set; }

        protected override ValueTask UpsertDocumentsCoreAsync(IReadOnlyList<IndexDocument> documents, CancellationToken cancellationToken)
        {
            UpsertCalls++;
            return base.UpsertDocumentsCoreAsync(documents, cancellationToken);
        }

        protected override ValueTask<StoredDocument?> FindDocumentCoreAsync(
            string collectionId, Guid sourceId, string key, CancellationToken cancellationToken)
        {
            FindCalls++;
            return base.FindDocumentCoreAsync(collectionId, sourceId, key, cancellationToken);
        }

        protected override ValueTask<int> DeleteDocumentsCoreAsync(
            string collectionId, Guid sourceId, IReadOnlyCollection<string> keys, CancellationToken cancellationToken)
        {
            DeleteCalls++;
            return base.DeleteDocumentsCoreAsync(collectionId, sourceId, keys, cancellationToken);
        }
    }

    /// <summary>Stops before it writes its new instance id.</summary>
    private sealed class SlowIdStore(InMemoryStorage storage) : InMemoryIndexStore(storage)
    {
        public TaskCompletionSource Writing { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Proceed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async ValueTask SetMetaCoreAsync(string key, string? value, CancellationToken cancellationToken)
        {
            if (key == InstanceIdMetaKey)
            {
                Writing.TrySetResult();
                await Proceed.Task.WaitAsync(cancellationToken);
            }
            await base.SetMetaCoreAsync(key, value, cancellationToken);
        }
    }
}
