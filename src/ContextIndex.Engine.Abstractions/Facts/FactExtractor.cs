// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Text;

namespace ContextIndex.Engine.Facts;

/// <summary>
/// Finds facts in the text of documents, for example references, defined terms or ids that follow a pattern. An index run calls it after the
/// analyzer and stores the facts with the document. One instance reads many documents, also at the same time.
/// <para>It works in the process of the host with text nobody checked: keep limits for everything a document can make large, and look at the
/// cancellation token often. When it throws, the document is indexed without its facts, the run reports
/// <see cref="EngineMessageCodes.FactsFailed"/>, and the next run asks again.</para>
/// </summary>
public interface IFactExtractor
{
    /// <summary>The producer of its facts (<see cref="FactSet.Producer"/>): 1 to 64 characters of <c>a-z 0-9 . _ -</c>, unique in an index.</summary>
    string Id { get; }

    /// <summary>
    /// Changes when the facts of the same text can change; 1 to 256 characters. The next run then reads the documents again and replaces
    /// their facts. Passages and vectors stay.
    /// </summary>
    string Version { get; }

    /// <summary>
    /// Whether it reads documents of this kind (<see cref="DocumentKind"/>). Always the same answer for a kind in one <see cref="Version"/>.
    /// </summary>
    bool Reads(string kind);

    /// <summary>
    /// Finds the facts of one document. Give the lines of <see cref="FactDocument.Text"/> (<see cref="DocumentFact.Lines"/>): the run then adds
    /// the passage and the page, and removes the lines when they are not lines of the source.
    /// </summary>
    /// <param name="document">The document as it is indexed.</param>
    /// <param name="cancellationToken">Also ends the work when the time limit of a document is over.</param>
    /// <returns>The facts, empty when there are none.</returns>
    ValueTask<IReadOnlyList<DocumentFact>> ExtractAsync(FactDocument document, CancellationToken cancellationToken = default);
}

/// <summary>A document as an <see cref="IFactExtractor"/> gets it. The text comes from the source and is not trusted.</summary>
/// <param name="CollectionId">The collection as the application names it, also while the collection is rebuilt.</param>
/// <param name="SourceId">The source of the document.</param>
/// <param name="Key">The key of the document.</param>
/// <param name="Kind">The kind of the document (<see cref="DocumentKind"/>).</param>
/// <param name="Text">The whole text that is cut into passages. Lines end with <c>\n</c> or <c>\r\n</c>; line numbers start at 1.</param>
public sealed record FactDocument(string CollectionId, Guid SourceId, string Key, string Kind, string Text)
{
    /// <summary>The title of the document, or null.</summary>
    public string? Title { get; init; }

    /// <summary>The headings an analyzer found; empty for a document without an analyzer.</summary>
    public IReadOnlyList<TextHeading> Headings { get; init; } = [];

    /// <summary>Where pages or slides start; empty for a document without pages.</summary>
    public IReadOnlyList<TextPage> Pages { get; init; } = [];
}
