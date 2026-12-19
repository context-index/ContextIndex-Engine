// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.WebSearch;

/// <summary>
/// A web request failed or was not allowed. The message contains no address; <see cref="Exception.InnerException"/> is the original error for
/// a local log and can contain one.
/// </summary>
public sealed class WebSearchException(EngineMessage message, Exception? innerException = null)
    : Exception(message.EnglishText, innerException), IEngineMessageException
{
    /// <summary>The message with its stable code.</summary>
    public EngineMessage EngineMessage { get; } = message;

    /// <inheritdoc/>
    public string ErrorCode => EngineMessage.Code;

    internal static WebSearchException Create(string code, params (string Name, object Value)[] args) => new(EngineMessage.Create(code, args));
}
