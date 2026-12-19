// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Chat;

/// <summary>
/// A chat turn failed. <see cref="Exception.InnerException"/> is the original error for a local log; its text can contain private data.
/// </summary>
public sealed class ChatFailureException(EngineMessage message, Exception? innerException = null)
    : Exception(message.EnglishText, innerException), IEngineMessageException
{
    /// <summary>The message with its stable code.</summary>
    public EngineMessage EngineMessage { get; } = message;

    /// <inheritdoc/>
    public string ErrorCode => EngineMessage.Code;
}
