// Copyright (c) 2026 Husam Ebish. All rights reserved. Licence terms to be added before the repository becomes public.

namespace ContextIndex.Engine.Text;

/// <summary>A heading found by an analyzer.</summary>
/// <param name="Line">1-based line of the heading.</param>
/// <param name="Level">1 is the top level.</param>
/// <param name="Title">Text shown in heading paths, with its numbering if it has one.</param>
public sealed record TextHeading(int Line, int Level, string Title);

/// <summary>The first line of a page or slide.</summary>
/// <param name="Line">1-based line.</param>
/// <param name="Number">1-based number of the page (<see cref="DocumentChunk.Page"/>).</param>
public sealed record TextPage(int Line, int Number);
