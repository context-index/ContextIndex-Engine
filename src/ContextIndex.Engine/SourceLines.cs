// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine;

/// <summary>Lines of an indexed document as its source has them now (<see cref="IndexEngine.ReadLinesAsync"/>).</summary>
/// <param name="Text">
/// The lines, joined with <c>\n</c>, without a break after the last one; a <c>\r</c> before a break is left out. Lines are counted as the
/// engine counts them for <see cref="DocumentChunk.Lines"/>: only <c>\n</c> ends a line, and a final <c>\n</c> starts no new one.
/// </param>
/// <param name="Lines">
/// The lines in <paramref name="Text"/>: the asked range, shortened when the document ends before its last line or when the text was cut. Null
/// when the document has fewer lines than the first asked one.
/// </param>
/// <param name="Truncated">The text reached <see cref="MaxCharacters"/> and was cut there: its last line is incomplete.</param>
public sealed record SourceLines(string Text, LineRange? Lines, bool Truncated)
{
    /// <summary>The most lines one read may ask for.</summary>
    public const int MaxLines = 10_000;

    /// <summary>The most characters (UTF-16 code units) one read returns; a longer text is cut and marked <see cref="Truncated"/>.</summary>
    public const int MaxCharacters = 1024 * 1024;

    /// <summary>The document has fewer lines than the last asked one.</summary>
    public bool EndOfDocument { get; init; }
}
