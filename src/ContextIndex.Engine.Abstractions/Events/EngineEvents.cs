// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Storage;

namespace ContextIndex.Engine.Events;

/// <summary>
/// Host port that receives engine events (optional; default: none, which costs nothing and changes nothing). <see cref="Publish"/> is
/// called synchronously on the engine's thread and must not block or throw.
/// </summary>
/// <remarks>
/// It is the only seam through which the engine reports what it does (indexing, searches, model loads, helper processes, errors, counts).
/// No event carries content: no document text, title, key or path, no query, prompt or answer, no address, file or folder name and no
/// exception message. An event has only numbers, durations, times, flags, enum values, ids the engine made (<see cref="Guid"/>s and
/// <see cref="StoreInfo.InstanceId"/>), stable codes of the engine (<see cref="EngineMessageCodes"/>, the type name of an exception, the
/// name of a port, <c>EngineFormat.Current</c>), and ids the host chose itself and gave to the engine, returned as given: a collection
/// id, a model id, a lease holder, a condition name. A host that must not let its own names leave the machine gives opaque ids, or maps
/// them in its sink. <c>EngineEventContract</c> and <c>ContentScanningEventSink</c> of <c>ContextIndex.Engine.Testing</c> check this.
/// </remarks>
public interface IEngineEventSink
{
    /// <summary>Receives an event.</summary>
    void Publish(EngineEvent engineEvent);
}

/// <summary>Base type of the events the engine publishes.</summary>
public abstract record EngineEvent;

/// <summary>
/// The store was built by another engine format: its content must be rebuilt, it is never migrated. The store is
/// left unchanged; the host decides when the rebuild runs. <see cref="HasStoredFormat"/> is false when a read-only store carries no
/// format at all.
/// </summary>
/// <param name="EngineFormat">The format of this engine.</param>
/// <param name="HasStoredFormat">False when the store carries no format at all.</param>
public sealed record RebuildRequired(string EngineFormat, bool HasStoredFormat) : EngineEvent
{
    /// <summary>The store (<see cref="StoreInfo.InstanceId"/>).</summary>
    public string? InstanceId { get; init; }
}

/// <summary>
/// The store converted its content to the current schema or layout in place when it opened. Nothing was lost and nothing is built again; the
/// store keeps its id.
/// </summary>
/// <param name="FromSchemaVersion">The schema version before; equal to <paramref name="SchemaVersion"/> when only the layout changed.</param>
/// <param name="SchemaVersion">The schema version the store has now.</param>
public sealed record StoreUpgraded(int FromSchemaVersion, int SchemaVersion) : EngineEvent
{
    /// <summary>The store (<see cref="StoreInfo.InstanceId"/>).</summary>
    public string? InstanceId { get; init; }
}

/// <summary>
/// The store discarded its content when it opened (an outdated schema that cannot be converted was reset). The reset gave it a new id: a host
/// that remembers stores by id replaces <see cref="PreviousInstanceId"/> with <see cref="InstanceId"/>.
/// </summary>
/// <param name="SchemaVersion">The schema version the store has since the reset.</param>
public sealed record IndexReset(int SchemaVersion) : EngineEvent
{
    /// <summary>The id since the reset (<see cref="StoreInfo.InstanceId"/>).</summary>
    public string? InstanceId { get; init; }

    /// <summary>The id before the reset; null when the store had none.</summary>
    public string? PreviousInstanceId { get; init; }
}

/// <summary>
/// An optional store feature the engine wanted is off for this store: raised once per store and sink. Hosts read
/// <see cref="IndexStoreBase.Capabilities"/> to tell the user what is unavailable.
/// </summary>
/// <param name="Feature">The feature the engine wanted.</param>
/// <param name="Level">What the store offers for it (<see cref="CapabilityLevel"/>).</param>
public sealed record StoreFeatureUnavailable(StoreFeature Feature, CapabilityLevel Level) : EngineEvent;

/// <summary>Why a store discarded facts.</summary>
public enum FactDiscardReason
{
    /// <summary>An engine that does not know facts wrote to the collection, so nobody can tell which facts still fit.</summary>
    WrittenByOtherEngine = 0,

    /// <summary>The tables of the facts were older than this engine; it created them again.</summary>
    LayoutOutdated = 1,
}

/// <summary>
/// A store discarded facts during a write, because they may not fit their documents any more. Documents, passages and vectors are not
/// affected. The facts are pending until an index run or the application writes them again.
/// </summary>
/// <param name="Reason">Why.</param>
public sealed record FactSetsDiscarded(FactDiscardReason Reason) : EngineEvent;

/// <summary>
/// An index run did not start because another one writes to the collection. The run ended
/// <see cref="Runs.IndexRunState.Cancelled"/>.
/// </summary>
/// <param name="CollectionId">The collection.</param>
/// <param name="Holder">Who writes to it (<see cref="Runs.WriteLeaseResult.Holder"/>), or null when unknown.</param>
public sealed record IndexingElsewhere(string CollectionId, string? Holder) : EngineEvent
{
    /// <summary>The store (<see cref="StoreInfo.InstanceId"/>).</summary>
    public string? InstanceId { get; init; }
}
