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
    private const int LocatorLength = 20;

    /// <summary>Names, extra fields and comments of all entries together.</summary>
    private const long MaxDirectoryText = 16 * 1024 * 1024;

    public static void ThrowIfTooLarge(Stream stream, string kind, int maxEntries)
    {
        foreach (var directory in FindDirectories(stream, kind))
        {
            Count(stream, directory, kind, maxEntries);
        }
        stream.Position = 0;
    }

    private static void Count(Stream stream, long directory, string kind, int maxEntries)
    {
        stream.Position = directory;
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
    }

    /// <summary>
    /// The directories the end of the file names: the ordinary one and that of ZIP64. Several fields of the end record can send a reader to the
    /// second one, so both are counted.
    /// </summary>
    private static List<long> FindDirectories(Stream stream, string kind)
    {
        var tail = new byte[(int)Math.Min(stream.Length, EndLength + ushort.MaxValue)];
        var start = stream.Length - tail.Length;
        stream.Position = start;
        stream.ReadExactly(tail);
        var end = tail.AsSpan().LastIndexOf("PK\u0005\u0006"u8);
        if (end < 0 || tail.Length - end < EndLength)
        {
            throw Refusals.Damaged(kind);
        }
        var directories = new List<long>();
        long offset = BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(end + 16));
        if (offset != uint.MaxValue)
        {
            directories.Add(Checked(offset, stream, kind));
        }
        // A locator directly before the end record leads to the end record of ZIP64.
        Span<byte> record = stackalloc byte[56];
        if (start + end >= LocatorLength)
        {
            stream.Position = start + end - LocatorLength;
            stream.ReadExactly(record[..LocatorLength]);
            if (record.StartsWith("PK\u0006\u0007"u8))
            {
                stream.Position = Checked(BinaryPrimitives.ReadInt64LittleEndian(record[8..]), stream, kind);
                stream.ReadExactly(record);
                directories.Add(Checked(BinaryPrimitives.ReadInt64LittleEndian(record[48..]), stream, kind));
            }
        }
        return directories.Count > 0 ? directories : throw Refusals.Damaged(kind);
    }

    private static long Checked(long offset, Stream stream, string kind) =>
        offset >= 0 && offset < stream.Length ? offset : throw Refusals.Damaged(kind);
}
