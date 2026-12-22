// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Analysis;

namespace ContextIndex.Engine.Analyzers.Documents;

/// <summary>
/// Limits of the document analyzers. A document above a limit is refused and reported, never indexed in part. Together
/// they bound the memory one document needs, whatever it contains.
/// </summary>
public sealed record DocumentAnalyzerOptions
{
    /// <summary>The largest Word, PowerPoint or Excel file. Pictures and videos in it count, but are never unpacked.</summary>
    public long MaxOfficeBytes { get; init; } = 256L * 1024 * 1024;

    /// <summary>The largest HTML file; it is held in memory while it is read.</summary>
    public long MaxHtmlBytes { get; init; } = 32L * 1024 * 1024;

    /// <summary>A larger Markdown file is streamed as text: only its <c>#</c> headings are then recognised.</summary>
    public long MaxMarkdownBytes { get; init; } = 8L * 1024 * 1024;

    /// <summary>Characters of text in one document.</summary>
    public int MaxTextCharacters { get; init; } = 8_000_000;

    /// <summary>Size of the unpacked parts of an Office file that are read, all together.</summary>
    public long MaxUnpackedBytes { get; init; } = 512L * 1024 * 1024;

    /// <summary>Files inside an Office file.</summary>
    public int MaxArchiveEntries { get; init; } = 20_000;

    /// <summary>Cells with a value in a workbook, and different texts in it.</summary>
    public int MaxCells { get; init; } = 2_000_000;

    /// <summary>
    /// <see cref="DocumentAnalyzers.Create"/> also returns the <see cref="ImageAttachmentAnalyzer"/>, so that pictures are indexed with a
    /// line that names their format and dimensions. Off by default: without it the engine refuses pictures as
    /// <see cref="EngineMessageCodes.DocumentFormatUnsupported"/>, as before.
    /// </summary>
    public bool ReadImages { get; init; }

    /// <summary>The largest picture file. Its size is checked before anything is read.</summary>
    public long MaxImageBytes { get; init; } = 64L * 1024 * 1024;

    /// <summary>
    /// How far into a picture its dimensions may lie, in bytes; at least 64. Only JPEG needs more than 30: its frame header follows the
    /// metadata segments, which are skipped without reading them. No byte past this offset is read.
    /// </summary>
    public int MaxImageHeaderBytes { get; init; } = 4 * 1024 * 1024;

    /// <summary>The largest width or height of a picture, in pixels.</summary>
    public int MaxImageDimension { get; init; } = 32_768;

    /// <summary>The largest number of pixels of a picture (width times height): 16,384 x 16,384 by default.</summary>
    public long MaxImagePixels { get; init; } = 16_384L * 16_384;
}

/// <summary>
/// The analyzers of this package: Word, PowerPoint, Excel, HTML and Markdown, and pictures when
/// <see cref="DocumentAnalyzerOptions.ReadImages"/> is set.
/// </summary>
public static class DocumentAnalyzers
{
    /// <summary>All analyzers with the default limits.</summary>
    public static IReadOnlyList<IDocumentAnalyzer> Default { get; } = Create();

    /// <summary>The analyzers with the given limits.</summary>
    /// <param name="options">Null: the defaults.</param>
    public static IReadOnlyList<IDocumentAnalyzer> Create(DocumentAnalyzerOptions? options = null)
    {
        options ??= new DocumentAnalyzerOptions();
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.MaxOfficeBytes, nameof(options));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.MaxHtmlBytes, nameof(options));
        // The text of these two is held in one string.
        ArgumentOutOfRangeException.ThrowIfGreaterThan(options.MaxHtmlBytes, Array.MaxLength / 2, nameof(options));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.MaxMarkdownBytes, nameof(options));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(options.MaxMarkdownBytes, Array.MaxLength / 2, nameof(options));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.MaxTextCharacters, nameof(options));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.MaxUnpackedBytes, nameof(options));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.MaxArchiveEntries, nameof(options));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.MaxCells, nameof(options));
        IDocumentAnalyzer[] analyzers =
        [
            new WordAnalyzer(options), new PowerPointAnalyzer(options), new ExcelAnalyzer(options), new HtmlAnalyzer(options),
            new MarkdownAnalyzer(options),
        ];
        if (options.ReadImages)
        {
            analyzers = [.. analyzers, new ImageAttachmentAnalyzer(options)];
        }
        return [.. analyzers.Select(analyzer => new DamageReportingAnalyzer(analyzer))];
    }
}
