// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Embeddings;

/// <summary>
/// The text that is embedded for a passage: the title of its document, the headings above it and the passage itself. A passage that does
/// not repeat what it is about is found by its title and headings. A provider puts the prefix of its model before this text.
/// </summary>
public static class EmbeddingText
{
    /// <summary>The most UTF-16 code units of a composed text; the rest of the passage is cut off.</summary>
    public const int MaxLength = 4_000;

    /// <summary>
    /// The version of the composed text. It is part of <see cref="VectorSpace.Id"/>, so a change of <see cref="Compose"/> needs a new
    /// version here and leads to new vectors.
    /// </summary>
    public static string Format => "txt2";

    /// <summary>
    /// <c>title &gt; heading &gt; heading</c>, a line break and the passage. Missing parts are left out, and so is a heading path that
    /// consists of the title only.
    /// </summary>
    /// <param name="title">The title of the document, or null.</param>
    /// <param name="headingPath">The headings above the passage, outermost first, or null.</param>
    /// <param name="text">The passage.</param>
    public static string Compose(string? title, IReadOnlyList<string>? headingPath, string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var context = title?.Trim() ?? "";
        var headings = string.Join(" > ", (headingPath ?? []).Select(heading => heading.Trim()).Where(heading => heading.Length > 0));
        if (headings.Length > 0 && headings != context)
        {
            context = context.Length == 0 ? headings : context + " > " + headings;
        }
        var composed = context.Length == 0 ? text : context + "\n" + text;
        if (composed.Length <= MaxLength)
        {
            return composed;
        }
        // Half a character would not be valid Unicode.
        return composed[..(char.IsHighSurrogate(composed[MaxLength - 1]) ? MaxLength - 1 : MaxLength)];
    }
}
