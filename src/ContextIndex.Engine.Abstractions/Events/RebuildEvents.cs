// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Storage;

namespace ContextIndex.Engine.Events;

/// <summary>What a rebuild of a collection is doing.</summary>
public enum RebuildPhase
{
    /// <summary>Reading the documents and writing them to the new version.</summary>
    Documents,

    /// <summary>Computing the vectors of the new version.</summary>
    Embeddings,

    /// <summary>Checking that the new version is complete.</summary>
    Validation,

    /// <summary>The new version is in use; the replaced one is deleted.</summary>
    Cleanup,
}

/// <summary>How far a rebuild of a collection is. Until <see cref="IndexSwapped"/> searches use the old version.</summary>
/// <param name="CollectionId">The collection.</param>
/// <param name="Phase">What it is doing.</param>
public sealed record RebuildProgress(string CollectionId, RebuildPhase Phase) : EngineEvent
{
    /// <summary>The run in the journal.</summary>
    public Guid RunId { get; init; }

    /// <summary>The store (<see cref="StoreInfo.InstanceId"/>).</summary>
    public string? InstanceId { get; init; }

    /// <summary>In <see cref="RebuildPhase.Documents"/>: the source whose documents are counted.</summary>
    public Guid? SourceId { get; init; }

    /// <summary>Documents of the source that are done, or passages that have a vector since the run started.</summary>
    public long Done { get; init; }

    /// <summary>What <see cref="Done"/> ends at; null when unknown.</summary>
    public long? Total { get; init; }
}

/// <summary>
/// Searches of a collection use another version of its index from now on. A host that stored <see cref="PassageRef"/>s looks them up
/// again (<c>IndexEngine.ResolvePassageAsync</c>).
/// </summary>
/// <param name="CollectionId">The collection.</param>
/// <param name="IsReverted">True when a rebuild was taken back and the version before it is in use again.</param>
public sealed record IndexSwapped(string CollectionId, bool IsReverted) : EngineEvent
{
    /// <summary>The store (<see cref="StoreInfo.InstanceId"/>).</summary>
    public string? InstanceId { get; init; }
}
