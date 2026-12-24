// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Embeddings;
using ContextIndex.Engine.Indexing;
using ContextIndex.Engine.Runs;
using ContextIndex.Engine.Storage;

namespace ContextIndex.Engine.Rebuilding;

/// <summary>What happens when a collection has another engine format.</summary>
public enum RebuildPolicy
{
    /// <summary>
    /// Index runs fail with <see cref="EngineMessageCodes.StoreRebuildRequired"/> until the host calls <see cref="IndexEngine.RebuildAsync"/>.
    /// </summary>
    AskHost,

    /// <summary>The next <see cref="IndexEngine.SyncAsync"/> of the collection rebuilds it.</summary>
    Automatic,
}

/// <summary>Options of a rebuild.</summary>
public sealed record RebuildOptions
{
    /// <summary>When the engine rebuilds without being asked. Only <see cref="EngineOptions.Rebuild"/> uses it.</summary>
    public RebuildPolicy Policy { get; init; }

    /// <summary>
    /// Gives the passages of the new version their vectors before it comes into use. Null: the provider of
    /// <see cref="EngineBuilder.UseEmbeddings"/>. Without both the new version has no vectors, which is refused for a collection that has
    /// vectors now, unless <see cref="AllowSpaceChange"/> is set.
    /// </summary>
    public IEmbeddingProvider? Embeddings { get; init; }

    /// <summary>
    /// Lets the rebuild change the embedding model of the collection, or leave the vectors out. Default: false, and the rebuild fails with
    /// <see cref="EngineMessageCodes.VectorSpaceMismatch"/>.
    /// </summary>
    public bool AllowSpaceChange { get; init; }

    /// <summary>
    /// Uses the new version although documents of the old one cannot be read now, or passages have no vector. Default: false, and the
    /// rebuild fails with <see cref="EngineMessageCodes.RebuildIncomplete"/>. A source that cannot be listed completely always fails.
    /// </summary>
    public bool AllowMissingContent { get; init; }

    /// <summary>
    /// Keeps the old version until <see cref="IndexEngine.ConfirmRebuildAsync"/> or <see cref="IndexEngine.RevertRebuildAsync"/>. The index
    /// then needs the space of both. Default: false, and the old version is deleted as soon as the store confirms the new one.
    /// </summary>
    public bool KeepPrevious { get; init; }

    /// <summary>
    /// Shows the rebuild while it works, like <see cref="IndexRunOptions.Monitor"/>. Set it for one rebuild, not in
    /// <see cref="EngineOptions.Rebuild"/>: a monitor shows one run at a time.
    /// </summary>
    public IndexRunMonitor? Monitor { get; init; }
}

/// <summary>How a rebuild ended.</summary>
/// <param name="Run">The run. Unless <see cref="IsSwapped"/> is set, the old version is still in use and the next rebuild goes on.</param>
public sealed record RebuildResult(IndexRunResult Run)
{
    /// <summary>The new version is in use.</summary>
    public bool IsSwapped { get; init; }

    /// <summary>What the embedding did; null without a provider or when the run ended before it.</summary>
    public CollectionEmbeddingResult? Embeddings { get; init; }

    /// <summary>
    /// Sets of facts of the application that were not copied, because their document has another content now or the store cannot export. They
    /// are pending in the new version (<see cref="IndexStoreBase.GetPendingFactsPageAsync"/>) and do not stop the rebuild. Facts of a document
    /// that is gone are not counted, and those of extractors and analyzers are made again.
    /// </summary>
    public long PendingFactSets { get; init; }

    /// <summary>
    /// Why the replaced version could not be deleted, for the host's log. The new version is in use all the same, and the next run of the
    /// collection deletes the rest.
    /// </summary>
    public Exception? CleanupException { get; init; }
}
