// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Buffers.Binary;

namespace ContextIndex.Engine.Models;

/// <summary>
/// Whether a file is a GGUF file whose header can be read to its end and whose tensors lie inside the file. It does not say that a runtime
/// can run the model. Some files of a model have no vocabulary or architecture (parts, projectors), so neither is asked for.
/// </summary>
internal static class GgufFormat
{
    private const ulong MaxEntries = 1_000_000;
    private const int MaxDimensions = 4;

    public static bool IsGguf(string path) => path.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase);

    /// <summary>Only the first four bytes.</summary>
    public static bool HasMagic(string path)
    {
        using var stream = new FileStream(path, ModelDisk.Reading);
        Span<byte> magic = stackalloc byte[4];
        return stream.ReadAtLeast(magic, 4, throwOnEndOfStream: false) == 4 && magic.SequenceEqual("GGUF"u8);
    }

    public static bool IsValid(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 64 * 1024);
        var reader = new Reader(stream);
        if (!reader.TryNumber(4, out var magic) || magic != 0x46554747 || !reader.TryNumber(4, out var version) || version is not (2 or 3)
            || !reader.TryNumber(8, out var tensors) || tensors > MaxEntries || !reader.TryNumber(8, out var values) || values > MaxEntries)
        {
            return false;
        }
        for (; values > 0; values--)
        {
            if (!reader.SkipText() || !reader.TryNumber(4, out var type) || !reader.SkipValue(type))
            {
                return false;
            }
        }
        ulong last = 0;
        for (; tensors > 0; tensors--)
        {
            if (!reader.SkipText() || !reader.TryNumber(4, out var dimensions) || dimensions > MaxDimensions
                || !reader.Skip((dimensions * sizeof(ulong)) + sizeof(uint)) || !reader.TryNumber(8, out var offset))
            {
                return false;
            }
            last = Math.Max(last, offset);
        }
        // The data starts after the header; a file that was cut off ends before its last tensor.
        return last == 0 || last < (ulong)(stream.Length - stream.Position);
    }

    private sealed class Reader(Stream stream)
    {
        private readonly byte[] _bytes = new byte[sizeof(ulong)];
        private readonly long _length = stream.Length;

        public bool TryNumber(int size, out ulong number)
        {
            Array.Clear(_bytes);
            var read = stream.ReadAtLeast(_bytes.AsSpan(0, size), size, throwOnEndOfStream: false);
            number = BinaryPrimitives.ReadUInt64LittleEndian(_bytes);
            return read == size;
        }

        public bool Skip(ulong bytes)
        {
            if (bytes > (ulong)(_length - stream.Position))
            {
                return false;
            }
            stream.Seek((long)bytes, SeekOrigin.Current);
            return true;
        }

        public bool SkipText() => TryNumber(8, out var length) && Skip(length);

        /// <summary>The types of GGUF: 8 is a text, 9 a list.</summary>
        public bool SkipValue(ulong type)
        {
            if (type == 8)
            {
                return SkipText();
            }
            if (type != 9)
            {
                return SizeOf(type) is { } size && Skip(size);
            }
            if (!TryNumber(4, out var items) || !TryNumber(8, out var count))
            {
                return false;
            }
            if (items == 8)
            {
                // Every text has at least its length, so the loop ends with the file.
                for (; count > 0; count--)
                {
                    if (!SkipText())
                    {
                        return false;
                    }
                }
                return true;
            }
            return SizeOf(items) is { } each && count <= (ulong)_length && Skip(count * each);
        }

        private static ulong? SizeOf(ulong type) => type switch
        {
            0 or 1 or 7 => 1,
            2 or 3 => 2,
            4 or 5 or 6 => 4,
            10 or 11 or 12 => 8,
            _ => null,
        };
    }
}
