// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Facts;

/// <summary>Which facts a query returns by their shape.</summary>
public enum FactShape
{
    /// <summary>Declarations and relations.</summary>
    All = 0,

    /// <summary>Only facts without a target.</summary>
    Declarations = 1,

    /// <summary>Only facts with a target.</summary>
    Relations = 2,
}

/// <summary>How <see cref="FactQuery.Name"/> is compared. Upper and lower case are the same (the invariant lower case of .NET).</summary>
public enum FactNameMatch
{
    /// <summary>The whole name.</summary>
    Exact = 0,

    /// <summary>The beginning of the name.</summary>
    Prefix = 1,

    /// <summary>Any part of the name. Reads the names of all facts that match the other conditions: for a search box, not for a loop.</summary>
    Contains = 2,
}

/// <summary>One document, named by its identity.</summary>
/// <param name="CollectionId">The collection of the document.</param>
/// <param name="SourceId">The source of the document.</param>
/// <param name="Key">The key of the document.</param>
public sealed record FactDocumentRef(string CollectionId, Guid SourceId, string Key);

/// <summary>
/// Which facts to return. All conditions must hold; the values inside a list are alternatives, and null means no condition. The facts come in
/// the order of their ids.
/// </summary>
/// <param name="Filter">The collections, sources, kinds and languages of the documents.</param>
public sealed record FactQuery(SearchFilter Filter)
{
    /// <summary>Kinds of the facts (not of the documents).</summary>
    public IReadOnlyList<string>? Kinds { get; init; }

    /// <summary>Who made the facts.</summary>
    public IReadOnlyList<string>? Producers { get; init; }

    /// <summary>Declarations, relations or both.</summary>
    public FactShape Shape { get; init; }

    /// <summary>Keys, at most 1,000.</summary>
    public IReadOnlyList<string>? Keys { get; init; }

    /// <summary>Targets, at most 1,000: the target of a relation or the key its visible link leads to.</summary>
    public IReadOnlyList<string>? Targets { get; init; }

    /// <summary>Key of the thing that contains the asked ones.</summary>
    public string? Parent { get; init; }

    /// <summary>A name or a part of it (<see cref="NameMatch"/>); upper and lower case are the same.</summary>
    public string? Name { get; init; }

    /// <summary>How <see cref="Name"/> is compared.</summary>
    public FactNameMatch NameMatch { get; init; }

    /// <summary>Only facts of this document.</summary>
    public FactDocumentRef? Document { get; init; }

    /// <summary>Only facts with at least this certainty.</summary>
    public int MinCertainty { get; init; }

    /// <summary>Only relations without a link: what the application has not decided yet.</summary>
    public bool Unlinked { get; init; }

    /// <summary>Only relations whose visible link leads to one of these collections. Name them in <see cref="LinkScope"/> too.</summary>
    public IReadOnlyList<string>? LinkedCollectionIds { get; init; }

    /// <summary>
    /// The collections links may lead to; null: those of <see cref="Filter"/>. A link that leads elsewhere is not returned
    /// (<see cref="StoredFact.IsLinkHidden"/>) and matches no condition, so a query never tells more than the reader may see. A link
    /// without a collection stays inside the one of its fact and is always visible.
    /// </summary>
    public IReadOnlyList<string>? LinkScope { get; init; }

    /// <summary>Continue after this fact id (<see cref="FactPage.NextCursor"/>); null: from the start.</summary>
    public long? AfterId { get; init; }

    /// <summary>Largest number of facts to return, at most <see cref="Storage.IndexStoreBase.MaxListLimit"/>.</summary>
    public int Limit { get; init; } = 100;

    /// <summary>As <see cref="DocumentFact.StoredFoldedName"/>, for <see cref="Name"/>.</summary>
    internal string? StoredFoldedName { get; init; }
}

/// <summary>A fact as a store returns it.</summary>
/// <param name="Id">Store-internal id. It is never used again for another fact, and a new set of facts has new ids.</param>
/// <param name="CollectionId">The collection of the document.</param>
/// <param name="SourceId">The source of the document.</param>
/// <param name="DocumentKey">The key of the document that states the fact.</param>
/// <param name="Producer">Who made the fact.</param>
/// <param name="Fact">The fact.</param>
public sealed record StoredFact(long Id, string CollectionId, Guid SourceId, string DocumentKey, string Producer, DocumentFact Fact)
{
    /// <summary>The fact has a link to a collection outside <see cref="FactQuery.LinkScope"/>; it is left out of <see cref="Fact"/>.</summary>
    public bool IsLinkHidden { get; init; }
}

/// <summary>One page of facts, ordered by id.</summary>
/// <param name="Items">The facts of this page.</param>
/// <param name="NextCursor">Pass it as <see cref="FactQuery.AfterId"/> to get the next page; null on the last page.</param>
public sealed record FactPage(IReadOnlyList<StoredFact> Items, long? NextCursor);
