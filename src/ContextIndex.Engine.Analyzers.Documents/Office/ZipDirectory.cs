// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Buffers.Binary;

namespace ContextIndex.Engine.Analyzers.Documents.Office;

/// <summary>
/// Walks the directory of a ZIP file without keeping it. <see cref="System.IO.Compression.ZipArchive"/> loads the whole directory at
/// once, so a file made of directory entries only would need far more memory than its size.
/// </summary>
internal static class ZipDirectory
{
    private const int EndLength = 22;
    private const int EntryLength = 46;

    /// <summary>Names, extra fields and comments of all entries together.</summary>
    private const long MaxDirectoryText = 16 * 1024 * 1024;

    public static void ThrowIfTooLarge(Stream stream, string kind, int maxEntries)
    {
        stream.Position = FindDirectory(stream, kind);
        Span<byte> entry = stackalloc byte[EntryLength];
        var entries = 0;
        long text = 0;
        while (stream.ReadAtLeast(entry, EntryLength, throwOnEndOfStream: false) == EntryLength && entry.StartsWith("PK\u0001\u0002"u8))
        {
            var length = BinaryPrimitives.ReadUInt16LittleEndian(entry[28..]) + BinaryPrimitives.ReadUInt16LittleEndian(entry[30..])
                + BinaryPrimitives.ReadUInt16LittleEndian(entry[32..]);
            text += length;
            if (++entries > maxEntries || text > MaxDirectoryText)
            {
                throw Refusals.TooComplex(kind, nameof(DocumentAnalyzerOptions.MaxArchiveEntries), maxEntries);
            }
            stream.Seek(length, SeekOrigin.Current);
        }
        stream.Position = 0;
    }

    private static long FindDirectory(Stream stream, string kind)
    {
        var tail = new byte[(int)Math.Min(stream.Length, EndLength + ushort.MaxValue)];
        stream.Position = stream.Length - tail.Length;
        stream.ReadExactly(tail);
        var end = tail.AsSpan().LastIndexOf("PK\u0005\u0006"u8);
        if (end < 0 || tail.Length - end < EndLength)
        {
            throw Refusals.Damaged(kind);
        }
        long offset = BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(end + 16));
        if (offset == uint.MaxValue)
        {
            // ZIP64: a locator before the end record leads to a second end record.
            Span<byte> record = stackalloc byte[56];
            stream.Position = Math.Max(0, stream.Length - tail.Length + end - 20);
            stream.ReadExactly(record[..20]);
            stream.Position = Checked(BinaryPrimitives.ReadInt64LittleEndian(record[8..]), stream, kind);
            stream.ReadExactly(record);
            offset = BinaryPrimitives.ReadInt64LittleEndian(record[48..]);
        }
        return Checked(offset, stream, kind);
    }

    private static long Checked(long offset, Stream stream, string kind) =>
        offset >= 0 && offset < stream.Length ? offset : throw Refusals.Damaged(kind);
}
