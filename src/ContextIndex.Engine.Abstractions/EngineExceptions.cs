// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Storage;

namespace ContextIndex.Engine;

/// <summary>
/// An exception the engine throws on purpose; every exception type of the engine implements it. It carries an
/// <see cref="Engine.EngineMessage"/> for the host. Wrong use of the API (a null argument, a store opened twice) throws the plain .NET
/// exceptions.
/// </summary>
public interface IEngineMessageException
{
    /// <summary>The message with its stable code.</summary>
    EngineMessage EngineMessage { get; }

    /// <summary>
    /// The stable name of the error, one of <see cref="EngineMessageCodes"/>. It never contains a path, a key or text, so it may be
    /// logged and sent in a report; <see cref="Exception.InnerException"/> and its message may not.
    /// </summary>
    string ErrorCode => EngineMessage.Code;
}

/// <summary>An input (key, kind, collection id, document) breaks a rule of the document model.</summary>
public sealed class EngineValidationException(EngineMessage message)
    : ArgumentException(message.EnglishText), IEngineMessageException
{
    /// <summary>The message with its stable code.</summary>
    public EngineMessage EngineMessage { get; } = message;

    /// <inheritdoc/>
    public string ErrorCode => EngineMessage.Code;
}

/// <summary>A write was attempted on a store opened with <see cref="StoreOpenMode.ReadOnly"/>.</summary>
public sealed class StoreReadOnlyException()
    : InvalidOperationException(Text.EnglishText), IEngineMessageException
{
    private static readonly EngineMessage Text = new(EngineMessageCodes.StoreReadOnly);

    /// <summary>The message with its stable code.</summary>
    public EngineMessage EngineMessage => Text;

    /// <inheritdoc/>
    public string ErrorCode => EngineMessage.Code;
}

/// <summary>A store member was called before <see cref="IndexStoreBase.OpenAsync"/> succeeded.</summary>
public sealed class StoreNotOpenException()
    : InvalidOperationException(Text.EnglishText), IEngineMessageException
{
    private static readonly EngineMessage Text = new(EngineMessageCodes.StoreNotOpen);

    /// <summary>The message with its stable code.</summary>
    public EngineMessage EngineMessage => Text;

    /// <inheritdoc/>
    public string ErrorCode => EngineMessage.Code;
}

/// <summary>
/// A member of a feature the store declares <see cref="CapabilityLevel.NotSupported"/> was called. The engine never calls such a
/// member: every call site of an optional member checks <see cref="IndexStoreBase.Capabilities"/> first.
/// </summary>
public sealed class StoreFeatureNotSupportedException(StoreFeature feature)
    : NotSupportedException(CreateMessage(feature).EnglishText), IEngineMessageException
{
    /// <summary>The feature that is not supported.</summary>
    public StoreFeature Feature { get; } = feature;

    /// <summary>The message with its stable code.</summary>
    public EngineMessage EngineMessage { get; } = CreateMessage(feature);

    /// <inheritdoc/>
    public string ErrorCode => EngineMessage.Code;

    private static EngineMessage CreateMessage(StoreFeature feature) =>
        EngineMessage.Create(EngineMessageCodes.StoreFeatureNotSupported, ("Feature", feature.ToString()));
}

/// <summary>
/// The store cannot be opened or used as requested (for example: no schema and the mode forbids creating one, or a sealed edition
/// opened for writing), or the reader of a read
/// snapshot was used after the store closed the snapshot (<see cref="EngineMessageCodes.ReadSnapshotExpired"/>).
/// </summary>
public sealed class StoreUnavailableException(EngineMessage message)
    : InvalidOperationException(message.EnglishText), IEngineMessageException
{
    /// <summary>The message with its stable code.</summary>
    public EngineMessage EngineMessage { get; } = message;

    /// <inheritdoc/>
    public string ErrorCode => EngineMessage.Code;
}

/// <summary>
/// A rebuilt index is not complete and does not replace the old one (<see cref="EngineMessageCodes.RebuildSourceIncomplete"/>,
/// <see cref="EngineMessageCodes.RebuildIncomplete"/>).
/// </summary>
public sealed class RebuildException(EngineMessage message)
    : InvalidOperationException(message.EnglishText), IEngineMessageException
{
    /// <summary>The message with its stable code.</summary>
    public EngineMessage EngineMessage { get; } = message;

    /// <inheritdoc/>
    public string ErrorCode => EngineMessage.Code;
}

/// <summary>
/// The storage below a store failed: busy, damaged, full, not accessible. <see cref="Exception.InnerException"/> is the original error
/// for a local log; its text can contain paths.
/// </summary>
public sealed class StoreFailureException(EngineMessage message, Exception? innerException = null)
    : Exception(message.EnglishText, innerException), IEngineMessageException
{
    /// <summary>The message with its stable code.</summary>
    public EngineMessage EngineMessage { get; } = message;

    /// <inheritdoc/>
    public string ErrorCode => EngineMessage.Code;
}
