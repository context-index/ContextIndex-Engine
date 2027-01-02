// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Facts;

namespace ContextIndex.Engine;

/// <summary>
/// A document as the engine writes it to a store. Nothing here requires a path, a line, a file hash or a file system:
/// files, database objects and books fit the same model. The identity is (<see cref="CollectionId"/>, <see cref="SourceId"/>,
/// <see cref="Key"/>).
/// </summary>
public sealed record IndexDocument
{
    /// <summary>The collection the document belongs to.</summary>
    public required string CollectionId { get; init; }

    /// <summary>The source the document comes from.</summary>
    public required Guid SourceId { get; init; }

    /// <summary>Opaque key, unique per source (<see cref="DocumentKey"/>).</summary>
    public required string Key { get; init; }

    /// <summary>Open kind string (<see cref="DocumentKind"/>).</summary>
    public required string Kind { get; init; }

    /// <summary>Engine-computed SHA-256 of the extracted text (<see cref="Engine.ContentHash"/>).</summary>
    public required string ContentHash { get; init; }

    /// <summary>Opaque token from the connector, or null (<see cref="Engine.ChangeToken"/>).</summary>
    public string? ChangeToken { get; init; }

    /// <summary>Title to show, or null.</summary>
    public string? Title { get; init; }

    /// <summary>Language of the document, or null when unknown.</summary>
    public string? Language { get; init; }

    /// <summary>Identifies the analyzer (and its version) that produced the chunks; a change forces re-chunking.</summary>
    public string? AnalyzerFingerprint { get; init; }

    /// <summary>Free string attributes (ordinal keys).</summary>
    public IReadOnlyDictionary<string, string>? Attributes { get; init; }

    /// <summary>Chunks (passages), ordinals non-negative and strictly increasing.</summary>
    public IReadOnlyList<DocumentChunk> Chunks { get; init; } = [];

    /// <summary>
    /// Facts to write in the same transaction, at most one set per producer; null: none. When content hash and analyzer fingerprint are those
    /// of the stored document, the sets replace those of the same producers and the others stay. Otherwise all older sets of the document go,
    /// and only these remain. A store without <see cref="Storage.StoreFeature.Facts"/> refuses a write with sets; an import leaves them out.
    /// </summary>
    public IReadOnlyList<FactSet>? FactSets { get; init; }

    /// <summary>
    /// Set by <see cref="Storage.ValueProtectingIndexStore"/>: <see cref="Key"/> is the cipher text of a key that was already checked, and may be
    /// longer than <see cref="DocumentKey.MaxLength"/>.
    /// </summary>
    internal bool IsKeyProtected { get; init; }
}

/// <summary>A chunk (passage) of a document. <see cref="Lines"/>, <see cref="HeadingPath"/> and <see cref="Page"/> are optional.</summary>
public sealed record DocumentChunk
{
    /// <summary>Creates a passage. Without <paramref name="textHash"/> the hash is computed from the text.</summary>
    public DocumentChunk(int ordinal, string text, string? searchText = null, string? textHash = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        Ordinal = ordinal;
        Text = text;
        SearchText = searchText;
        TextHash = textHash ?? Engine.ContentHash.Compute(text);
    }

    /// <summary>Position in the document; strictly increasing, gaps are allowed.</summary>
    public int Ordinal { get; init; }

    /// <summary>The text shown to users; round-trips byte-exact through every store.</summary>
    public string Text { get; init; }

    /// <summary>Normalised text for keyword search (null: the store indexes <see cref="Text"/>).</summary>
    public string? SearchText { get; init; }

    /// <summary>SHA-256 of <see cref="Text"/> (<see cref="Engine.ContentHash"/>).</summary>
    public string TextHash { get; init; }

    /// <summary>Lines of the passage, or null for documents without lines.</summary>
    public LineRange? Lines { get; init; }

    /// <summary>Headings above the passage, outermost first.</summary>
    public IReadOnlyList<string>? HeadingPath { get; init; }

    /// <summary>Page of the passage, or null for documents without pages.</summary>
    public int? Page { get; init; }
}

/// <summary>An inclusive, 1-based line range.</summary>
/// <param name="Start">First line, 1-based.</param>
/// <param name="End">Last line, 1-based; not before <paramref name="Start"/>.</param>
public readonly record struct LineRange(int Start, int End);

/// <summary>What a store knows about a document's revision: used to skip unchanged documents.</summary>
/// <param name="SourceId">The source the document belongs to.</param>
/// <param name="Key">The document key within the source.</param>
/// <param name="ChangeToken">The change token of the last write (for example size and time of a file), or null when the source gives none.</param>
/// <param name="ContentHash">Hash of the extracted content.</param>
/// <param name="AnalyzerFingerprint">Identifies the analyzer and its settings that read the document, or null when none did; a different fingerprint means the document is read again.</param>
public sealed record DocumentState(
    Guid SourceId,
    string Key,
    string? ChangeToken,
    string ContentHash,
    string? AnalyzerFingerprint);

/// <summary>Sets only the change token of a stored document (its content hash is unchanged).</summary>
/// <param name="SourceId">The source the document belongs to.</param>
/// <param name="Key">The document key within the source.</param>
/// <param name="ChangeToken">The new change token, or null for none.</param>
public sealed record RevisionUpdate(Guid SourceId, string Key, string? ChangeToken);

/// <summary>A heading of a document (<see cref="StoredDocument.Headings"/>).</summary>
/// <param name="Order">0-based position among the headings of the document.</param>
/// <param name="Level">The depth the format gives the heading: the number of <c>#</c> in Markdown, the level of the Word heading style; 1 is the top.</param>
/// <param name="Title">The text of the heading.</param>
/// <param name="ChunkOrdinal">The <see cref="DocumentChunk.Ordinal"/> of the passage in which the heading line begins.</param>
public sealed record DocumentHeading(int Order, int Level, string Title, int ChunkOrdinal)
{
    /// <summary>
    /// 1-based line of the source where the heading begins, as <see cref="DocumentChunk.Lines"/>; 0 when it is not known (a document
    /// indexed before this field existed, read again only when it changes).
    /// </summary>
    public int Line { get; init; }
}

/// <summary>A document as a store returns it. <see cref="Id"/> is store-internal and changes on every rebuild.</summary>
public sealed record StoredDocument
{
    /// <summary>Store-internal id; it changes when the index is rebuilt.</summary>
    public required long Id { get; init; }

    /// <summary>The collection the document belongs to.</summary>
    public required string CollectionId { get; init; }

    /// <summary>The source the document comes from.</summary>
    public required Guid SourceId { get; init; }

    /// <summary>Key of the document in its source (<see cref="DocumentKey"/>).</summary>
    public required string Key { get; init; }

    /// <summary>Kind of the document (<see cref="DocumentKind"/>).</summary>
    public required string Kind { get; init; }

    /// <summary>Hash of the extracted text (<see cref="Engine.ContentHash"/>).</summary>
    public required string ContentHash { get; init; }

    /// <summary>Change token of the indexed revision, or null.</summary>
    public string? ChangeToken { get; init; }

    /// <summary>Title to show, or null.</summary>
    public string? Title { get; init; }

    /// <summary>Language of the document, or null when unknown.</summary>
    public string? Language { get; init; }

    /// <summary>Identifies the analyzer that extracted the text, or null.</summary>
    public string? AnalyzerFingerprint { get; init; }

    /// <summary>Values the connector or analyzer attached to the document.</summary>
    public IReadOnlyDictionary<string, string> Attributes { get; init; } = new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>Number of passages.</summary>
    public required int ChunkCount { get; init; }

    /// <summary>
    /// The numbers of the pages that are pictures without a text layer (<see cref="Analysis.AnalyzedDocument.PagesWithoutTextLayer"/>), in
    /// ascending order; empty for most documents. A host runs text recognition (OCR) on these pages. A document of such pages only has no
    /// passages. Read from <see cref="Attributes"/>.
    /// </summary>
    public IReadOnlyList<int> PagesWithoutTextLayer => PageNumbers.Read(Attributes);

    /// <summary>
    /// Every heading of the document, in document order, however the text was cut into passages: for the
    /// headings of Markdown (<c>#</c>; underlined ones with the Markdown analyzer), of Word documents (heading styles and outline levels) and
    /// of PDF documents (bookmarks that point into the document), and of every other analyzer whose text is not the source text, such as
    /// HTML. Declarations in source code are no headings here (<c>GetSectionsAsync</c> lists them). At most 20,000 per document, titles up
    /// to 300 characters.
    /// Empty also for a document that was indexed before the engine recorded headings: it gets them when it is read again, for example by a
    /// rebuild. Read from <see cref="Attributes"/>.
    /// </summary>
    public IReadOnlyList<DocumentHeading> Headings => HeadingList.Read(Attributes);
}

/// <summary>A chunk as a store returns it.</summary>
public sealed record StoredChunk
{
    /// <summary>Store-internal id; it changes when the index is rebuilt.</summary>
    public required long Id { get; init; }

    /// <summary>Store-internal id of the document.</summary>
    public required long DocumentId { get; init; }

    /// <summary>Position in the document.</summary>
    public required int Ordinal { get; init; }

    /// <summary>The text of the passage.</summary>
    public required string Text { get; init; }

    /// <summary>Text for the keyword index when it differs from <see cref="Text"/>, or null.</summary>
    public string? SearchText { get; init; }

    /// <summary>Hash of the text.</summary>
    public required string TextHash { get; init; }

    /// <summary>Lines of the passage, or null for documents without lines.</summary>
    public LineRange? Lines { get; init; }

    /// <summary>Headings above the passage, outermost first.</summary>
    public IReadOnlyList<string>? HeadingPath { get; init; }

    /// <summary>Page of the passage, or null for documents without pages.</summary>
    public int? Page { get; init; }
}

/// <summary>Filter and page of <c>ListDocumentsAsync</c>. <see cref="AfterId"/> is the cursor of the previous page.</summary>
/// <param name="CollectionId">The collection to list.</param>
public sealed record DocumentListQuery(string CollectionId)
{
    /// <summary>Only documents of this source; null: every source.</summary>
    public Guid? SourceId { get; init; }

    /// <summary>Only documents of this kind; null: every kind.</summary>
    public string? Kind { get; init; }

    /// <summary>Only documents in this language; null: every language.</summary>
    public string? Language { get; init; }

    /// <summary>Continue after this document id; null: from the start.</summary>
    public long? AfterId { get; init; }

    /// <summary>Largest number of documents to return.</summary>
    public int Limit { get; init; } = 100;
}

/// <summary>One page of documents, ordered by id; <see cref="NextCursor"/> is null on the last page.</summary>
/// <param name="Items">The documents of this page, ordered by id.</param>
/// <param name="NextCursor">Pass it as <see cref="DocumentListQuery.AfterId"/> to get the next page; null on the last page.</param>
public sealed record DocumentPage(IReadOnlyList<StoredDocument> Items, long? NextCursor);

/// <summary>A section (heading path) of a document and the ordinal of its first chunk.</summary>
/// <param name="HeadingPath">The headings above the section, outermost first.</param>
/// <param name="FirstOrdinal">The ordinal of the first chunk of the section.</param>
public sealed record DocumentSection(IReadOnlyList<string> HeadingPath, int FirstOrdinal)
{
    /// <summary>
    /// The depth of the section: 1 for a top section, 2 for one inside it, and so on (the number of headings in <see cref="HeadingPath"/>). It
    /// counts nesting, not the markup: a <c>###</c> heading directly below a <c>#</c> heading has level 2.
    /// </summary>
    public int Level => HeadingPath.Count;

    /// <summary>
    /// The lines of the section with its subsections: from the first line of its first passage to the last line of the last passage before a
    /// section outside it begins. Null when a passage of the section has no line range (<see cref="DocumentChunk.Lines"/>), for example for
    /// documents whose text is not the text of the source, or when the store does not report it.
    /// </summary>
    public LineRange? Lines { get; init; }
}

/// <summary>A document the store did not write, and why.</summary>
/// <param name="CollectionId">The collection, or null when the write named none.</param>
/// <param name="SourceId">The source of the document.</param>
/// <param name="Key">The document key, or null when it had none.</param>
/// <param name="Reason">Why the document was refused (a code of <see cref="EngineMessageCodes"/>).</param>
public sealed record DocumentRejection(string? CollectionId, Guid SourceId, string? Key, EngineMessage Reason);

/// <summary>Result of a document write: how many documents were written and which were rejected before the store was called.</summary>
/// <param name="Written">Number of documents written.</param>
/// <param name="Rejected">The documents that were refused before the store was called.</param>
public sealed record UpsertResult(int Written, IReadOnlyList<DocumentRejection> Rejected)
{
    /// <summary>Nothing written, nothing rejected.</summary>
    public static readonly UpsertResult Empty = new(0, []);
}
