// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Events;
using ContextIndex.Engine.Indexing;
using ContextIndex.Engine.Storage;
using ContextIndex.Engine.Testing;
using ContextIndex.Engine.Vectors;

namespace ContextIndex.Engine.Tests;

/// <summary>RebuildRequired, IndexReset and StoreFeatureUnavailable are raised when they should be.</summary>
public sealed class EngineEventTests
{
    private static readonly Guid Source = Guid.Parse("7e1c4a2b-5d3f-4b6a-9c8e-0f1a2b3c4d01");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_new_store_gets_the_engine_format_and_raises_nothing()
    {
        var storage = new InMemoryStorage();
        var events = new RecordingEventSink();
        await using (var store = new InMemoryIndexStore(storage))
        {
            var result = await EngineStoreOpener.OpenAsync(store, events: events, cancellationToken: Ct);
            Assert.False(result.RebuildRequired);
            Assert.Equal(EngineFormat.Current, result.Info.FormatFingerprint);
            Assert.Equal(EngineFormat.Current, await store.GetFormatFingerprintAsync(Ct));
        }
        await using (var reopened = new InMemoryIndexStore(storage))
        {
            Assert.False((await EngineStoreOpener.OpenAsync(reopened, events: events, cancellationToken: Ct)).RebuildRequired);
        }
        Assert.Empty(events.Events);
    }

    [Fact]
    public async Task Another_stored_format_raises_RebuildRequired_and_changes_nothing()
    {
        var storage = new InMemoryStorage();
        await using (var old = new InMemoryIndexStore(storage))
        {
            await EngineStoreOpener.OpenAsync(old, new EngineStoreOpenOptions { EngineFormat = "older-format" }, cancellationToken: Ct);
            await old.UpsertDocumentsAsync([Document("a")], Ct);
        }
        var events = new RecordingEventSink();
        await using var store = new InMemoryIndexStore(storage);
        var result = await EngineStoreOpener.OpenAsync(store, events: events, cancellationToken: Ct);
        Assert.True(result.RebuildRequired);
        Assert.Equal(
            new RebuildRequired(EngineFormat.Current, HasStoredFormat: true) { InstanceId = result.Info.InstanceId }, Assert.Single(events.Events));
        Assert.Equal("older-format", await store.GetFormatFingerprintAsync(Ct));
        Assert.NotNull(await store.FindDocumentAsync("c", Source, "a", Ct));
    }

    [Fact]
    public async Task A_read_only_store_without_a_format_raises_RebuildRequired()
    {
        var storage = new InMemoryStorage();
        await using (var writer = new InMemoryIndexStore(storage))
        {
            await writer.OpenAsync(cancellationToken: Ct);
        }
        var events = new RecordingEventSink();
        await using var store = new InMemoryIndexStore(storage);
        var result = await EngineStoreOpener.OpenAsync(
            store, new EngineStoreOpenOptions { Mode = StoreOpenMode.ReadOnly }, events, Ct);
        Assert.True(result.RebuildRequired);
        Assert.Equal(
            new RebuildRequired(EngineFormat.Current, HasStoredFormat: false) { InstanceId = result.Info.InstanceId }, Assert.Single(events.Events));
        Assert.Null(await store.GetFormatFingerprintAsync(Ct));
    }

    [Fact]
    public async Task A_reset_store_raises_IndexReset_through_a_decorator_too()
    {
        var events = new RecordingEventSink();
        await using var store = new CallCountingIndexStore(new ResettingStore());
        var result = await EngineStoreOpener.OpenAsync(store, events: events, cancellationToken: Ct);
        Assert.True(result.Info.WasReset);
        Assert.False(result.RebuildRequired);
        Assert.Equal(
            new IndexReset(7) { InstanceId = result.Info.InstanceId, PreviousInstanceId = result.Info.PreviousInstanceId },
            Assert.Single(events.Events));
        Assert.NotNull(result.Info.InstanceId);
    }

    [Fact]
    public async Task A_vector_index_reports_each_unavailable_feature_once_per_store_and_sink()
    {
        var events = new RecordingEventSink();
        await using var store = new LimitedStore(StoreCapabilities.Defaults with
        {
            VectorRead = CapabilityLevel.NotSupported,
            Generation = CapabilityLevel.NotSupported,
        });
        await store.OpenAsync(cancellationToken: Ct);
        var options = new InMemoryVectorIndexOptions { Events = events };
        using (var first = new InMemoryVectorIndex(store, "c", "m", options))
        using (var second = new InMemoryVectorIndex(store, "c", "m", options))
        {
            await first.SearchAsync(new float[] { 1, 0 }, 3, cancellationToken: Ct);
            await first.SearchAsync(new float[] { 1, 0 }, 3, cancellationToken: Ct);
            await second.SearchAsync(new float[] { 1, 0 }, 3, cancellationToken: Ct);
        }
        Assert.Equal(
            [StoreFeature.VectorRead, StoreFeature.Generation],
            events.OfType<StoreFeatureUnavailable>().Select(e => e.Feature));
        Assert.All(events.OfType<StoreFeatureUnavailable>(), e => Assert.Equal(CapabilityLevel.NotSupported, e.Level));

        await using var supported = new InMemoryIndexStore();
        await supported.OpenAsync(cancellationToken: Ct);
        var quiet = new RecordingEventSink();
        using var index = new InMemoryVectorIndex(supported, "c", "m", new InMemoryVectorIndexOptions { Events = quiet });
        await index.SearchAsync(new float[] { 1, 0 }, 3, cancellationToken: Ct);
        Assert.Empty(quiet.Events);
    }

    [Fact]
    public async Task A_sync_reports_a_sweep_that_cannot_remove_documents_but_not_the_delete_fallback()
    {
        var noOp = new RecordingEventSink();
        await using (var store = new LimitedStore(StoreCapabilities.Defaults with { Sweep = CapabilityLevel.NoOp }))
        {
            await store.OpenAsync(cancellationToken: Ct);
            await SyncAsync(store, noOp, "a");
            await SyncAsync(store, noOp, "b");
        }
        Assert.Equal(new StoreFeatureUnavailable(StoreFeature.Sweep, CapabilityLevel.NoOp), Assert.Single(noOp.Events));

        var fallback = new RecordingEventSink();
        await using (var store = new LimitedStore(StoreCapabilities.Defaults with { Sweep = CapabilityLevel.NotSupported }))
        {
            await store.OpenAsync(cancellationToken: Ct);
            await SyncAsync(store, fallback, "a");
            Assert.Equal(1, (await SyncAsync(store, fallback, "b")).Removed);
        }
        Assert.Empty(fallback.Events);
    }

    private static async ValueTask<SyncResult> SyncAsync(IndexStoreBase store, IEngineEventSink events, params string[] keys) =>
        await SourceSynchronizer.SyncAsync(store, "c", Source, Items(keys),
            (item, _) => ValueTask.FromResult(new ExtractedDocument(DocumentKind.Text, item.Key, [new DocumentChunk(0, item.Key)])),
            new SyncOptions { Events = events },
            Ct);

    private static async IAsyncEnumerable<SourceItem> Items(string[] keys)
    {
        foreach (var key in keys)
        {
            await Task.Yield();
            yield return new SourceItem(key, "t");
        }
    }

    private static IndexDocument Document(string key) => new()
    {
        CollectionId = "c",
        SourceId = Source,
        Key = key,
        Kind = DocumentKind.Text,
        ContentHash = ContentHash.Compute(key),
        Chunks = [new DocumentChunk(0, key)],
    };

    [Fact]
    public async Task UseStore_passes_its_upgrade_policy_to_the_store()
    {
        // A fresh store has no schema to create: NoUpgrades correctly refuses it, proof the policy reached the store.
        var recording = new PolicyRecordingStore();
        await Assert.ThrowsAsync<StoreUnavailableException>(
            async () => await EngineBuilder.Create().UseStore(recording, policy: StoreUpgradePolicy.NoUpgrades).OpenAsync(Ct));
        Assert.Equal(StoreUpgradePolicy.NoUpgrades, recording.Opened);

        var defaulted = new PolicyRecordingStore();
        await using var withDefault = await EngineBuilder.Create().UseStore(defaulted).OpenAsync(Ct);
        Assert.Equal(StoreUpgradePolicy.AllowUpgrades, defaulted.Opened);
    }

    /// <summary>Remembers the policy its last open was called with.</summary>
    private sealed class PolicyRecordingStore : InMemoryIndexStore
    {
        public StoreUpgradePolicy Opened { get; private set; }

        protected override ValueTask<StoreInfo> OpenCoreAsync(StoreOpenMode mode, StoreUpgradePolicy policy, CancellationToken cancellationToken)
        {
            Opened = policy;
            return base.OpenCoreAsync(mode, policy, cancellationToken);
        }
    }

    /// <summary>The in-memory store declaring other capability levels (the members still run the defaults where callable).</summary>
    private sealed class LimitedStore(StoreCapabilities capabilities) : InMemoryIndexStore
    {
        public override StoreCapabilities Capabilities => capabilities;
    }

    /// <summary>A store whose open reports that it discarded an outdated schema.</summary>
    private sealed class ResettingStore : InMemoryIndexStore
    {
        protected override async ValueTask<StoreInfo> OpenCoreAsync(
            StoreOpenMode mode, StoreUpgradePolicy policy, CancellationToken cancellationToken) =>
            await base.OpenCoreAsync(mode, policy, cancellationToken) with { SchemaVersion = 7, WasReset = true };
    }
}
