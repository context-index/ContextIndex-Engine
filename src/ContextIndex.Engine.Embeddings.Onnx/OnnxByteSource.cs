// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using Microsoft.Win32.SafeHandles;

namespace ContextIndex.Engine.Embeddings.Onnx;

/// <summary>What <see cref="ProtoReader"/> reads a file's bytes from: a real file, or ranges of one that were fetched over the network.</summary>
internal interface IOnnxByteSource
{
    /// <summary>The length of the whole file, known even where a byte of it was never fetched.</summary>
    long Length { get; }

    /// <summary>Fills as much of <paramref name="buffer"/> as is known at <paramref name="position"/>; 0 at the end of the file.</summary>
    /// <exception cref="OnnxDataUnavailableException">The byte was not given to this source.</exception>
    int Read(Span<byte> buffer, long position);
}

/// <summary>Thrown by <see cref="IOnnxByteSource.Read"/> for a byte that <see cref="OnnxGraphInspector"/> was not given a range for.</summary>
internal sealed class OnnxDataUnavailableException : Exception;

/// <summary>A real file, read exactly as <see cref="OnnxGraphFile.Read(string, CancellationToken)"/> always has.</summary>
internal sealed class FileByteSource(SafeFileHandle file, long length) : IOnnxByteSource
{
    public long Length => length;

    public int Read(Span<byte> buffer, long position) => RandomAccess.Read(file, buffer, position);
}

/// <summary>
/// Byte ranges of a file fetched over the network, for example with HTTP range requests, before the whole file is downloaded. The ranges
/// need not be contiguous or cover the file: a byte outside every one of them throws <see cref="OnnxDataUnavailableException"/>, which
/// <see cref="OnnxGraphInspector.Inspect"/> catches to say what it could still find out from what was given.
/// </summary>
internal sealed class RangeByteSource(long length, IReadOnlyList<OnnxByteRange> ranges) : IOnnxByteSource
{
    public long Length => length;

    public int Read(Span<byte> buffer, long position)
    {
        if (position >= length)
        {
            return 0;
        }
        foreach (var range in ranges)
        {
            if (position >= range.Offset && position < range.Offset + range.Bytes.Length)
            {
                var available = range.Bytes.Span[(int)(position - range.Offset)..];
                var count = Math.Min(available.Length, buffer.Length);
                available[..count].CopyTo(buffer);
                return count;
            }
        }
        throw new OnnxDataUnavailableException();
    }
}
