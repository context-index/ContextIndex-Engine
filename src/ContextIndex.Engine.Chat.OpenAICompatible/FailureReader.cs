// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Net;

namespace ContextIndex.Engine.Chat.OpenAICompatible;

/// <summary>
/// Finds the engine message for an error of a server. Servers have no common error codes, so known words are looked for in what they write;
/// their text itself is never passed on.
/// </summary>
internal sealed class FailureReader(int contextTokens, bool hasImages, Func<int> promptTokens)
{
    private static readonly string[] TooLong =
    [
        "context_length_exceeded", "exceed_context_size", "context length", "context window", "context size", "context limit", "prompt is too long",
        "prompt too long",
    ];

    /// <summary>For an answer with an error status.</summary>
    public ChatFailureException FromStatus(HttpStatusCode status, string text) => status switch
    {
        HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => Create(EngineMessageCodes.ChatServerKeyRefused),
        HttpStatusCode.NotFound => Create(EngineMessageCodes.ChatServerModelNotFound),
        HttpStatusCode.TooManyRequests => Create(EngineMessageCodes.WebRateLimited),
        _ => FromText(text) ?? Create(EngineMessageCodes.WebHttpError, ("Status", (int)status)),
    };

    /// <summary>For an error inside an answer that has begun.</summary>
    public ChatFailureException FromAnswer(string text) =>
        FromText(text) ?? Create(EngineMessageCodes.ChatModelFailed, ("Error", "error of the server"));

    private ChatFailureException? FromText(string text) =>
        Array.Exists(TooLong, words => text.Contains(words, StringComparison.OrdinalIgnoreCase))
            ? Create(EngineMessageCodes.ChatPromptTooLong, ("Tokens", promptTokens()), ("MaxTokens", contextTokens - 1))
            : hasImages && text.Contains("image", StringComparison.OrdinalIgnoreCase) ? Create(EngineMessageCodes.ChatImageUnsupported)
            : null;

    private static ChatFailureException Create(string code, params (string Name, object Value)[] args) => new(EngineMessage.Create(code, args));
}
