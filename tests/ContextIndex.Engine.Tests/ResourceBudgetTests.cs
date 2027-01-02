// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Collections.Concurrent;
using ContextIndex.Engine.Embeddings;
using ContextIndex.Engine.Events;
using ContextIndex.Engine.Indexing;
using ContextIndex.Engine.Resources;
using ContextIndex.Engine.Runs;
using ContextIndex.Engine.Storage;
using ContextIndex.Engine.Testing;

namespace ContextIndex.Engine.Tests;

/// <summary>The resource budget in the index pipeline and the collection embedder.</summary>
public sealed class ResourceBudgetTests : StoreTestBase<InMemoryStoreFactory>
{
    private const int Documents = 10;

    /// <summary>A budget that records how it is asked and tells when a wait does not complete at once.</summary>
    private sealed class RecordingBudget(IResourceBudget inner) : IResourceBudget
    {
        private TaskCompletionSource _waiting = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public ConcurrentQueue<WorkKind> Asked { get; } = new();

        public ConcurrentQueue<WorkKind> Waits { get; } = new();

        /// <summary>Completes when a wait has started that does not complete at once.</summary>
        public Task Waiting => Volatile.Read(ref _waiting).Task;

        public void ResetWaiting() => Volatile.Write(ref _waiting, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));

        public ResourceLimits GetLimits(WorkKind kind)
        {
            Asked.Enqueue(kind);
            return inner.GetLimits(kind);
        }

        public ValueTask WaitAsync(WorkKind kind, CancellationToken cancellationToken = default)
        {
            Waits.Enqueue(kind);
            var wait = inner.WaitAsync(kind, cancellationToken);
            if (!wait.IsCompleted)
            {
                Volatile.Read(ref _waiting).TrySetResult();
            }
            return wait;
        }
    }

    /// <summary>Gives every text the same vector and records the calls.</summary>
    private sealed class FakeProvider : IEmbeddingProvider
    {
        public VectorSpace Space { get; } = new("m", "1", 2, EmbeddingPooling.Mean, EmbeddingNormalization.L2);

        public int MaxInputTokens => 512;

        public int PreferredBatchSize => 3;

        public ConcurrentQueue<string[]> Calls { get; } = new();

        public Action<int>? BeforeCall { get; set; }

        public ValueTask<IReadOnlyList<EmbeddingResult>> EmbedAsync(
            IReadOnlyList<string> inputs, EmbeddingPurpose purpose, CancellationToken cancellationToken)
        {
            BeforeCall?.Invoke(Calls.Count);
            Calls.Enqueue([.. inputs]);
            return ValueTask.FromResult<IReadOnlyList<EmbeddingResult>>([.. inputs.Select(_ => EmbeddingResult.Success(new float[] { 1, 0 }, 3))]);
        }
    }

    private static ScriptedConnector Connector(bool tokens = true)
    {
        var connector = new ScriptedConnector();
        for (var i = 0; i < Documents; i++)
        {
            connector.Set($"d{i:D2}.txt", $"Document {i} talks about topic {i}.\n\nA second paragraph of document {i}.", tokens ? "t1" : null);
        }
        return connector;
    }

    private static CollectionSpec Collection(ScriptedConnector connector) => new(CollectionA, [ConnectorSource.Create(SourceA, connector)]);

    private static async Task<string[]> KeysAsync(IndexStoreBase store) =>
        [.. (await store.GetDocumentStatesAsync(CollectionA, SourceA, Ct)).Select(state => state.Key).Order(StringComparer.Ordinal)];

    /// <summary>The batch is committed right after the wait has started, on the run's thread.</summary>
    private static async Task<string[]> KeysWhenAsync(IndexStoreBase store, int count)
    {
        var until = DateTime.UtcNow.AddSeconds(30);
        string[] keys;
        while ((keys = await KeysAsync(store)).Length < count && DateTime.UtcNow < until)
        {
            await Task.Delay(10, Ct);
        }
        return keys;
    }

    private async Task<(IndexStoreBase Store, EngineStoreOpenResult Opened)> OpenAsync(IndexStoreBase? store = null)
    {
        store ??= CreateStore();
        return (store, await EngineStoreOpener.OpenAsync(store, new EngineStoreOpenOptions(), null, Ct));
    }

    [Fact]
    public async Task The_default_budget_changes_nothing_in_results_and_calls()
    {
        async Task<(string Calls, string Result, string Passages, string Embedded, int Upserts)> RunAsync(IResourceBudget? budget, string storage)
        {
            var calls = new ConcurrentQueue<string>();
            var store = new FaultyStore(CreateStore(storage)) { Before = name => { calls.Enqueue(name); return Task.CompletedTask; } };
            var provider = new FakeProvider();
            var builder = EngineBuilder.Create().UseStore(store).UseEmbeddings(provider);
            if (budget is not null)
            {
                builder.UseResourceBudget(budget);
            }
            await using var engine = await builder.OpenAsync(Ct);
            var connector = Connector(tokens: false);
            engine.SetCollection(Collection(connector));
            var result = await engine.SyncAsync(CollectionA, cancellationToken: Ct);
            Assert.Equal(IndexRunState.Completed, result.Run.State);
            var documents = result.Sources[0].Documents;
            var passages = string.Join('|', (await store.GetPendingEmbeddingsPageAsync(CollectionA, "other", null, 1_000, Ct)).Items.Select(item => item.Text));
            return (
                string.Join('\n', calls),
                $"{documents.Extracted}/{documents.Reindexed}/{documents.Skipped}/{result.Embeddings!.Embedded}/{string.Join(',', connector.TakeReads())}",
                passages,
                string.Join(';', provider.Calls.Select(call => call.Length)),
                calls.Count(name => name == "Upsert"));
        }

        var without = await RunAsync(null, "without");
        var recording = new RecordingBudget(new ResourceBudget());
        var with = await RunAsync(recording, "with");
        var unlimited = await RunAsync(UnlimitedResourceBudget.Instance, "unlimited");

        Assert.Equal(without, with);
        Assert.Equal(without, unlimited);
        Assert.StartsWith("10/10/0/10/d00.txt,", without.Result, StringComparison.Ordinal);
        // The budget was asked: before the source and every document, and before every page of the embedder.
        Assert.Equal(1 + Documents, recording.Waits.Count(kind => kind == WorkKind.Indexing));
        Assert.True(recording.Waits.Count(kind => kind == WorkKind.Embedding) >= 4);
        Assert.Contains(WorkKind.Indexing, recording.Asked);
    }

    [Fact]
    public async Task A_paused_run_waits_before_its_first_document_and_goes_on_when_resumed()
    {
        var open = await OpenAsync();
        var budget = new ResourceBudget();
        var recording = new RecordingBudget(budget);
        var connector = Connector();
        var pipeline = new IndexPipeline(open.Store, open.Opened, new InMemoryRunJournal(), new IndexPipelineOptions { Budget = recording });
        budget.Pause(WorkKind.Indexing);
        Assert.True(budget.IsPaused(WorkKind.Indexing));

        var run = pipeline.RunAsync(CollectionA, [ConnectorSource.Create(SourceA, connector)], cancellationToken: Ct).AsTask();
        await recording.Waiting.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        Assert.False(run.IsCompleted);
        Assert.Empty(connector.TakeReads());
        Assert.Empty(await KeysAsync(open.Store));

        budget.Resume(WorkKind.Indexing);
        var result = await run.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        Assert.Equal(IndexRunState.Completed, result.Run.State);
        Assert.Equal(Documents, result.Sources[0].Documents.Reindexed);
        Assert.Equal(Documents, connector.TakeReads().Length);
    }

    [Fact]
    public async Task A_pause_in_a_run_commits_the_documents_read_so_far_and_the_run_goes_on_when_resumed()
    {
        var open = await OpenAsync();
        var budget = new ResourceBudget();
        var recording = new RecordingBudget(budget);
        var connector = Connector();
        connector.BeforeRead = key =>
        {
            if (key == "d03.txt")
            {
                budget.Pause(WorkKind.Indexing);
            }
        };
        var pipeline = new IndexPipeline(open.Store, open.Opened, new InMemoryRunJournal(), new IndexPipelineOptions { Budget = recording });

        var run = pipeline.RunAsync(CollectionA, [ConnectorSource.Create(SourceA, connector)], cancellationToken: Ct).AsTask();
        await recording.Waiting.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        // Within one batch of 64: without the pause nothing would be written yet.
        Assert.Equal(["d00.txt", "d01.txt", "d02.txt", "d03.txt"], await KeysWhenAsync(open.Store, 4));
        Assert.False(run.IsCompleted);
        Assert.Equal(4, connector.TakeReads().Length);

        budget.Resume(WorkKind.Indexing);
        var result = await run.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        Assert.Equal(IndexRunState.Completed, result.Run.State);
        Assert.Equal(Documents, (await KeysAsync(open.Store)).Length);
        Assert.Equal(Documents - 4, connector.TakeReads().Length);
    }

    [Fact]
    public async Task Cancelling_a_paused_run_keeps_the_committed_documents_and_the_next_run_goes_on_after_them()
    {
        var open = await OpenAsync();
        var budget = new ResourceBudget();
        var recording = new RecordingBudget(budget);
        // Without change tokens: the next run finds its place by the checkpoint.
        var connector = Connector(tokens: false);
        connector.BeforeRead = key =>
        {
            if (key == "d03.txt")
            {
                budget.Pause(WorkKind.Indexing);
            }
        };
        var journal = new InMemoryRunJournal();
        var pipeline = new IndexPipeline(open.Store, open.Opened, journal, new IndexPipelineOptions { Budget = recording });
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);

        var run = pipeline.RunAsync(CollectionA, [ConnectorSource.Create(SourceA, connector)], cancellationToken: cancel.Token).AsTask();
        await recording.Waiting.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        Assert.Equal(4, (await KeysWhenAsync(open.Store, 4)).Length);
        // The checkpoint is written after the batch.
        var until = DateTime.UtcNow.AddSeconds(30);
        while (await open.Store.GetMetaAsync(IndexStoreBase.RunCheckpointMetaKey(CollectionA, SourceA), Ct) is null && DateTime.UtcNow < until)
        {
            await Task.Delay(10, Ct);
        }
        await cancel.CancelAsync();
        var cancelled = await run.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        Assert.Equal(IndexRunState.Cancelled, cancelled.Run.State);
        Assert.Equal(["d00.txt", "d01.txt", "d02.txt", "d03.txt"], await KeysAsync(open.Store));
        Assert.Equal(4, connector.TakeReads().Length);

        connector.BeforeRead = null;
        budget.Resume(WorkKind.Indexing);
        var next = await pipeline.RunAsync(CollectionA, [ConnectorSource.Create(SourceA, connector)], cancellationToken: Ct);
        Assert.Equal(IndexRunState.Completed, next.Run.State);
        Assert.Equal(4, next.Sources[0].Documents.Resumed);
        Assert.Equal(["d04.txt", "d05.txt", "d06.txt", "d07.txt", "d08.txt", "d09.txt"], connector.TakeReads());
        Assert.Equal(Documents, (await KeysAsync(open.Store)).Length);
    }

    [Fact]
    public async Task A_memory_limit_of_indexing_writes_smaller_batches_with_the_same_result()
    {
        async Task<(int Upserts, string[] Keys)> RunAsync(ResourceLimits limits, string storage)
        {
            var upserts = 0;
            var store = new FaultyStore(CreateStore(storage))
            {
                Before = name =>
                {
                    upserts += name == "Upsert" ? 1 : 0;
                    return Task.CompletedTask;
                },
            };
            var open = await OpenAsync(store);
            var budget = new ResourceBudget();
            budget.SetLimits(WorkKind.Indexing, limits);
            var pipeline = new IndexPipeline(open.Store, open.Opened, new InMemoryRunJournal(), new IndexPipelineOptions { Budget = budget });
            var result = await pipeline.RunAsync(CollectionA, [ConnectorSource.Create(SourceA, Connector())], cancellationToken: Ct);
            Assert.Equal(IndexRunState.Completed, result.Run.State);
            return (upserts, await KeysAsync(open.Store));
        }

        var unlimited = await RunAsync(ResourceLimits.None, "unlimited");
        // Threads, GPU and priority do not change a run, which reads one document at a time.
        var others = await RunAsync(new ResourceLimits { MaxThreads = 1, AllowGpu = false, Background = true }, "others");
        // About 60 characters of passages per document, 2 bytes each: a batch is written after every second document.
        var limited = await RunAsync(new ResourceLimits { MaxMemoryBytes = 200 }, "limited");

        Assert.Equal(1, unlimited.Upserts);
        Assert.Equal(unlimited.Upserts, others.Upserts);
        Assert.Equal(unlimited.Keys, others.Keys);
        Assert.Equal(Documents, limited.Keys.Length);
        Assert.Equal(unlimited.Keys, limited.Keys);
        Assert.InRange(limited.Upserts, 4, Documents);
    }

    [Fact]
    public async Task The_embedder_waits_between_pages_and_a_cancelled_wait_keeps_the_stored_pages()
    {
        var open = await OpenAsync();
        var pipeline = new IndexPipeline(open.Store, open.Opened, new InMemoryRunJournal());
        Assert.Equal(IndexRunState.Completed, (await pipeline.RunAsync(CollectionA, [ConnectorSource.Create(SourceA, Connector())], cancellationToken: Ct)).Run.State);
        var budget = new ResourceBudget();
        var recording = new RecordingBudget(budget);
        var provider = new FakeProvider
        {
            BeforeCall = call =>
            {
                if (call == 0)
                {
                    budget.Pause(WorkKind.Embedding);
                }
            },
        };
        var embedder = new CollectionEmbedder(open.Store, provider, new CollectionEmbedderOptions { Budget = recording });
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);

        var run = embedder.RunAsync(CollectionA, cancellationToken: cancel.Token);
        await recording.Waiting.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        Assert.Single(provider.Calls);
        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run.WaitAsync(TimeSpan.FromSeconds(30), Ct));
        var pending = (await open.Store.GetPendingEmbeddingsPageAsync(CollectionA, provider.Space.Id, null, 1_000, Ct)).Items.Count;
        Assert.Equal(Documents - 3, pending);

        recording.ResetWaiting();
        var resumed = embedder.RunAsync(CollectionA, cancellationToken: Ct);
        await recording.Waiting.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        Assert.False(resumed.IsCompleted);
        budget.Resume(WorkKind.Embedding);
        var result = await resumed.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        Assert.Equal(Documents - 3, result.Embedded);
        Assert.Equal(1 + 3, provider.Calls.Count);
    }

    [Fact]
    public async Task A_rebuild_pauses_with_the_budget_of_the_engine()
    {
        var budget = new ResourceBudget();
        var recording = new RecordingBudget(budget);
        var provider = new FakeProvider();
        await using var engine = await EngineBuilder.Create().UseStore(CreateStore()).UseEmbeddings(provider).UseResourceBudget(recording).OpenAsync(Ct);
        engine.SetCollection(Collection(Connector()));
        Assert.Equal(IndexRunState.Completed, (await engine.SyncAsync(CollectionA, cancellationToken: Ct)).Run.State);

        budget.Pause(WorkKind.Embedding);
        recording.ResetWaiting();
        var rebuild = engine.RebuildAsync(CollectionA, cancellationToken: Ct).AsTask();
        await recording.Waiting.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        Assert.False(rebuild.IsCompleted);
        budget.Resume(WorkKind.Embedding);
        Assert.True((await rebuild.WaitAsync(TimeSpan.FromSeconds(30), Ct)).IsSwapped);
    }

    [Fact]
    public void The_limits_of_single_GPUs_are_checked_compared_and_kept_in_JSON()
    {
        var limits = new ResourceLimits { GpuId = "gpu-a", MaxGpuMemoryPercent = 40, GpuLimits = [new GpuLimit("gpu-a", 70), new GpuLimit("gpu-b", 0)] };
        Assert.Equal((70, 0, 40, 40), (
            limits.GetMaxGpuMemoryPercent("gpu-a"), limits.GetMaxGpuMemoryPercent("gpu-b"), limits.GetMaxGpuMemoryPercent("gpu-c"),
            limits.GetMaxGpuMemoryPercent(null)));
        Assert.Equal(100, ResourceLimits.None.GetMaxGpuMemoryPercent("gpu-a"));

        var same = limits with { GpuLimits = [.. limits.GpuLimits.Select(limit => limit with { })] };
        Assert.Equal((limits, limits.GetHashCode()), (same, same.GetHashCode()));
        Assert.Equal(limits, System.Text.Json.JsonSerializer.Deserialize<ResourceLimits>(System.Text.Json.JsonSerializer.Serialize(limits)));
        ResourceLimits[] others =
        [
            limits with { GpuId = null }, limits with { MaxGpuMemoryPercent = null }, limits with { GpuLimits = [] }, limits with { MaxThreads = 1 },
            limits with { GpuLimits = [new GpuLimit("gpu-a", 71), new GpuLimit("gpu-b", 0)] }, limits with { MaxMemoryBytes = 1 },
            limits with { AllowGpu = false }, limits with { AllowNpu = true }, limits with { Background = true },
            limits with { MaxGpuTimePercent = 30 }, limits with { MaxCpuTimePercent = 30 },
        ];
        Assert.All(others, other => Assert.NotEqual(limits, other));

        // The list of the caller is copied.
        var list = new List<GpuLimit> { new("gpu-a", 1) };
        var copied = new ResourceLimits { GpuLimits = list };
        list.Clear();
        Assert.Single(copied.GpuLimits);

        Assert.Throws<ArgumentOutOfRangeException>(() => new GpuLimit("gpu-a", 101));
        Assert.Throws<ArgumentOutOfRangeException>(() => new GpuLimit("gpu-a", 1) with { MaxMemoryPercent = -1 });
        Assert.Throws<ArgumentException>(() => new GpuLimit(" ", 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ResourceLimits { MaxGpuMemoryPercent = 101 });
        Assert.Throws<ArgumentException>(() => new ResourceLimits { GpuLimits = [new GpuLimit("gpu-a", 1), new GpuLimit("gpu-a", 2)] });
        Assert.Throws<ArgumentException>(() => new ResourceLimits { GpuLimits = [null!] });
    }

    [Fact]
    public void The_shares_of_the_computing_time_are_checked_compared_and_kept_in_JSON()
    {
        var limits = new ResourceLimits { MaxGpuTimePercent = 30, MaxCpuTimePercent = 60 };
        var same = limits with { };
        Assert.Equal((limits, limits.GetHashCode()), (same, same.GetHashCode()));
        Assert.NotEqual(limits, limits with { MaxGpuTimePercent = 60, MaxCpuTimePercent = 30 });
        Assert.Equal(limits, System.Text.Json.JsonSerializer.Deserialize<ResourceLimits>(System.Text.Json.JsonSerializer.Serialize(limits)));
        // JSON that was written before the members existed.
        Assert.Equal(ResourceLimits.None, System.Text.Json.JsonSerializer.Deserialize<ResourceLimits>("{}"));
        Assert.Equal((null, null), (ResourceLimits.None.MaxGpuTimePercent, ResourceLimits.None.MaxCpuTimePercent));
        foreach (var percent in new[] { -1, 0, 101 })
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => new ResourceLimits { MaxGpuTimePercent = percent });
            Assert.Throws<ArgumentOutOfRangeException>(() => new ResourceLimits { MaxCpuTimePercent = percent });
        }
    }

    [Fact]
    public async Task A_budget_pauses_and_limits_each_kind_on_its_own()
    {
        var budget = new ResourceBudget();
        Assert.Same(ResourceLimits.None, budget.GetLimits(WorkKind.Embedding));
        Assert.True(budget.WaitAsync(WorkKind.Indexing, Ct).IsCompletedSuccessfully);
        Assert.True(UnlimitedResourceBudget.Instance.WaitAsync(WorkKind.Indexing, Ct).IsCompletedSuccessfully);
        Assert.Same(ResourceLimits.None, UnlimitedResourceBudget.Instance.GetLimits(WorkKind.Chat));

        var limits = new ResourceLimits { MaxThreads = 2, MaxMemoryBytes = 1 << 20, AllowGpu = false, Background = true };
        budget.SetLimits(WorkKind.Embedding, limits);
        Assert.Equal(limits, budget.GetLimits(WorkKind.Embedding));
        Assert.Same(ResourceLimits.None, budget.GetLimits(WorkKind.Indexing));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ResourceLimits { MaxThreads = 0 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new ResourceLimits { MaxMemoryBytes = 0 });
        Assert.Throws<ArgumentNullException>(() => budget.SetLimits(WorkKind.Indexing, null!));

        budget.Pause(WorkKind.Indexing);
        budget.Pause(WorkKind.Indexing);
        var first = budget.WaitAsync(WorkKind.Indexing, Ct).AsTask();
        var second = budget.WaitAsync(WorkKind.Indexing, Ct).AsTask();
        Assert.True(budget.WaitAsync(WorkKind.Embedding, Ct).IsCompletedSuccessfully);
        using (var cancel = new CancellationTokenSource())
        {
            var cancelled = budget.WaitAsync(WorkKind.Indexing, cancel.Token).AsTask();
            await cancel.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled);
        }
        Assert.False(first.IsCompleted || second.IsCompleted);
        budget.Resume(WorkKind.Indexing);
        budget.Resume(WorkKind.Indexing);
        await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(30), Ct);
        Assert.False(budget.IsPaused(WorkKind.Indexing));
    }
}
