// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Facts;

/// <summary>Which relations of a thing a walk follows.</summary>
public enum FactDirection
{
    /// <summary>Relations from the thing and relations to it.</summary>
    Both = 0,

    /// <summary>Only relations whose key is the thing.</summary>
    Outgoing = 1,

    /// <summary>Only relations that lead to the thing.</summary>
    Incoming = 2,
}

/// <summary>A thing in a walk: a key in a collection.</summary>
/// <param name="CollectionId">The collection.</param>
/// <param name="Key">The key (<see cref="DocumentFact.Key"/>).</param>
public sealed record FactNode(string CollectionId, string Key);

/// <summary>
/// A walk along relations, level by level from the start.
/// <list type="bullet">
/// <item>A relation leads to its link; without one to the declarations of its target in its own collection, and when there are none, to
/// those in the other collections of <see cref="Filter"/>.</item>
/// <item>A target that nothing declares is reported in the collection of the relation (or of its link), and the walk does not go on from
/// there.</item>
/// <item>A link to a collection outside <see cref="Filter"/> is not shown: the relation is reported from its own side with
/// <see cref="StoredFact.IsLinkHidden"/>, and the walk does not follow it.</item>
/// </list>
/// </summary>
/// <param name="Filter">The collections, sources, kinds and languages of the documents whose facts are read. Give what the reader may see.</param>
/// <param name="Start">Where the walk starts: 1 to 1,000 things in collections of <paramref name="Filter"/>.</param>
public sealed record FactWalk(SearchFilter Filter, IReadOnlyList<FactNode> Start)
{
    /// <summary>Which relations are followed.</summary>
    public FactDirection Direction { get; init; }

    /// <summary>Kinds of the relations to follow; null: all.</summary>
    public IReadOnlyList<string>? Kinds { get; init; }

    /// <summary>Only relations with at least this certainty, 0 to 100. Declarations count with any certainty.</summary>
    public int MinCertainty { get; init; }

    /// <summary>How many relations a path may have, 1 to 8.</summary>
    public int MaxDepth { get; init; } = 1;

    /// <summary>
    /// The walk ends with <see cref="FactGraph.IsTruncated"/> when it meets more relations, 1 to 10,000. It also ends when it had to read ten
    /// times as many (at least 10,000) because most of them lead elsewhere.
    /// </summary>
    public int MaxRelations { get; init; } = 1_000;
}

/// <summary>A thing a walk reached.</summary>
/// <param name="Node">The thing. A query with its key has its declarations (<see cref="FactQuery.Keys"/>).</param>
/// <param name="Depth">The number of relations on the shortest path from a start; 0 for a start.</param>
/// <param name="Certainty">
/// The smallest certainty on the path, for the most certain one among the shortest paths; <see cref="DocumentFact.MaxCertainty"/> for a start.
/// </param>
public sealed record FactGraphNode(FactNode Node, int Depth, int Certainty);

/// <summary>What a walk found.</summary>
/// <param name="Nodes">The things, nearest first, with the starts.</param>
/// <param name="Relations">The relations on the way, each one once.</param>
/// <param name="IsTruncated">The walk ended early (<see cref="FactWalk.MaxRelations"/>). All levels before the last one are complete.</param>
public sealed record FactGraph(IReadOnlyList<FactGraphNode> Nodes, IReadOnlyList<StoredFact> Relations, bool IsTruncated);
