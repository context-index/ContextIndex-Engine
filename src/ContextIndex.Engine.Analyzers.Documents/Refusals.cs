// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Sources;

namespace ContextIndex.Engine.Analyzers.Documents;

/// <summary>Why a document is not read. No message contains text of the document.</summary>
internal static class Refusals
{
    public static SourceReadException Damaged(string kind, Exception? cause = null) =>
        new(EngineMessage.Create(EngineMessageCodes.DocumentDamaged, ("Format", kind)), cause);

    public static SourceReadException Encrypted(string kind) =>
        new(EngineMessage.Create(EngineMessageCodes.DocumentEncrypted, ("Format", kind)));

    /// <param name="kind">The document kind.</param>
    /// <param name="limit">Stable name of the limit, usually the option's.</param>
    /// <param name="maximum">Its value.</param>
    public static SourceReadException TooComplex(string kind, string limit, long maximum) =>
        new(EngineMessage.Create(EngineMessageCodes.DocumentTooComplex, ("Format", kind), ("Limit", limit), ("Maximum", maximum)));
}
