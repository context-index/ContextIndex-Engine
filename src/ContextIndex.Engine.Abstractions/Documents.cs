// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine;

/// <summary>
/// A document as the engine writes it to a store (design 3.2). Nothing here requires a path, a line, a file hash or a file system:
/// files, database objects and books fit the same model. The identity is (<see cref="CollectionId"/>, <see cref="SourceId"/>,
/// <see cref="Key"/>).
/// </summary>
public sealed record IndexDocument
{
    public required string CollectionId { get; init; }

    public required Guid SourceId { get; init; }

    /// <summary>Opaque key, unique per source (<see cref="DocumentKey"/>).</summary>
    public required string Key { get; init; }

    /// <summary>Open kind string (<see cref="DocumentKind"/>).</summary>
    public required string Kind { get; init; }

    /// <summary>Engine-computed SHA-256 of the extracted text (<see cref="Engine.ContentHash"/>).</summary>
    public required string ContentHash { get; init; }

    /// <summary>Opaque token from the connector, or null (<see cref="Engine.ChangeToken"/>).</summary>
    public string? ChangeToken { get; init; }

    public string? Title { get; init; }

    public string? Language { get; init; }

    /// <summary>Identifies the analyzer (and its version) that produced the chunks; a change forces re-chunking.</summary>
    public string? AnalyzerFingerprint { get; init; }

    /// <summary>Free string attributes (ordinal keys).</summary>
    public IReadOnlyDictionary<string, string>? Attributes { get; init; }

    /// <summary>Chunks (passages), ordinals non-negative and strictly increasing.</summary>
    public IReadOnlyList<DocumentChunk> Chunks { get; init; } = [];
}

/// <summary>A chunk (passage) of a document. <see cref="Lines"/>, <see cref="HeadingPath"/> and <see cref="Page"/> are optional.</summary>
public sealed record DocumentChunk
{
    public DocumentChunk(int ordinal, string text, string? searchText = null, string? textHash = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        Ordinal = ordinal;
        Text = text;
        SearchText = searchText;
        TextHash = textHash ?? Engine.ContentHash.Compute(text);
    }

    public int Ordinal { get; init; }

    /// <summary>The text shown to users; round-trips byte-exact through every store.</summary>
    public string Text { get; init; }

    /// <summary>Normalised text for keyword search (null: the store indexes <see cref="Text"/>).</summary>
    public string? SearchText { get; init; }

    /// <summary>SHA-256 of <see cref="Text"/> (<see cref="Engine.ContentHash"/>).</summary>
    public string TextHash { get; init; }

    public LineRange? Lines { get; init; }

    public IReadOnlyList<string>? HeadingPath { get; init; }

    public int? Page { get; init; }
}

/// <summary>An inclusive, 1-based line range.</summary>
public readonly record struct LineRange(int Start, int End);

/// <summary>What a store knows about a document's revision (design 3.2): used to skip unchanged documents.</summary>
public sealed record DocumentState(
    Guid SourceId,
    string Key,
    string? ChangeToken,
    string ContentHash,
    string? AnalyzerFingerprint);

/// <summary>Sets only the change token of a stored document (its content hash is unchanged).</summary>
public sealed record RevisionUpdate(Guid SourceId, string Key, string? ChangeToken);

/// <summary>A document as a store returns it. <see cref="Id"/> is store-internal and changes on every rebuild.</summary>
public sealed record StoredDocument
{
    public required long Id { get; init; }

    public required string CollectionId { get; init; }

    public required Guid SourceId { get; init; }

    public required string Key { get; init; }

    public required string Kind { get; init; }

    public required string ContentHash { get; init; }

    public string? ChangeToken { get; init; }

    public string? Title { get; init; }

    public string? Language { get; init; }

    public string? AnalyzerFingerprint { get; init; }

    public IReadOnlyDictionary<string, string> Attributes { get; init; } = new Dictionary<string, string>(StringComparer.Ordinal);

    public required int ChunkCount { get; init; }
}

/// <summary>A chunk as a store returns it.</summary>
public sealed record StoredChunk
{
    public required long Id { get; init; }

    public required long DocumentId { get; init; }

    public required int Ordinal { get; init; }

    public required string Text { get; init; }

    public string? SearchText { get; init; }

    public required string TextHash { get; init; }

    public LineRange? Lines { get; init; }

    public IReadOnlyList<string>? HeadingPath { get; init; }

    public int? Page { get; init; }
}

/// <summary>Filter and page of <c>ListDocumentsAsync</c>. <see cref="AfterId"/> is the cursor of the previous page.</summary>
public sealed record DocumentListQuery(string CollectionId)
{
    public Guid? SourceId { get; init; }

    public string? Kind { get; init; }

    public string? Language { get; init; }

    public long? AfterId { get; init; }

    public int Limit { get; init; } = 100;
}

/// <summary>One page of documents, ordered by id; <see cref="NextCursor"/> is null on the last page.</summary>
public sealed record DocumentPage(IReadOnlyList<StoredDocument> Items, long? NextCursor);

/// <summary>A section (heading path) of a document and the ordinal of its first chunk.</summary>
public sealed record DocumentSection(IReadOnlyList<string> HeadingPath, int FirstOrdinal);

/// <summary>A document the store did not write, and why.</summary>
public sealed record DocumentRejection(string? CollectionId, Guid SourceId, string? Key, EngineMessage Reason);

/// <summary>Result of a document write: how many documents were written and which were rejected before the store was called.</summary>
public sealed record UpsertResult(int Written, IReadOnlyList<DocumentRejection> Rejected)
{
    public static readonly UpsertResult Empty = new(0, []);
}
