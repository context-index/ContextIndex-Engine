// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Runtime.CompilerServices;
using ContextIndex.Engine.Events;
using ContextIndex.Engine.Rebuilding;
using ContextIndex.Engine.Resources;
using ContextIndex.Engine.Runs;
using ContextIndex.Engine.Searching;
using ContextIndex.Engine.Storage;

namespace ContextIndex.Engine.Embeddings;

/// <summary>Options of a <see cref="CollectionEmbedder"/>.</summary>
public sealed record CollectionEmbedderOptions
{
    /// <summary>Receives one <see cref="StageMeasured"/> of the stage <see cref="EngineStage.Embed"/> per run.</summary>
    public IEngineEventSink? Events { get; init; }

    /// <summary>
    /// Lets a run move a collection to the model of the provider. Default: false, and a run on a collection of another model fails with
    /// <see cref="EngineMessageCodes.VectorSpaceMismatch"/>.
    /// </summary>
    public bool AllowSpaceChange { get; init; }

    /// <summary>The clock; replaced in tests.</summary>
    public TimeProvider TimeProvider { get; init; } = TimeProvider.System;

    /// <summary>
    /// Pauses the run (<see cref="WorkKind.Embedding"/>): it waits before every page while embedding is paused. Its limits are the
    /// provider's business: give the provider the same budget. Default: nothing is paused.
    /// </summary>
    public IResourceBudget Budget { get; init; } = UnlimitedResourceBudget.Instance;

    /// <summary>
    /// Spreads a run over several devices, when the provider can open them (<see cref="IEmbeddingPoolSource"/>), for example
    /// <see cref="EmbeddingSchedulers.AllDevices"/>. It is asked for a plan before every run that has passages to embed; without a plan the run works
    /// as without a scheduler. Vectors are then stored batch by batch, and the store still has one caller at a time. Each device has a copy of
    /// the model, and a weak one can make a run slower: measure it. A plan without
    /// <see cref="EmbeddingPoolPlan.BatchTexts"/> gets the <see cref="IEmbeddingProvider.PreferredBatchSize"/> of the provider. Null (the default): no pool.
    /// </summary>
    public IEmbeddingScheduler? Scheduler { get; init; }

    /// <summary>
    /// Shows the run while it works (<see cref="EngineStage.Embed"/>): <see cref="IndexRunContext.Progress"/>, or that of
    /// <see cref="IndexRunMonitor.Start"/>, which the caller also ends. The embedder then counts the pending passages first, for the total, which reads
    /// them once more. Null: nobody watches.
    /// </summary>
    public IndexRunReporter? Progress { get; init; }

    /// <summary>Whether equal passages share their vectors. Off when the stored vectors come from another engine format.</summary>
    internal bool ReuseStoredVectors { get; init; } = true;

    /// <summary>Receives the events of a pool when <see cref="Events"/> is null, because the caller measures the stage itself.</summary>
    internal IEngineEventSink? PoolEvents { get; init; }

    /// <summary>Passages of the same run that were embedded before this call, so that <see cref="Progress"/> shows both as one stage.</summary>
    internal long DoneBefore { get; init; }

    /// <summary>Whether the run embeds again after this call: the stage then goes on, and its total can grow.</summary>
    internal bool MoreFollows { get; init; }

    /// <summary>Called with the totals after every stored page or batch.</summary>
    internal Action<CollectionEmbeddingResult>? PageStored { get; init; }
}

/// <summary>What a run of a <see cref="CollectionEmbedder"/> did.</summary>
public sealed record CollectionEmbeddingResult
{
    /// <summary>Passages that got a computed vector.</summary>
    public long Embedded { get; init; }

    /// <summary>Passages that got the vector of an equal passage.</summary>
    public long Reused { get; init; }

    /// <summary>Passages that failed. They stay pending, and the next run tries them again.</summary>
    public long Failed { get; init; }

    /// <summary>Tokens the model read.</summary>
    public long Tokens { get; init; }

    /// <summary>The first failure, or null.</summary>
    public EngineMessage? FirstError { get; init; }

    /// <summary>What each device did in a run with a pool; empty without one.</summary>
    public IReadOnlyList<EmbeddingDeviceWork> Devices { get; init; } = [];
}

/// <summary>What a device did in a run with a pool.</summary>
/// <param name="DeviceId">The device.</param>
/// <param name="Passages">Passages it gave a vector.</param>
/// <param name="Tokens">Tokens the model read for them.</param>
/// <param name="Busy">The time in which it had at least one batch. The devices work at the same time, so the sum is longer than the run.</param>
/// <param name="State">What became of the device. A lost or failed one did its passages before that.</param>
public sealed record EmbeddingDeviceWork(string DeviceId, long Passages, long Tokens, TimeSpan Busy, EmbeddingDeviceState State);

/// <summary>
/// Gives the passages of a collection that have no vector yet one, computed from <see cref="EmbeddingText"/>. Vectors are stored page by
/// page, so a cancelled run keeps what it finished and the next one continues.
/// </summary>
public sealed class CollectionEmbedder
{
    private const int MaxPageSize = 1_000;

    private readonly IndexStoreBase _store;
    private readonly IEmbeddingProvider _provider;
    private readonly CollectionEmbedderOptions _options;

    /// <summary>Creates an embedder over an open store. Store and provider stay the caller's.</summary>
    public CollectionEmbedder(IndexStoreBase store, IEmbeddingProvider provider, CollectionEmbedderOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(provider);
        ThrowIfOtherFormat(provider);
        _store = store;
        _provider = provider;
        _options = options ?? new CollectionEmbedderOptions();
        ArgumentNullException.ThrowIfNull(_options.Budget, nameof(options));
    }

    private IEngineEventSink? PoolEvents => _options.Events ?? _options.PoolEvents;

    internal static void ThrowIfOtherFormat(IEmbeddingProvider provider)
    {
        if (provider.Space.TextFormat != EmbeddingText.Format)
        {
            throw new ArgumentException("The vector space of the provider is for another format of the embedded text.", nameof(provider));
        }
    }

    /// <summary>Embeds everything that is pending.</summary>
    /// <param name="collectionId">The collection.</param>
    /// <param name="runId">The index run the timing event belongs to, or null.</param>
    /// <param name="cancellationToken">Stops the run; finished pages stay stored.</param>
    public async Task<CollectionEmbeddingResult> RunAsync(
        string collectionId, Guid? runId = null, CancellationToken cancellationToken = default)
    {
        _options.Progress?.BeginStage(EngineStage.Embed);
        try
        {
            var result = await EmbedAsync(collectionId, runId, cancellationToken);
            if (!_options.MoreFollows)
            {
                _options.Progress?.EndStage(EngineStage.Embed, RunProgressState.Completed);
            }
            return result;
        }
        catch (Exception exception) when (!_options.MoreFollows)
        {
            _options.Progress?.EndStage(
                EngineStage.Embed,
                exception is OperationCanceledException && cancellationToken.IsCancellationRequested ? RunProgressState.Cancelled : RunProgressState.Failed);
            throw;
        }
    }

    private async Task<CollectionEmbeddingResult> EmbedAsync(string collectionId, Guid? runId, CancellationToken cancellationToken)
    {
        CollectionId.ThrowIfInvalid(collectionId);
        collectionId = await CollectionVersions.ResolveAsync(_store, collectionId, cancellationToken);
        var space = _provider.Space;
        if (!_options.AllowSpaceChange)
        {
            await VectorSpaceGuard.CheckAsync(_store, collectionId, space, cancellationToken);
        }
        if (await VectorSpaceGuard.ReadAsync(_store, collectionId, cancellationToken) != space.Id)
        {
            await VectorSpaceGuard.RecordAsync(_store, collectionId, space, cancellationToken);
        }
        var result = new CollectionEmbeddingResult();
        if (_options.ReuseStoredVectors && _store.Capabilities.IsCallable(StoreFeature.Deduplication))
        {
            result = result with { Reused = await _store.ReuseEmbeddingsAsync(collectionId, space.Id, cancellationToken) };
        }

        long? pending = null;
        if (_options.Progress is { } progress)
        {
            pending = await CountPendingAsync(collectionId, cancellationToken);
            progress.SetTotal(EngineStage.Embed, _options.DoneBefore + result.Reused + pending, isFinal: !_options.MoreFollows);
            progress.Advance(EngineStage.Embed, result.Reused);
        }
        if (_options.Scheduler is { } scheduler && _provider is IEmbeddingPoolSource source
            && await PlanAsync(scheduler, source, pending ?? await CountPendingAsync(collectionId, cancellationToken), cancellationToken) is { } plan)
        {
            return await RunPoolAsync(scheduler, source, plan, collectionId, runId, result, cancellationToken);
        }

        var busy = TimeSpan.Zero;
        try
        {
            long? cursor = null;
            do
            {
                await _options.Budget.WaitAsync(WorkKind.Embedding, _options.Progress, cancellationToken);
                var page = await _store.GetPendingEmbeddingsPageAsync(
                    collectionId, space.Id, cursor, Math.Clamp(_provider.PreferredBatchSize, 1, MaxPageSize), cancellationToken);
                cursor = page.NextCursor;
                if (page.Items.Count == 0)
                {
                    continue;
                }
                var started = _options.TimeProvider.GetTimestamp();
                IReadOnlyList<EmbeddingResult> vectors;
                _options.Progress?.Enter(EngineStage.Embed);
                try
                {
                    vectors = await _provider.EmbedAsync(
                        [.. page.Items.Select(item => EmbeddingText.Compose(item.Title, item.HeadingPath, item.Text))],
                        EmbeddingPurpose.Passage,
                        cancellationToken);
                }
                finally
                {
                    busy += _options.TimeProvider.GetElapsedTime(started);
                    _options.Progress?.Leave(EngineStage.Embed);
                }
                if (vectors.Count != page.Items.Count)
                {
                    throw new InvalidOperationException("The embedding provider returned another number of results than texts.");
                }
                ReportDevices(vectors);
                result = await StoreAsync(collectionId, space, [.. page.Items.Select(item => item.ChunkId)], vectors, result, cancellationToken);
                _options.PageStored?.Invoke(result);
            }
            while (cursor is not null);
        }
        finally
        {
            if (busy > TimeSpan.Zero || result.Embedded > 0)
            {
                _options.Events?.Publish(new StageMeasured(EngineStage.Embed, busy, result.Embedded, MeasuredUnit.Chunks) { RunId = runId });
            }
        }
        return result;
    }

    /// <summary>A provider that spreads the work itself says afterwards which device did it. A pool reports its devices itself.</summary>
    private void ReportDevices(IReadOnlyList<EmbeddingResult> results)
    {
        if (_options.Progress is not { } progress)
        {
            return;
        }
        for (var i = 0; i < results.Count; i++)
        {
            if (results[i] is { DeviceId: { } deviceId, Error: null })
            {
                progress.AdvanceDevice(deviceId);
            }
        }
    }

    private async ValueTask<long> CountPendingAsync(string collectionId, CancellationToken cancellationToken)
    {
        long pending = 0;
        long? cursor = null;
        do
        {
            var page = await _store.GetPendingEmbeddingsPageAsync(collectionId, _provider.Space.Id, cursor, MaxPageSize, cancellationToken);
            pending += page.Items.Count;
            cursor = page.NextCursor;
        }
        while (cursor is not null);
        return pending;
    }

    /// <summary>Asks the scheduler. Null: the run works without a pool, also when nothing is pending or the scheduler threw.</summary>
    private async ValueTask<EmbeddingPoolPlan?> PlanAsync(
        IEmbeddingScheduler scheduler, IEmbeddingPoolSource source, long pending, CancellationToken cancellationToken)
    {
        if (pending == 0)
        {
            return null;
        }
        var devices = await source.ListPoolDevicesAsync(cancellationToken);
        try
        {
            var plan = await scheduler.PlanAsync(new EmbeddingPoolRequest(_provider.Space.ModelId, pending, devices), cancellationToken);
            // Small batches cost a GPU half its speed, and only the provider knows which size suits its devices.
            return plan is { Devices.Count: > 0 }
                ? plan with { BatchTexts = plan.BatchTexts ?? Math.Clamp(_provider.PreferredBatchSize, 1, MaxPageSize) } : null;
        }
        catch (Exception exception)
        {
            cancellationToken.ThrowIfCancellationRequested();
            PoolEvents?.Publish(new EmbeddingSchedulerIssue(EmbeddingSchedulerProblem.PlanFailed, exception.GetType().Name));
            return null;
        }
    }

    private async Task<CollectionEmbeddingResult> RunPoolAsync(
        IEmbeddingScheduler scheduler, IEmbeddingPoolSource source, EmbeddingPoolPlan plan, string collectionId, Guid? runId,
        CollectionEmbeddingResult result, CancellationToken cancellationToken)
    {
        var space = _provider.Space;
        // The dispatcher reads the passages on another thread than this one, which stores the vectors: the store has one caller at a time.
        using var storeTurn = new SemaphoreSlim(1, 1);
        // Before the pool is opened, as the devices need memory.
        await _options.Budget.WaitAsync(WorkKind.Embedding, _options.Progress, cancellationToken);
        var started = _options.TimeProvider.GetTimestamp();
        try
        {
            await using var pool = await source.OpenPoolAsync(plan.Devices, cancellationToken);
            var dispatcher = new EmbeddingDispatcher(pool, scheduler, plan, new EmbeddingDispatcherOptions
            {
                Budget = _options.Budget, Events = PoolEvents, TimeProvider = _options.TimeProvider, Progress = _options.Progress,
            });
            await foreach (var batch in dispatcher.RunAsync(ReadPendingAsync(collectionId, space, storeTurn, cancellationToken), cancellationToken))
            {
                await storeTurn.WaitAsync(cancellationToken);
                try
                {
                    result = await StoreAsync(
                        collectionId, space, [.. batch.Select(done => done.Id)], [.. batch.Select(done => done.Result)], result, cancellationToken);
                }
                finally
                {
                    storeTurn.Release();
                }
                _options.PageStored?.Invoke(result);
            }
            result = result with { Devices = dispatcher.LastWork };
        }
        finally
        {
            _options.Events?.Publish(new StageMeasured(
                EngineStage.Embed, _options.TimeProvider.GetElapsedTime(started), result.Embedded, MeasuredUnit.Chunks) { RunId = runId });
        }
        return result;
    }

    /// <summary>The pending passages, page by page. A page is read when the one before it is given out.</summary>
    private async IAsyncEnumerable<EmbeddingWork> ReadPendingAsync(
        string collectionId, VectorSpace space, SemaphoreSlim storeTurn, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        long? cursor = null;
        do
        {
            PendingChunkPage page;
            await storeTurn.WaitAsync(cancellationToken);
            try
            {
                page = await _store.GetPendingEmbeddingsPageAsync(
                    collectionId, space.Id, cursor, Math.Clamp(_provider.PreferredBatchSize, 1, MaxPageSize), cancellationToken);
            }
            finally
            {
                storeTurn.Release();
            }
            foreach (var item in page.Items)
            {
                yield return new EmbeddingWork(item.ChunkId, EmbeddingText.Compose(item.Title, item.HeadingPath, item.Text));
            }
            cursor = page.NextCursor;
        }
        while (cursor is not null);
    }

    private async ValueTask<CollectionEmbeddingResult> StoreAsync(
        string collectionId, VectorSpace space, IReadOnlyList<long> chunks, IReadOnlyList<EmbeddingResult> vectors,
        CollectionEmbeddingResult result, CancellationToken cancellationToken)
    {
        var embeddings = new List<ChunkEmbedding>(chunks.Count);
        long failed = 0, tokens = 0;
        var firstError = result.FirstError;
        for (var i = 0; i < chunks.Count; i++)
        {
            if (vectors[i].Error is { } error)
            {
                failed++;
                firstError ??= error;
                continue;
            }
            if (vectors[i].Vector.Length != space.Dimensions)
            {
                throw new InvalidOperationException("The embedding provider returned a vector of another length than its space has.");
            }
            tokens += vectors[i].Tokens;
            embeddings.Add(new ChunkEmbedding(chunks[i], vectors[i].Vector));
        }
        await _store.StoreEmbeddingsAsync(collectionId, space.Id, embeddings, cancellationToken);
        _options.Progress?.Advance(EngineStage.Embed, chunks.Count);
        return result with
        {
            Embedded = result.Embedded + embeddings.Count,
            Failed = result.Failed + failed,
            Tokens = result.Tokens + tokens,
            FirstError = firstError,
        };
    }
}

/// <summary>Connects embedding providers with the search.</summary>
public static class EmbeddingProviderExtensions
{
    /// <summary>The query side of a provider, for <see cref="HybridSearchOptions.EmbedderFor"/>.</summary>
    public static QueryEmbedder ToQueryEmbedder(this IEmbeddingProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        return new QueryEmbedder(provider.Space.Id, async (text, cancellationToken) =>
        {
            var results = await provider.EmbedAsync([text], EmbeddingPurpose.Query, cancellationToken);
            return results[0].Error is { } error ? throw new EmbeddingException(error) : results[0].Vector;
        });
    }
}
