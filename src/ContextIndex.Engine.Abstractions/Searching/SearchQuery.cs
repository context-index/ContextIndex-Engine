// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Globalization;

namespace ContextIndex.Engine;

/// <summary>How a search finds passages.</summary>
public enum SearchMode
{
    /// <summary>Keyword and vector search, fused by rank. Falls back to keywords when no embedding model is usable.</summary>
    Hybrid,

    Keyword,

    Semantic,
}

/// <summary>A search over one or more collections of a store (design 3.1).</summary>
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

    /// <summary>The language of <see cref="Text"/>, when the host knows it; passed to the store's keyword search.</summary>
    public string? TextLanguage { get; init; }

    public int Offset { get; init; }

    public int Limit { get; init; } = 20;

    /// <summary>Return only the best passage of each document (<see cref="SearchHit.OtherMatchesInDocument"/> counts the others).</summary>
    public bool GroupByDocument { get; init; } = true;
}

/// <summary>
/// The only reference to a passage a host may store (design 3.5): store-internal chunk and document ids change on every rebuild.
/// </summary>
public sealed record PassageRef(string CollectionId, Guid SourceId, string DocumentKey, int Ordinal, string TextHash);

/// <summary>
/// Where a passage comes from. <see cref="Lines"/>, <see cref="Page"/> and <see cref="HeadingPath"/> are set only when the document has
/// them: the key is opaque and need not be a path.
/// </summary>
public sealed record Citation(PassageRef Passage, string Kind)
{
    public string? Title { get; init; }

    public IReadOnlyList<string>? HeadingPath { get; init; }

    public LineRange? Lines { get; init; }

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

    /// <summary>Cosine similarity with the query; null when vector search did not find it.</summary>
    public double? VectorScore { get; init; }

    /// <summary>With <see cref="SearchQuery.GroupByDocument"/>: how many more passages of the document were found.</summary>
    public int OtherMatchesInDocument { get; init; }
}

/// <summary>The answer to a <see cref="SearchQuery"/>, best hit first.</summary>
public sealed record SearchResult(IReadOnlyList<SearchHit> Hits, SearchMode ModeUsed)
{
    /// <summary>More candidates follow after this page.</summary>
    public bool HasMore { get; init; }

    /// <summary>
    /// Why the answer may be incomplete: <see cref="EngineMessageCodes.SemanticSearchUnavailable"/>,
    /// <see cref="EngineMessageCodes.SemanticSearchFailed"/>.
    /// </summary>
    public IReadOnlyList<EngineMessage> Warnings { get; init; } = [];
}
