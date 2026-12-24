// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Chat;

/// <summary>The sampling values of a request every chat model refuses. This file is compiled into every package with a chat model.</summary>
internal static class SamplingRules
{
    /// <summary>
    /// Refuses sampling values no model can honour, so that none is silently ignored. A temperature of 0 always takes the most likely
    /// token: top-p, top-k and min-p would have no effect, the repeat penalty still has one.
    /// </summary>
    public static void Check(ChatModelRequest request)
    {
        if (double.IsNaN(request.Temperature))
        {
            throw new ArgumentException("The temperature is not a number.", nameof(request));
        }
        if (request.TopP is { } topP && !(topP > 0 && topP <= 1))
        {
            throw new ArgumentException("TopP must be above 0 and at most 1.", nameof(request));
        }
        if (request.TopK is < 1)
        {
            throw new ArgumentException("TopK must be at least 1.", nameof(request));
        }
        if (request.MinP is { } minP && !(minP >= 0 && minP <= 1))
        {
            throw new ArgumentException("MinP must be from 0 to 1.", nameof(request));
        }
        if (request.RepeatPenalty is { } penalty && !(penalty > 0 && double.IsFinite(penalty)))
        {
            throw new ArgumentException("RepeatPenalty must be a finite number above 0.", nameof(request));
        }
        if (request.Seed is < 0)
        {
            throw new ArgumentException("Seed must be 0 or more.", nameof(request));
        }
        if (request.Temperature <= 0 && (request.TopP is not null || request.TopK is not null || request.MinP is not null))
        {
            throw new ArgumentException(
                "TopP, TopK and MinP need a temperature above 0: with 0 the most likely token is always taken.", nameof(request));
        }
    }
}
