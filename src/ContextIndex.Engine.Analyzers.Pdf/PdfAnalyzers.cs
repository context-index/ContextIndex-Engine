// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Analysis;
using ContextIndex.Engine.Events;

namespace ContextIndex.Engine.Analyzers.Pdf;

/// <summary>
/// Limits of the PDF analyzer. A document above a limit is refused and reported, never indexed in part. The file is read in a helper
/// process, so the limits hold whatever the file contains.
/// </summary>
public sealed record PdfAnalyzerOptions
{
    /// <summary>The smallest value of <see cref="MaxMemoryBytes"/>.</summary>
    public const long MinMemoryBytes = 256L * 1024 * 1024;

    /// <summary>The largest PDF file. The helper process holds it in memory.</summary>
    public long MaxPdfBytes { get; init; } = 256L * 1024 * 1024;

    /// <summary>Pages of one document.</summary>
    public int MaxPages { get; init; } = 10_000;

    /// <summary>Characters of text in one document.</summary>
    public int MaxTextCharacters { get; init; } = 8_000_000;

    /// <summary>
    /// The fewest visible characters a page needs to not count as a picture without a text layer, together with an image that covers at
    /// least half of it (<see cref="AnalyzedDocument.PagesWithoutTextLayer"/>): below it, the characters are at most a page number or a
    /// stamp on the picture. A blank page and a page of vector drawings have no image and are never reported, whatever this is.
    /// </summary>
    public int MinTextLettersPerPage { get; init; } = 32;

    /// <summary>Memory of one helper process, including the file. At least <see cref="MinMemoryBytes"/>.</summary>
    public long MaxMemoryBytes { get; init; } = 1024L * 1024 * 1024;

    /// <summary>How long a helper process may work on one document. Then it is ended.</summary>
    public TimeSpan MaxReadTime { get; init; } = TimeSpan.FromMinutes(1);

    /// <summary>Helper processes that run at the same time for one analyzer. Further documents wait.</summary>
    public int MaxHelpers { get; init; } = 2;

    /// <summary>
    /// Documents that one helper process reads, one after the other, before it ends. The default is 1: a new process for every document, so
    /// that no file can affect the reading of another. A higher value is an opt-in for speed: starting a process and loading the PDF reader
    /// costs much more than reading a short file, and with 32 files a helper this cost is nearly gone. Documents read by the same helper
    /// share its process, and a file that took over the reader could see or change the text of later files: raise the value only when all
    /// files may affect each other, never for files of people who must not, as in a server that indexes uploads. Every limit still holds
    /// for each document; a helper that crashes, is ended for time or memory, or runs out of memory ends, and the next document gets a new
    /// one. A helper that waits 30 seconds without a document ends, too.
    /// </summary>
    public int MaxDocumentsPerHelper { get; init; } = 1;

    /// <summary>A helper process that reads several documents gets no new one after this time; it then ends.</summary>
    public TimeSpan MaxHelperLifetime { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>
    /// How the helper process is started. Null: with the .NET host the app itself runs on, which needs an app that is neither
    /// self-contained nor a single file. Such apps use <see cref="PdfHelperCommand.ThisApplication"/>.
    /// </summary>
    public PdfHelperCommand? Helper { get; init; }

    /// <summary>Receives a <see cref="PdfHelperStarted"/> and a <see cref="PdfHelperEnded"/> for every helper process. Null: none.</summary>
    public IEngineEventSink? Events { get; init; }
}

/// <summary>The analyzer of this package: PDF.</summary>
public static class PdfAnalyzers
{
    /// <summary>The PDF analyzer with the given limits.</summary>
    /// <param name="options">Null: the defaults.</param>
    /// <exception cref="InvalidOperationException">
    /// <see cref="PdfAnalyzerOptions.Helper"/> is null and the app does not run on an installed .NET host.
    /// </exception>
    public static IReadOnlyList<IDocumentAnalyzer> Create(PdfAnalyzerOptions? options = null)
    {
        options ??= new PdfAnalyzerOptions();
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.MaxPdfBytes, nameof(options));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(options.MaxPdfBytes, Array.MaxLength, nameof(options));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.MaxPages, nameof(options));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.MaxTextCharacters, nameof(options));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.MinTextLettersPerPage, nameof(options));
        ArgumentOutOfRangeException.ThrowIfLessThan(options.MaxMemoryBytes, PdfAnalyzerOptions.MinMemoryBytes, nameof(options));
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(options.MaxReadTime, TimeSpan.Zero, nameof(options));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.MaxHelpers, nameof(options));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.MaxDocumentsPerHelper, nameof(options));
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(options.MaxHelperLifetime, TimeSpan.Zero, nameof(options));
        return [new PdfAnalyzer(options, options.Helper ?? PdfHelperCommand.DotnetHost())];
    }
}
