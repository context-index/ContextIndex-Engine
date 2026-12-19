// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine;

/// <summary>Which documents a search may return. Kinds are compared ordinal (open strings, design 3.2).</summary>
public sealed record SearchFilter(IReadOnlyList<string> CollectionIds)
{
    public IReadOnlyList<Guid>? SourceIds { get; init; }

    public IReadOnlyList<string>? Kinds { get; init; }

    public IReadOnlyList<string>? Languages { get; init; }
}

/// <summary>
/// A keyword query (design 3.3, Q5). The engine passes both the original text and the normalised terms; a store may use either.
/// </summary>
public sealed record KeywordQuery(string OriginalText, IReadOnlyList<string> Terms, SearchFilter Filter)
{
    public string? Language { get; init; }

    public int Limit { get; init; } = 20;
}

/// <summary>A keyword hit. Higher <see cref="Score"/> is better; ties are ordered by <see cref="ChunkId"/>.</summary>
public sealed record KeywordHit(long ChunkId, long DocumentId, Guid SourceId, string DocumentKey, string Kind, double Score);

/// <summary>A vector query against one embedding model.</summary>
public sealed record VectorQuery(string Model, ReadOnlyMemory<float> Vector, int Limit, SearchFilter Filter);

/// <summary>A vector hit: cosine similarity, higher is better; ties are ordered by <see cref="ChunkId"/>.</summary>
public sealed record VectorHit(long ChunkId, long DocumentId, Guid SourceId, string Kind, double Score);

/// <summary>A chunk that has no vector for a model yet.</summary>
public sealed record PendingChunk(long ChunkId, long DocumentId, string Text, string? SearchText, string TextHash);

/// <summary>One page of pending chunks, ordered by chunk id.</summary>
public sealed record PendingChunkPage(IReadOnlyList<PendingChunk> Items, long? NextCursor);

/// <summary>A vector to store for a chunk.</summary>
public sealed record ChunkEmbedding(long ChunkId, ReadOnlyMemory<float> Vector);

/// <summary>A stored vector with the fields vector search filters on.</summary>
public sealed record StoredVector(
    long ChunkId,
    long DocumentId,
    Guid SourceId,
    string Kind,
    string? Language,
    ReadOnlyMemory<float> Vector);

/// <summary>One page of stored vectors, ordered by chunk id, without gaps or duplicates.</summary>
public sealed record VectorPage(IReadOnlyList<StoredVector> Items, long? NextCursor);
