// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Text;

/// <summary>Whether a passage may hold the text of more than one section (<see cref="ChunkerOptions.SectionSplit"/>).</summary>
public enum SectionSplit
{
    /// <summary>Small neighbouring sections share a passage, up to the target size; a main heading still starts one once the passage is large enough.</summary>
    BySize = 0,

    /// <summary>Every heading starts a new passage, however small the passage before it is.</summary>
    OnEveryHeading = 1,
}

/// <summary>Size and provenance settings of the chunkers. The defaults are the ones ContextIndex uses.</summary>
public sealed record ChunkerOptions
{
    /// <summary>Default size a passage is filled up to, in characters.</summary>
    public const int DefaultTargetCharacters = 1200;
    /// <summary>Default largest size of a passage, in characters.</summary>
    public const int DefaultMaxCharacters = 2400;

    /// <summary>The smallest target size; a smaller <see cref="TargetCharacters"/> is raised to it.</summary>
    public const int MinTargetCharacters = 200;

    /// <summary>The default sizes.</summary>
    public static ChunkerOptions Default { get; } = new();

    /// <summary>For documents without lines (database texts, prose from a parser): no line ranges, and long text is always split.</summary>
    public static ChunkerOptions WithoutLines { get; } = new() { LineNumbers = false, SplitLongLines = true };

    /// <summary>Small neighbouring segments are merged up to this size (UTF-16 code units).</summary>
    public int TargetCharacters { get; init; } = DefaultTargetCharacters;

    /// <summary>Segments above this size are split; a value below the target is raised to it.</summary>
    public int MaxCharacters { get; init; } = DefaultMaxCharacters;

    /// <summary>Whether chunks carry a <see cref="DocumentChunk.Lines"/> range.</summary>
    public bool LineNumbers { get; init; } = true;

    /// <summary>
    /// Whether text without a usable line break is cut at the end of a sentence, else between words, else between characters (never inside
    /// a surrogate pair or between a letter and its marks). False is today's ContextIndex behaviour: <see cref="ChunkBuilder"/> keeps a
    /// line above the maximum whole and <see cref="StreamingTextChunker"/> cuts it exactly at the maximum.
    /// </summary>
    public bool SplitLongLines { get; init; }

    /// <summary>
    /// Whether the index pipeline cuts JSON, JSON Lines, CSV and TSV documents (kinds <c>json</c>, <c>jsonc</c>, <c>jsonl</c>,
    /// <c>ndjson</c>, <c>csv</c>, <c>tsv</c>) between their records with <see cref="StructuredTextChunker"/>, so a passage holds whole rows
    /// or values and names its columns or JSON path. It applies to documents without an analyzer that are held in memory (up to
    /// <c>IndexPipelineOptions.MaxBufferedBytes</c>); larger documents and documents that are not of their format are cut by
    /// <see cref="StreamingTextChunker"/> as before. False (default): every text is cut as before. <see cref="TextChunker"/> and
    /// <see cref="StreamingTextChunker"/> ignore it.
    /// </summary>
    public bool StructuredRecords { get; init; }

    /// <summary>
    /// <see cref="SectionSplit.OnEveryHeading"/>: a passage never crosses a heading, so it holds the text of one heading only and is cited
    /// with it. There is no minimum size: a heading without text of its own (another heading follows at once) is a passage of its heading
    /// line, so every heading keeps its own passage. A section above the maximum is still cut into several passages. Text before the first
    /// heading is a passage of its own; blank lines before a heading go with it. Headings are those the chunker knows: the ones of an
    /// analyzer, and <c>#</c> headings of Markdown (<see cref="LineBoundary.HeadingLevel"/>). Source code (its declarations are no headings),
    /// JSON, CSV and other texts without headings are cut as before. Default: <see cref="SectionSplit.BySize"/>.
    /// </summary>
    public SectionSplit SectionSplit { get; init; }

    internal int EffectiveTarget => Math.Max(MinTargetCharacters, TargetCharacters);

    internal int EffectiveMax => Math.Max(EffectiveTarget, MaxCharacters);
}
