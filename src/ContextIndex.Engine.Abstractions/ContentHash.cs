// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Security.Cryptography;
using System.Text;

namespace ContextIndex.Engine;

/// <summary>
/// Engine-computed SHA-256 over extracted text (not over a file): lowercase hex of the hash of the UTF-8 bytes. Used for
/// <see cref="IndexDocument.ContentHash"/> and <see cref="DocumentChunk.TextHash"/>.
/// </summary>
public static class ContentHash
{
    /// <summary>Length of a hash: SHA-256 as lower-case hexadecimal digits.</summary>
    public const int Length = 64;

    /// <summary>The content hash of a text.</summary>
    public static string Compute(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var byteCount = Encoding.UTF8.GetByteCount(text);
        var buffer = byteCount <= 4096 ? stackalloc byte[byteCount] : new byte[byteCount];
        Encoding.UTF8.GetBytes(text, buffer);
        Span<byte> hash = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData(buffer, hash);
        return Convert.ToHexStringLower(hash);
    }
}
