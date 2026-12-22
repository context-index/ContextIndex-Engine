// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Events;

namespace ContextIndex.Engine.Analyzers.Pdf;

/// <summary>Why a PDF helper process ended.</summary>
public enum PdfHelperEnd
{
    /// <summary>
    /// It read the documents it may read (<see cref="PdfAnalyzerOptions.MaxDocumentsPerHelper"/>) or reached
    /// <see cref="PdfAnalyzerOptions.MaxHelperLifetime"/>.
    /// </summary>
    Done,

    /// <summary>It waited 30 seconds without a document.</summary>
    Idle,

    /// <summary>It ended by itself, answered another request or wrote what nobody asked for.</summary>
    Crashed,

    /// <summary>It took longer than <see cref="PdfAnalyzerOptions.MaxReadTime"/>.</summary>
    Timeout,

    /// <summary>It needed more than <see cref="PdfAnalyzerOptions.MaxMemoryBytes"/>.</summary>
    TooMuchMemory,

    /// <summary>Its answer was longer than <see cref="PdfAnalyzerOptions.MaxTextCharacters"/> allows.</summary>
    TooMuchOutput,

    /// <summary>The caller cancelled the document it read.</summary>
    Cancelled,

    /// <summary>Another error while it read, for example a document that changed.</summary>
    Failed,

    /// <summary>It did not start, or did not report that it is ready within 30 seconds.</summary>
    NotStarted,
}

/// <summary>A PDF helper process started and is ready. Carries no path, file name, command line or text.</summary>
/// <param name="Duration">From the start of the process until it was ready.</param>
public sealed record PdfHelperStarted(TimeSpan Duration) : EngineEvent;

/// <summary>A PDF helper process ended, or did not start. Carries no path, file name, command line, exit message or text.</summary>
/// <param name="Reason">Why it ended.</param>
/// <param name="Documents">The documents it was given.</param>
/// <param name="Lifetime">From its start to its end.</param>
public sealed record PdfHelperEnded(PdfHelperEnd Reason, int Documents, TimeSpan Lifetime) : EngineEvent;
