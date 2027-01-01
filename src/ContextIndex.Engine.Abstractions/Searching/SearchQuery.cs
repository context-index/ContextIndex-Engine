// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Globalization;

namespace ContextIndex.Engine;

/// <summary>How a search finds passages.</summary>
public enum SearchMode
{
    /// <summary>Keyword and vector search, fused by rank. Falls back to keywords when no embedding model is usable.</summary>
    Hybrid,

    /// <summary>Search by words.</summary>
    Keyword,

    /// <summary>Search by meaning; needs an embedding model.</summary>
    Semantic,
}

/// <summary>The state of the collections a search used.</summary>
public enum IndexState
{
    /// <summary>No collection is being rebuilt.</summary>
    Current,

    /// <summary>
    /// At least one collection has an unfinished rebuild, running or interrupted. The answer comes from its old, complete version.
    /// </summary>
    Rebuilding,
}

/// <summary>A search over one or more collections of a store.</summary>
/// <param name="Text">The query text; at most <see cref="SearchQuery.MaxTextLength"/> UTF-16 code units.</param>
/// <param name="CollectionIds">The collections to search; at least one.</param>
/// <param name="Mode">The search mode: keyword, semantic or hybrid (the default).</param>
public sealed record SearchQuery(string Text, IReadOnlyList<string> CollectionIds, SearchMode Mode = SearchMode.Hybrid)
{
    /// <summary>The longest query text, in UTF-16 code units.</summary>
    public const int MaxTextLength = 1_000;

    /// <summary>The largest <see cref="Offset"/> + <see cref="Limit"/>; refine the query instead of paging further.</summary>
    public const int MaxWindow = 500;

    /// <summary>Only documents of these sources; null: every source.</summary>
    public IReadOnlyList<Guid>? SourceIds { get; init; }

    /// <summary>Only documents of these kinds (ordinal, open strings); null: every kind.</summary>
    public IReadOnlyList<string>? Kinds { get; init; }

    /// <summary>Only documents in these languages; null: every language.</summary>
    public IReadOnlyList<string>? Languages { get; init; }

    /// <summary>
    /// Only documents whose key (<see cref="DocumentKey"/>) begins with this text, for example <c>books/atlas/</c> for a folder of a file
    /// source; null: every key. Ordinal and case-sensitive, without wildcards. The stores narrow the candidates before
    /// <see cref="Limit"/> cuts them. Without
    /// <see cref="Storage.StoreFeature.KeyPrefixSearch"/> (protected document keys) the search throws <see cref="StoreFeatureNotSupportedException"/>.
    /// </summary>
    public string? KeyPrefix { get; init; }

    /// <summary>
    /// With <see cref="KeyPrefix"/>: true (default) matches every key that begins with it, at any depth. False matches only a key whose
    /// remainder after the prefix has no further <c>/</c> (a direct child, not a grandchild); ignored when <see cref="KeyPrefix"/> is
    /// null.
    /// </summary>
    public bool KeyPrefixRecursive { get; init; } = true;

    /// <summary>The language of <see cref="Text"/>, when the host knows it; passed to the store's keyword search.</summary>
    public string? TextLanguage { get; init; }

    /// <summary>Number of hits to skip.</summary>
    public int Offset { get; init; }

    /// <summary>Largest number of hits to return.</summary>
    public int Limit { get; init; } = 20;

    /// <summary>Return only the best passage of each document (<see cref="SearchHit.OtherMatchesInDocument"/> counts the others).</summary>
    public bool GroupByDocument { get; init; } = true;
}

/// <summary>
/// The only reference to a passage a host may store: store-internal chunk and document ids change on every rebuild.
/// </summary>
/// <param name="CollectionId">The collection.</param>
/// <param name="SourceId">The source of the document.</param>
/// <param name="DocumentKey">The key of the document within its source.</param>
/// <param name="Ordinal">The position of the passage in the document.</param>
/// <param name="TextHash">Hash of the passage text, to tell whether the passage changed.</param>
public sealed record PassageRef(string CollectionId, Guid SourceId, string DocumentKey, int Ordinal, string TextHash);

/// <summary>
/// Where a passage comes from. <see cref="Lines"/>, <see cref="Page"/> and <see cref="HeadingPath"/> are set only when the document has
/// them: the key is opaque and need not be a path.
/// </summary>
/// <param name="Passage">The passage.</param>
/// <param name="Kind">The kind of the document (for example <c>markdown</c> or <c>pdf</c>).</param>
public sealed record Citation(PassageRef Passage, string Kind)
{
    /// <summary>Title of the document, or null.</summary>
    public string? Title { get; init; }

    /// <summary>Headings above the passage, outermost first.</summary>
    public IReadOnlyList<string>? HeadingPath { get; init; }

    /// <summary>Lines of the passage, or null for documents without lines.</summary>
    public LineRange? Lines { get; init; }

    /// <summary>Page of the passage, or null for documents without pages.</summary>
    public int? Page { get; init; }

    /// <summary>
    /// The document key with its position: <c>key:12-20</c> for lines, <c>key#page=3</c> for a page without lines, otherwise the key
    /// alone. For display; use <see cref="Passage"/> to find the passage again.
    /// </summary>
    public string Location => (Lines, Page) switch
    {
        ({ } lines, _) => string.Create(CultureInfo.InvariantCulture, $"{Passage.DocumentKey}:{lines.Start}-{lines.End}"),
        (_, { } page) => string.Create(CultureInfo.InvariantCulture, $"{Passage.DocumentKey}#page={page}"),
        _ => Passage.DocumentKey,
    };
}

/// <summary>A found passage.</summary>
/// <param name="Citation">Where the passage comes from.</param>
/// <param name="Text">The text of the passage.</param>
public sealed record SearchHit(Citation Citation, string Text)
{
    /// <summary>Store-internal id, valid until the next write of the document; never store it.</summary>
    public required long DocumentId { get; init; }

    /// <summary>Store-internal id, valid until the next write of the document; never store it.</summary>
    public required long ChunkId { get; init; }

    /// <summary>Fused relevance relative to the best candidate of the query, which has 1. Not comparable between queries.</summary>
    public required double Score { get; init; }

    /// <summary>Which search found the passage: <see cref="SearchMode.Hybrid"/> means both.</summary>
    public required SearchMode MatchedBy { get; init; }

    /// <summary>The store's keyword score (comparable only within one store and query); null when keywords did not find it.</summary>
    public double? KeywordScore { get; init; }

    /// <summary>Cosine similarity with the query (comparable only between hits of one embedding model); null when vector search did not find it.</summary>
    public double? VectorScore { get; init; }

    /// <summary>With <see cref="SearchQuery.GroupByDocument"/>: how many more passages of the document were found.</summary>
    public int OtherMatchesInDocument { get; init; }

    /// <summary>
    /// The pages of the hit's document without a text layer (<see cref="StoredDocument.PagesWithoutTextLayer"/>): what they say was not
    /// searched. Empty for most documents.
    /// </summary>
    public IReadOnlyList<int> PagesWithoutTextLayer { get; init; } = [];

    /// <summary>
    /// The page of this passage has (almost) no text layer: the passage is only the little text the picture carries, such as a stamp, and
    /// the page needs text recognition (OCR).
    /// </summary>
    public bool PageLacksTextLayer => Citation.Page is { } page && PagesWithoutTextLayer.Contains(page);
}

/// <summary>The answer to a <see cref="SearchQuery"/>, best hit first.</summary>
/// <param name="Hits">The hits, best first.</param>
/// <param name="ModeUsed">The mode the search ran in; it can differ from the requested one when vectors are not available.</param>
public sealed record SearchResult(IReadOnlyList<SearchHit> Hits, SearchMode ModeUsed)
{
    /// <summary>More candidates follow after this page.</summary>
    public bool HasMore { get; init; }

    /// <summary>
    /// Why the answer may be incomplete: <see cref="EngineMessageCodes.SemanticSearchUnavailable"/>,
    /// <see cref="EngineMessageCodes.SemanticSearchFailed"/>.
    /// </summary>
    public IReadOnlyList<EngineMessage> Warnings { get; init; } = [];

    /// <summary>Whether a searched collection is being rebuilt.</summary>
    public IndexState State { get; init; }
}

/// <summary>Where the passage of a stored <see cref="PassageRef"/> is now.</summary>
public enum PassageMatch
{
    /// <summary>At its old position.</summary>
    Exact,

    /// <summary>The same text at another position of the same document.</summary>
    Moved,

    /// <summary>The document is gone or no longer has a passage with this text.</summary>
    Missing,
}

/// <summary>The answer to the question where a stored passage is now.</summary>
/// <param name="Match">What was found.</param>
/// <param name="Passage">The current reference, to be stored in place of the old one; null when it is missing.</param>
public sealed record PassageResolution(PassageMatch Match, PassageRef? Passage);
