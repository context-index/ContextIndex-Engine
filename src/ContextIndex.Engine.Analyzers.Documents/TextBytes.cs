// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Sources;

namespace ContextIndex.Engine.Analyzers.Documents;

internal static class TextBytes
{
    /// <summary>All bytes of a text format; the engine has checked their number.</summary>
    public static byte[] Read(SourceContent content)
    {
        var stream = content.Stream!;
        var bytes = new byte[checked((int)stream.Length)];
        return bytes[..stream.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false)];
    }
}
