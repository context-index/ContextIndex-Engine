// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Facts;
using ContextIndex.Engine.Sources;
using ContextIndex.Engine.Text;

namespace ContextIndex.Engine.Analysis;

/// <summary>
/// Turns documents of some formats into text with structure. The engine cuts the text into passages. One instance reads
/// many documents, also at the same time.
/// <para>An analyzer never lets a document harm the process: it keeps limits for everything a document can make large and works without
/// recursion over the document's nesting. It throws <see cref="SourceReadException"/> with the reason when it refuses a document; every
/// other exception is reported as <see cref="EngineMessageCodes.DocumentDamaged"/>. Either way only this document fails.</para>
/// </summary>
public interface IDocumentAnalyzer
{
    /// <summary>Stable id, for example <c>docx</c>.</summary>
    string Id { get; }

    /// <summary>Changes whenever the output for the same document can change; the documents of its formats are then indexed again.</summary>
    string Version { get; }

    /// <summary>
    /// Changes when <see cref="AnalyzedDocument.Facts"/> of the same document can change; null: it gives no facts. Apart from
    /// <see cref="Version"/>, because new facts cost no passages and no vectors. With a version, <see cref="Id"/> is the producer of the facts
    /// and follows its rule (<see cref="FactSet.Producer"/>).
    /// </summary>
    string? FactsVersion => null;

    /// <summary>The formats it reads.</summary>
    IReadOnlyList<AnalyzerFormat> Formats { get; }

    /// <summary>Reads one document.</summary>
    /// <param name="kind">The kind of the document, one of <see cref="Formats"/>.</param>
    /// <param name="content">
    /// A seekable stream at its beginning, not longer than <see cref="AnalyzerFormat.MaxBytes"/>. Text only for a format with
    /// <see cref="AnalyzerFormat.IsText"/>, when the connector has text. The engine disposes it.
    /// </param>
    /// <param name="cancellationToken">Also ends the work when the time limit of a document is over: check it often.</param>
    ValueTask<AnalyzedDocument> AnalyzeAsync(string kind, SourceContent content, CancellationToken cancellationToken = default);
}

/// <summary>A document format of an <see cref="IDocumentAnalyzer"/>.</summary>
/// <param name="Kind">The document kind (<see cref="DocumentKind"/>), for example <c>docx</c>.</param>
/// <param name="MaxBytes">A larger document is refused with <see cref="EngineMessageCodes.DocumentTooLarge"/> before it is parsed.</param>
public sealed record AnalyzerFormat(string Kind, long MaxBytes)
{
    /// <summary>The format is text with markup: binary content is refused before the analyzer sees it.</summary>
    public bool IsText { get; init; }

    /// <summary>Index a document above <see cref="MaxBytes"/> as plain text, without the analyzer, instead of refusing it.</summary>
    public bool ReadLargerAsText { get; init; }
}

/// <summary>The text of a document and its structure. Lines end with <c>\n</c>; line numbers start at 1.</summary>
/// <param name="Text">The text of the document, with lines ending in <c>\n</c>.</param>
public sealed record AnalyzedDocument(string Text)
{
    /// <summary>The title of the document, shown with its passages.</summary>
    public string? Title { get; init; }

    /// <summary>The headings, in any order.</summary>
    public IReadOnlyList<TextHeading> Headings { get; init; } = [];

    /// <summary>Where pages or slides start. A passage never crosses such a line and carries its number.</summary>
    public IReadOnlyList<TextPage> Pages { get; init; } = [];

    /// <summary>
    /// The number of pages or slides, also a blank one <see cref="Pages"/> leaves out; null: not known, or the format has none.
    /// </summary>
    public int? PageCount { get; init; }

    /// <summary>
    /// The numbers of the pages that are pictures without a text layer, for example scans: their words are not in <see cref="Text"/>, and a
    /// host needs text recognition (OCR) to find them. Empty: none, or the analyzer does not tell.
    /// </summary>
    public IReadOnlyList<int> PagesWithoutTextLayer { get; init; } = [];

    /// <summary>The lines of <see cref="Text"/> are the lines of the source: passages carry their line range.</summary>
    public bool HasSourceLines { get; init; }

    /// <summary>
    /// What the document states, with lines of <see cref="Text"/>. Stored only when <see cref="IDocumentAnalyzer.FactsVersion"/> is set.
    /// </summary>
    public IReadOnlyList<DocumentFact> Facts { get; init; } = [];

    /// <summary>
    /// Finished passages: the engine stores them as given and does not cut <see cref="Text"/> into chunks itself. Null (the default): the
    /// engine cuts <see cref="Text"/> into passages, as it always did; the two are not combined. There is no streamed read, no fact
    /// production and no document-wide heading list for this path: a format whose passages do not come from one linear text (for example
    /// rows of a table, each its own passage) is the intended use.
    /// </summary>
    public IReadOnlyList<AnalyzedPassage>? Passages { get; init; }
}

/// <summary>A passage an analyzer hands to the engine already finished (<see cref="AnalyzedDocument.Passages"/>).</summary>
/// <param name="Text">The text shown to users.</param>
public sealed record AnalyzedPassage(string Text)
{
    /// <summary>The passage's own title, folded into its search text; null: the document's title, if any.</summary>
    public string? Title { get; init; }

    /// <summary>Normalised text for keyword search; null: built from <see cref="Text"/> and <see cref="Title"/>.</summary>
    public string? SearchText { get; init; }
}
