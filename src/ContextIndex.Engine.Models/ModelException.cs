// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Models;

/// <summary>
/// A model could not be listed, downloaded or installed. <see cref="Exception.InnerException"/> is the original error for a local log;
/// its text can contain paths and addresses.
/// </summary>
public sealed class ModelException(EngineMessage message, Exception? innerException = null)
    : Exception(message.EnglishText, innerException), IEngineMessageException
{
    /// <summary>The message with its stable code.</summary>
    public EngineMessage EngineMessage { get; } = message;

    /// <inheritdoc/>
    public string ErrorCode => EngineMessage.Code;

    internal static ModelException InvalidManifest(string reason, Exception? innerException = null) =>
        new(EngineMessage.Create(EngineMessageCodes.ModelManifestInvalid, ("Reason", reason)), innerException);

    internal static ModelException OfFile(string code, ModelFile file, Exception? innerException = null) =>
        new(EngineMessage.Create(code, ("File", file.Path)), innerException);
}
