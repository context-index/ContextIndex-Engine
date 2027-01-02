// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Text;

/// <summary>A heading found by an analyzer.</summary>
/// <param name="Line">1-based line of the heading.</param>
/// <param name="Level">1 is the top level.</param>
/// <param name="Title">Text shown in heading paths, with its numbering if it has one.</param>
public sealed record TextHeading(int Line, int Level, string Title)
{
    /// <summary>
    /// 1-based page the heading is on, when the analyzer knows it without looking at <see cref="Line"/>, for example a heading of a PDF's own
    /// outline (its bookmarks), which can point to a page with no text of its own near the heading's line, or none at all. Null: read it from
    /// <see cref="Line"/> and <see cref="ContextIndex.Engine.Analysis.AnalyzedDocument.Pages"/> instead, as for a heading found in the text.
    /// </summary>
    public int? Page { get; init; }
}

/// <summary>The first line of a page or slide.</summary>
/// <param name="Line">1-based line.</param>
/// <param name="Number">1-based number of the page (<see cref="DocumentChunk.Page"/>).</param>
public sealed record TextPage(int Line, int Number);
