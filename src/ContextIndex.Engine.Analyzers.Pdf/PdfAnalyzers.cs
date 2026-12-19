// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Analysis;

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

    /// <summary>Memory of one helper process, including the file. At least <see cref="MinMemoryBytes"/>.</summary>
    public long MaxMemoryBytes { get; init; } = 1024L * 1024 * 1024;

    /// <summary>How long a helper process may work on one document. Then it is ended.</summary>
    public TimeSpan MaxReadTime { get; init; } = TimeSpan.FromMinutes(1);

    /// <summary>Helper processes that run at the same time for one analyzer. Further documents wait.</summary>
    public int MaxHelpers { get; init; } = 2;

    /// <summary>
    /// How the helper process is started. Null: with the .NET host the app itself runs on, which needs an app that is neither
    /// self-contained nor a single file. Such apps use <see cref="PdfHelperCommand.ThisApplication"/>.
    /// </summary>
    public PdfHelperCommand? Helper { get; init; }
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
        ArgumentOutOfRangeException.ThrowIfLessThan(options.MaxMemoryBytes, PdfAnalyzerOptions.MinMemoryBytes, nameof(options));
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(options.MaxReadTime, TimeSpan.Zero, nameof(options));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.MaxHelpers, nameof(options));
        return [new PdfAnalyzer(options, options.Helper ?? PdfHelperCommand.DotnetHost())];
    }
}
