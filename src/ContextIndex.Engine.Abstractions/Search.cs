// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine;

/// <summary>Which documents a search may return. Kinds are compared ordinal (open strings).</summary>
/// <param name="CollectionIds">The collections to search; at least one.</param>
public sealed record SearchFilter(IReadOnlyList<string> CollectionIds)
{
    /// <summary>Only these sources; null: every source.</summary>
    public IReadOnlyList<Guid>? SourceIds { get; init; }

    /// <summary>Only these document kinds; null: every kind.</summary>
    public IReadOnlyList<string>? Kinds { get; init; }

    /// <summary>Only these languages; null: every language.</summary>
    public IReadOnlyList<string>? Languages { get; init; }

    /// <summary>
    /// Only documents whose key begins with this text (ordinal, case-sensitive, no wildcards); null: every key. A valid prefix keeps the
    /// rules of <see cref="DocumentKey"/>. A store applies it before it limits its hits. The engine drops the other hits of a store that
    /// ignores it, so such a store answers with too few.
    /// </summary>
    public string? KeyPrefix { get; init; }

    /// <summary>
    /// With <see cref="KeyPrefix"/>: true (default) matches every key that begins with it, at any depth. False matches only a key whose
    /// remainder after the prefix has no further <c>/</c> (a direct child, not a grandchild); ignored when <see cref="KeyPrefix"/> is
    /// null.
    /// </summary>
    public bool KeyPrefixRecursive { get; init; } = true;
}

/// <summary>
/// A keyword query. The engine passes both the original text and the normalised terms; a store may use either.
/// </summary>
/// <param name="OriginalText">The query as the user typed it.</param>
/// <param name="Terms">The normalised terms of the query.</param>
/// <param name="Filter">Which documents may be returned.</param>
public sealed record KeywordQuery(string OriginalText, IReadOnlyList<string> Terms, SearchFilter Filter)
{
    /// <summary>Language of the query text, or null when unknown.</summary>
    public string? Language { get; init; }

    /// <summary>
    /// Beginnings of words, normalised like <see cref="Terms"/>: "ord" finds "ord", "order" and "orders". They are searched besides
    /// <see cref="Terms"/>, and a passage needs only one term of either list. All words with the beginning count as occurrences of one term. Of
    /// a term with several words only the last one is a beginning. The text is never query syntax: a "*" or a quotation mark in it
    /// separates words, as in <see cref="Terms"/>. <see cref="Storage.ValueProtectingIndexStore"/> finds only whole words. A store that does not
    /// know this property finds nothing for it. Default: none.
    /// </summary>
    public IReadOnlyList<string> PrefixTerms { get; init; } = [];

    /// <summary>Largest number of hits to return.</summary>
    public int Limit { get; init; } = 20;

    /// <summary>
    /// Leaves out the terms that are in more passages than <see cref="CommonTermLimit"/>: such a word ("the", "of") says nothing about what is
    /// asked. The passages are those of the store, or only those of the searched collections when the store counts them apart. A term of
    /// <see cref="PrefixTerms"/> is in every passage that has a word with this beginning. A term that is in no passage is not common. When every
    /// term is common, all are searched. The engine sets it in a hybrid search, where each hit moves a passage up. A store that ignores it is
    /// correct, but its hybrid results are worse.
    /// </summary>
    public bool LeaveOutCommonTerms { get; init; }

    /// <summary>The most passages a term may be in without being common: a tenth of all, and never fewer than 10.</summary>
    /// <param name="passages">The passages of the store or of the searched collections (<see cref="LeaveOutCommonTerms"/>).</param>
    public static long CommonTermLimit(long passages) => Math.Max(10, passages / 10);
}

/// <summary>A keyword hit. Higher <see cref="Score"/> is better; ties are ordered by <see cref="ChunkId"/>.</summary>
/// <param name="ChunkId">Store-internal id of the passage.</param>
/// <param name="DocumentId">Store-internal id of its document.</param>
/// <param name="SourceId">The source of the document.</param>
/// <param name="DocumentKey">The key of the document within its source.</param>
/// <param name="Kind">The kind of the document.</param>
/// <param name="Score">The store's keyword score; higher is better.</param>
public sealed record KeywordHit(long ChunkId, long DocumentId, Guid SourceId, string DocumentKey, string Kind, double Score);

/// <summary>A vector query against one embedding model.</summary>
/// <param name="Model">The embedding model the vector comes from; only vectors of this model are compared.</param>
/// <param name="Vector">The vector of the query.</param>
/// <param name="Limit">Largest number of hits to return.</param>
/// <param name="Filter">Which documents may be returned.</param>
public sealed record VectorQuery(string Model, ReadOnlyMemory<float> Vector, int Limit, SearchFilter Filter);

/// <summary>A vector hit: cosine similarity, higher is better; ties are ordered by <see cref="ChunkId"/>.</summary>
/// <param name="ChunkId">Store-internal id of the passage.</param>
/// <param name="DocumentId">Store-internal id of its document.</param>
/// <param name="SourceId">The source of the document.</param>
/// <param name="Kind">The kind of the document.</param>
/// <param name="Score">Cosine similarity with the query; higher is better.</param>
public sealed record VectorHit(long ChunkId, long DocumentId, Guid SourceId, string Kind, double Score);

/// <summary>A chunk that has no vector for a model yet.</summary>
/// <param name="ChunkId">Store-internal id of the passage.</param>
/// <param name="DocumentId">Store-internal id of its document.</param>
/// <param name="Text">The text of the passage, as shown to users.</param>
/// <param name="SearchText">The normalised text for keyword search, or null when the store indexes <paramref name="Text"/>.</param>
/// <param name="TextHash">Hash of the passage text; it ties a vector to the text it was computed from.</param>
public sealed record PendingChunk(long ChunkId, long DocumentId, string Text, string? SearchText, string TextHash)
{
    /// <summary>Title of the document, or null. It is embedded with the passage.</summary>
    public string? Title { get; init; }

    /// <summary>Headings above the passage, outermost first, or null. They are embedded with the passage.</summary>
    public IReadOnlyList<string>? HeadingPath { get; init; }
}

/// <summary>One page of pending chunks, ordered by chunk id.</summary>
/// <param name="Items">The chunks of this page, ordered by chunk id.</param>
/// <param name="NextCursor">The cursor of the next page; null on the last page.</param>
public sealed record PendingChunkPage(IReadOnlyList<PendingChunk> Items, long? NextCursor);

/// <summary>A vector to store for a chunk.</summary>
/// <param name="ChunkId">Store-internal id of the passage the vector belongs to.</param>
/// <param name="Vector">The vector.</param>
public sealed record ChunkEmbedding(long ChunkId, ReadOnlyMemory<float> Vector);

/// <summary>A stored vector with the fields vector search filters on.</summary>
/// <param name="ChunkId">Store-internal id of the passage.</param>
/// <param name="DocumentId">Store-internal id of its document.</param>
/// <param name="SourceId">The source of the document.</param>
/// <param name="Kind">The kind of the document.</param>
/// <param name="Language">The language of the document, or null when unknown.</param>
/// <param name="Vector">The vector.</param>
public sealed record StoredVector(
    long ChunkId,
    long DocumentId,
    Guid SourceId,
    string Kind,
    string? Language,
    ReadOnlyMemory<float> Vector);

/// <summary>One page of stored vectors, ordered by chunk id, without gaps or duplicates.</summary>
/// <param name="Items">The vectors of this page, ordered by chunk id.</param>
/// <param name="NextCursor">The cursor of the next page; null on the last page.</param>
public sealed record VectorPage(IReadOnlyList<StoredVector> Items, long? NextCursor);
