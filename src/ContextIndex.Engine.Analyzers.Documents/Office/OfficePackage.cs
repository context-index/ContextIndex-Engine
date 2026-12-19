// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.IO.Compression;
using ContextIndex.Engine.Sources;

namespace ContextIndex.Engine.Analyzers.Documents.Office;

/// <summary>A relationship to a part of the same file; <paramref name="Type"/> is the last segment of its type.</summary>
internal sealed record Relationship(string Type, string Target);

/// <summary>
/// An open Office file: a ZIP archive of XML parts connected by relationships. Nothing is written to the disk, no external relationship
/// is followed, and only the parts that are asked for are unpacked.
/// </summary>
internal sealed class OfficePackage : IDisposable
{
    /// <summary>Size of a part that only describes others (relationships, styles, the list of sheets).</summary>
    private const long MaxDescriptionCharacters = 16 * 1024 * 1024;

    private const int MaxRelationships = 100_000;

    private readonly ZipArchive _archive;
    private readonly Dictionary<string, ZipArchiveEntry> _parts = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Relationship> _root;
    private readonly string _kind;
    private readonly DocumentAnalyzerOptions _options;
    private readonly CancellationToken _cancellationToken;
    private long _unpacked;

    private OfficePackage(ZipArchive archive, string kind, DocumentAnalyzerOptions options, CancellationToken cancellationToken)
    {
        _archive = archive;
        _kind = kind;
        _options = options;
        _cancellationToken = cancellationToken;
        foreach (var entry in archive.Entries)
        {
            _parts.TryAdd(entry.FullName.Replace('\\', '/').TrimStart('/'), entry);
        }
        _root = Relationships("");
        MainPart = _root.Values.FirstOrDefault(r => r.Type == "officeDocument")?.Target ?? throw Refusals.Damaged(kind);
    }

    /// <summary>The part with the document, presentation or workbook.</summary>
    public string MainPart { get; }

    public static OfficePackage Open(string kind, SourceContent content, DocumentAnalyzerOptions options, CancellationToken cancellationToken)
    {
        var stream = content.Stream ?? throw Refusals.Damaged(kind);
        Span<byte> start = stackalloc byte[8];
        var read = stream.ReadAtLeast(start, start.Length, throwOnEndOfStream: false);
        if (read == start.Length && start.SequenceEqual((ReadOnlySpan<byte>)[0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1]))
        {
            // A file with a password is an OLE container around the encrypted archive.
            throw Refusals.Encrypted(kind);
        }
        if (!start[..read].StartsWith("PK\u0003\u0004"u8))
        {
            throw Refusals.Damaged(kind);
        }
        ZipDirectory.ThrowIfTooLarge(stream, kind, options.MaxArchiveEntries);
        var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
        try
        {
            return new OfficePackage(archive, kind, options, cancellationToken);
        }
        catch
        {
            archive.Dispose();
            throw;
        }
    }

    public void Dispose() => _archive.Dispose();

    /// <summary>Opens a part with content, or returns null when it is missing.</summary>
    public PartReader? Part(string name) => Open(name, _options.MaxUnpackedBytes);

    /// <summary>Opens a part that only describes others, or returns null when it is missing.</summary>
    public PartReader? Description(string name) => Open(name, MaxDescriptionCharacters);

    /// <summary>The relationships of a part to other parts of the file by id; those of the whole file for an empty name.</summary>
    public Dictionary<string, Relationship> Relationships(string part)
    {
        var folder = part[..(part.LastIndexOf('/') + 1)];
        var relationships = new Dictionary<string, Relationship>(StringComparer.Ordinal);
        using var reader = Description($"{folder}_rels/{part[folder.Length..]}.rels");
        while (reader is not null && reader.Read())
        {
            if (!reader.IsStart || reader.Name != "Relationship" || reader.Attribute("TargetMode") == "External"
                || reader.Attribute("Id") is not { } id || reader.Attribute("Type") is not { } type
                || reader.Attribute("Target") is not { } target)
            {
                continue;
            }
            if (relationships.Count >= MaxRelationships)
            {
                throw Refusals.TooComplex(_kind, "Relationships", MaxRelationships);
            }
            relationships[id] = new Relationship(type[(type.LastIndexOf('/') + 1)..], Resolve(folder, target));
        }
        return relationships;
    }

    /// <summary>The title in the properties of the file.</summary>
    public string? Title()
    {
        if (_root.Values.FirstOrDefault(r => r.Type == "core-properties") is not { } properties)
        {
            return null;
        }
        using var reader = Description(properties.Target);
        while (reader is not null && reader.Read())
        {
            if (reader is { IsStart: true, IsEmpty: false, Name: "title" } && reader.Read() && reader.Text is { } title)
            {
                title = string.Join(' ', title.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
                return title.Length is > 0 and <= StructuredTextBuilder.MaxHeadingLength ? title : null;
            }
        }
        return null;
    }

    private PartReader? Open(string name, long maxCharacters)
    {
        if (!_parts.TryGetValue(name, out var entry))
        {
            return null;
        }
        // What the directory says first, then what is really unpacked: the directory may lie.
        ThrowIfTooLarge(_unpacked + entry.Length);
        return new PartReader(entry.Open(), _kind, maxCharacters, characters => ThrowIfTooLarge(_unpacked += characters), _cancellationToken);
    }

    private void ThrowIfTooLarge(long unpacked)
    {
        if (unpacked > _options.MaxUnpackedBytes)
        {
            throw Refusals.TooComplex(_kind, nameof(DocumentAnalyzerOptions.MaxUnpackedBytes), _options.MaxUnpackedBytes);
        }
    }

    /// <summary>The name of a part from the target of a relationship, which is relative to the folder of its source or starts with '/'.</summary>
    private static string Resolve(string folder, string target)
    {
        var segments = new List<string>();
        var path = target.Replace('\\', '/');
        foreach (var segment in (path.StartsWith('/') ? path : folder + path).Split('/'))
        {
            if (segment == ".." && segments.Count > 0)
            {
                segments.RemoveAt(segments.Count - 1);
            }
            else if (segment is not ("" or "." or ".."))
            {
                segments.Add(Uri.UnescapeDataString(segment));
            }
        }
        return string.Join('/', segments);
    }
}
