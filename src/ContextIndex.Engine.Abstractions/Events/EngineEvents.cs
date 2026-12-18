// Copyright (c) 2026 Husam Ebish. All rights reserved. Licence terms to be added before the repository becomes public.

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
public sealed record RebuildRequired(string EngineFormat, bool HasStoredFormat) : EngineEvent;

/// <summary>The store discarded its content when it opened (an outdated schema was reset, design 3.3, Q7).</summary>
public sealed record IndexReset(int SchemaVersion) : EngineEvent;

/// <summary>
/// An optional store feature the engine wanted is off for this store (design 3.3): raised once per store and sink. Hosts read
/// <see cref="IndexStoreBase.Capabilities"/> to tell the user what is unavailable.
/// </summary>
public sealed record StoreFeatureUnavailable(StoreFeature Feature, CapabilityLevel Level) : EngineEvent;
