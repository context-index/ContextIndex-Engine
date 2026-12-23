// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Facts;

/// <summary>
/// Something a document states: that <see cref="Key"/> exists (a declaration, without <see cref="Target"/>), or that <see cref="Key"/> has a
/// relation of the kind <see cref="Kind"/> to <see cref="Target"/>. The application defines the kinds, the keys and the attributes; the engine
/// compares them ordinal and never normalises them. A key is not unique: several documents, and one document several times, may state the
/// same. <see cref="FactRules"/> has the limits. Names and attributes come from documents: treat them like the text of a passage.
/// </summary>
/// <param name="Kind">What is stated, defined by the application. The prefix <see cref="FactRules.ReservedKindPrefix"/> belongs to the engine.</param>
/// <param name="Key">The thing the fact is about.</param>
public sealed record DocumentFact(string Kind, string Key)
{
    /// <summary>The highest <see cref="Certainty"/>, and the default.</summary>
    public const int MaxCertainty = 100;

    /// <summary>Null: the document declares <see cref="Key"/>. Otherwise the key that <see cref="Key"/> relates to; it need not exist.</summary>
    public string? Target { get; init; }

    /// <summary>The name to show and to search, for example the short name of the thing.</summary>
    public string? Name { get; init; }

    /// <summary>Key of the thing that contains this one.</summary>
    public string? Parent { get; init; }

    /// <summary>0 to <see cref="MaxCertainty"/>; higher is more certain. What the steps mean is up to the producer.</summary>
    public int Certainty { get; init; } = MaxCertainty;

    /// <summary>The lines of the source that state it, or null for documents without lines.</summary>
    public LineRange? Lines { get; init; }

    /// <summary>The page that states it, 1-based, or null for documents without pages.</summary>
    public int? Page { get; init; }

    /// <summary>The passage that states it (<see cref="DocumentChunk.Ordinal"/>).</summary>
    public int? PassageOrdinal { get; init; }

    /// <summary>Further values, named by the application.</summary>
    public IReadOnlyDictionary<string, string>? Attributes { get; init; }

    /// <summary>What a relation leads to, as the application decided; null: undecided. Only a fact with a <see cref="Target"/> has one.</summary>
    public FactLink? Link { get; init; }

    /// <summary>
    /// The folded name as the store keeps it, when it cannot be computed from <see cref="Name"/> (an encrypted name). Only for the way from
    /// <see cref="Storage.ValueProtectingIndexStore"/> to its inner store.
    /// </summary>
    internal string? StoredFoldedName { get; init; }
}

/// <summary>What the target of a relation means, decided and written by the application.</summary>
/// <param name="State">How it was decided, defined by the application, for example <c>exact</c>, <c>ambiguous</c> or <c>external</c>.</param>
public sealed record FactLink(string State)
{
    /// <summary>The collection the link leads to; null: the collection of the fact.</summary>
    public string? CollectionId { get; init; }

    /// <summary>The key the link leads to; null: decided, but there is no target.</summary>
    public string? Key { get; init; }
}

/// <summary>Sets or removes the link of one stored relation.</summary>
/// <param name="FactId">The relation (<see cref="StoredFact.Id"/>).</param>
/// <param name="Link">The link; null: undecided again.</param>
public sealed record FactLinkUpdate(long FactId, FactLink? Link);

/// <summary>
/// All facts of one producer for one document. A producer replaces its own set and never another one's. An empty set says "read, found
/// nothing", so nobody asks again.
/// </summary>
/// <param name="Producer">Who made the facts: 1 to 64 characters of <c>a-z 0-9 . _ -</c>.</param>
/// <param name="Version">Changes when the facts of the same text can change; 1 to 256 characters.</param>
/// <param name="Facts">The facts.</param>
public sealed record FactSet(string Producer, string Version, IReadOnlyList<DocumentFact> Facts)
{
    /// <summary>Why there are no facts although the producer was asked. A set with a problem has none.</summary>
    public EngineMessage? Problem { get; init; }
}

/// <summary>A set of facts for a stored document.</summary>
/// <param name="SourceId">The source of the document.</param>
/// <param name="Key">The key of the document.</param>
/// <param name="ContentHash">
/// The content the facts were made from (<see cref="PendingFactDocument.ContentHash"/>). When the document has another one by now, the set is
/// refused with <see cref="EngineMessageCodes.FactsOutdated"/>.
/// </param>
/// <param name="Set">The facts.</param>
public sealed record FactSetWrite(Guid SourceId, string Key, string ContentHash, FactSet Set);

/// <summary>What a write of facts did.</summary>
/// <param name="Written">Number of sets written.</param>
/// <param name="Rejected">The sets that were refused; an older set of the same producer stays.</param>
public sealed record FactWriteResult(int Written, IReadOnlyList<DocumentRejection> Rejected);

/// <summary>The version of one stored set.</summary>
/// <param name="Key">The key of the document.</param>
/// <param name="Producer">Who made the facts.</param>
/// <param name="Version">The version of the producer.</param>
/// <param name="ProblemCode">The code of <see cref="FactSet.Problem"/>, or null.</param>
public sealed record FactSetState(string Key, string Producer, string Version, string? ProblemCode);

/// <summary>A document without the facts of a producer in the asked version.</summary>
/// <param name="DocumentId">Store-internal id of the document.</param>
/// <param name="SourceId">The source of the document.</param>
/// <param name="Key">The key of the document.</param>
/// <param name="Kind">The kind of the document (<see cref="DocumentKind"/>).</param>
/// <param name="ContentHash">The hash of its content, for <see cref="FactSetWrite.ContentHash"/>.</param>
public sealed record PendingFactDocument(long DocumentId, Guid SourceId, string Key, string Kind, string ContentHash);

/// <summary>One page of pending documents, ordered by document id.</summary>
/// <param name="Items">The documents of this page.</param>
/// <param name="NextCursor">The cursor of the next page; null on the last page.</param>
public sealed record PendingFactPage(IReadOnlyList<PendingFactDocument> Items, long? NextCursor);
