// Copyright (c) 2026 Husam Ebish. All rights reserved. Licence terms to be added before the repository becomes public.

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
