// Copyright (c) 2026 Husam Ebish. All rights reserved. Licence terms to be added before the repository becomes public.

using ContextIndex.Engine.Storage;

namespace ContextIndex.Engine;

/// <summary>An exception that carries an <see cref="Engine.EngineMessage"/> for the host.</summary>
public interface IEngineMessageException
{
    EngineMessage EngineMessage { get; }
}

/// <summary>An input (key, kind, collection id, document) breaks a rule of the document model.</summary>
public sealed class EngineValidationException(EngineMessage message)
    : ArgumentException(message.EnglishText), IEngineMessageException
{
    public EngineMessage EngineMessage { get; } = message;
}

/// <summary>A write was attempted on a store opened with <see cref="StoreOpenMode.ReadOnly"/>.</summary>
public sealed class StoreReadOnlyException()
    : InvalidOperationException(Text.EnglishText), IEngineMessageException
{
    private static readonly EngineMessage Text = new(EngineMessageCodes.StoreReadOnly);

    public EngineMessage EngineMessage => Text;
}

/// <summary>A store member was called before <see cref="IndexStoreBase.OpenAsync"/> succeeded.</summary>
public sealed class StoreNotOpenException()
    : InvalidOperationException(Text.EnglishText), IEngineMessageException
{
    private static readonly EngineMessage Text = new(EngineMessageCodes.StoreNotOpen);

    public EngineMessage EngineMessage => Text;
}

/// <summary>
/// A member of a feature the store declares <see cref="CapabilityLevel.NotSupported"/> was called. The engine never calls such a
/// member: every call site of an optional member checks <see cref="IndexStoreBase.Capabilities"/> first.
/// </summary>
public sealed class StoreFeatureNotSupportedException(StoreFeature feature)
    : NotSupportedException(CreateMessage(feature).EnglishText), IEngineMessageException
{
    public StoreFeature Feature { get; } = feature;

    public EngineMessage EngineMessage { get; } = CreateMessage(feature);

    private static EngineMessage CreateMessage(StoreFeature feature) =>
        EngineMessage.Create(EngineMessageCodes.StoreFeatureNotSupported, ("Feature", feature.ToString()));
}

/// <summary>
/// The store cannot be opened as requested (for example: no schema and the mode forbids creating one), or the reader of a read
/// snapshot was used after the store closed the snapshot (<see cref="EngineMessageCodes.ReadSnapshotExpired"/>).
/// </summary>
public sealed class StoreUnavailableException(EngineMessage message)
    : InvalidOperationException(message.EnglishText), IEngineMessageException
{
    public EngineMessage EngineMessage { get; } = message;
}
