// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Events;
using ContextIndex.Engine.Rebuilding;
using ContextIndex.Engine.Resources;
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

    /// <summary>Whether equal passages share their vectors. Off when the stored vectors come from another engine format.</summary>
    internal bool ReuseStoredVectors { get; init; } = true;

    /// <summary>Called with the totals after every stored page.</summary>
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
}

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

        var busy = TimeSpan.Zero;
        try
        {
            long? cursor = null;
            do
            {
                await _options.Budget.WaitAsync(WorkKind.Embedding, cancellationToken);
                var page = await _store.GetPendingEmbeddingsPageAsync(
                    collectionId, space.Id, cursor, Math.Clamp(_provider.PreferredBatchSize, 1, MaxPageSize), cancellationToken);
                cursor = page.NextCursor;
                if (page.Items.Count == 0)
                {
                    continue;
                }
                var started = _options.TimeProvider.GetTimestamp();
                IReadOnlyList<EmbeddingResult> vectors;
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
                }
                result = await StoreAsync(collectionId, space, page.Items, vectors, result, cancellationToken);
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

    private async ValueTask<CollectionEmbeddingResult> StoreAsync(
        string collectionId, VectorSpace space, IReadOnlyList<PendingChunk> chunks, IReadOnlyList<EmbeddingResult> vectors,
        CollectionEmbeddingResult result, CancellationToken cancellationToken)
    {
        if (vectors.Count != chunks.Count)
        {
            throw new InvalidOperationException("The embedding provider returned another number of results than texts.");
        }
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
            embeddings.Add(new ChunkEmbedding(chunks[i].ChunkId, vectors[i].Vector));
        }
        await _store.StoreEmbeddingsAsync(collectionId, space.Id, embeddings, cancellationToken);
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
