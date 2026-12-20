// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Sources;

namespace ContextIndex.Engine.Analyzers.Code;

internal static class Refusals
{
    /// <param name="kind">The document kind.</param>
    /// <param name="limit">The time it may take.</param>
    public static SourceReadException TooSlow(string kind, TimeSpan limit) =>
        new(EngineMessage.Create(EngineMessageCodes.DocumentTimeout, ("Format", kind), ("LimitSeconds", limit.TotalSeconds)));

    /// <param name="kind">The document kind.</param>
    /// <param name="limit">Stable name of the limit, usually the option's.</param>
    /// <param name="maximum">Its value.</param>
    public static SourceReadException TooComplex(string kind, string limit, long maximum) =>
        new(EngineMessage.Create(EngineMessageCodes.DocumentTooComplex, ("Format", kind), ("Limit", limit), ("Maximum", maximum)));
}
