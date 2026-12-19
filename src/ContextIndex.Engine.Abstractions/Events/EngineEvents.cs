// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Storage;

namespace ContextIndex.Engine.Events;

/// <summary>
/// Host port that receives engine events (design 3.10, optional; default: none). <see cref="Publish"/> is called synchronously on
/// the engine's thread and must not block or throw; events carry no document keys or texts.
/// </summary>
public interface IEngineEventSink
{
    void Publish(EngineEvent engineEvent);
}

/// <summary>Base type of the events the engine publishes.</summary>
public abstract record EngineEvent;

/// <summary>
/// The store was built by another engine format (design 3.3, 3.8): its content must be rebuilt, it is never migrated. The store is
/// left unchanged; the host decides when the rebuild runs. <see cref="HasStoredFormat"/> is false when a read-only store carries no
/// format at all.
/// </summary>
public sealed record RebuildRequired(string EngineFormat, bool HasStoredFormat) : EngineEvent
{
    /// <summary>The store (<see cref="StoreInfo.InstanceId"/>).</summary>
    public string? InstanceId { get; init; }
}

/// <summary>
/// The store discarded its content when it opened (an outdated schema was reset, design 3.3, Q7). The reset gave it a new id: a host
/// that remembers stores by id replaces <see cref="PreviousInstanceId"/> with <see cref="InstanceId"/>.
/// </summary>
public sealed record IndexReset(int SchemaVersion) : EngineEvent
{
    /// <summary>The id since the reset (<see cref="StoreInfo.InstanceId"/>).</summary>
    public string? InstanceId { get; init; }

    /// <summary>The id before the reset; null when the store had none.</summary>
    public string? PreviousInstanceId { get; init; }
}

/// <summary>
/// An optional store feature the engine wanted is off for this store (design 3.3): raised once per store and sink. Hosts read
/// <see cref="IndexStoreBase.Capabilities"/> to tell the user what is unavailable.
/// </summary>
public sealed record StoreFeatureUnavailable(StoreFeature Feature, CapabilityLevel Level) : EngineEvent;

/// <summary>
/// An index run did not start because another one writes to the collection (design 3.10). The run ended
/// <see cref="Runs.IndexRunState.Cancelled"/>.
/// </summary>
/// <param name="CollectionId">The collection.</param>
/// <param name="Holder">Who writes to it (<see cref="Runs.WriteLeaseResult.Holder"/>), or null when unknown.</param>
public sealed record IndexingElsewhere(string CollectionId, string? Holder) : EngineEvent
{
    /// <summary>The store (<see cref="StoreInfo.InstanceId"/>).</summary>
    public string? InstanceId { get; init; }
}
