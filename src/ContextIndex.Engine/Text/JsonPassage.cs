// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Text;

/// <summary>
/// A passage of a JSON or JSON Lines text with the elements it holds, as <see cref="StructuredTextChunker.TryChunkJson"/> returns it. The
/// elements are JSON Pointers (RFC 6901) in their string form: <c>/orders/17/items/0</c>, with <c>~1</c> for a "/" and <c>~0</c> for a "~" in
/// a member name; the empty string is the whole document.
/// </summary>
/// <remarks>
/// Member names are the names JSON means: complete, and with escapes such as <c>\u00fc</c> resolved. In JSON Lines the first part of a pointer
/// is the 0-based index of the record (blank lines are not counted), as if the records were the elements of one array. When an object has
/// the same member name twice, a pointer cannot say which one is meant. For the fragment of a URL, the caller percent-encodes the pointer.
/// </remarks>
public sealed record JsonPassage
{
    /// <summary>
    /// The longest pointer, in UTF-16 code units. An element whose pointer is longer is named by the closest element around it whose pointer
    /// is not, so a text with very long member names cannot multiply its size.
    /// </summary>
    public const int MaxPointerLength = 4096;

    /// <summary>The passage, equal to the one of <see cref="StructuredTextChunker.TryChunk"/>.</summary>
    public required DocumentChunk Chunk { get; init; }

    /// <summary>
    /// The smallest element that contains every record of the passage: the record itself when the passage holds one or a part of one.
    /// </summary>
    public required string Pointer { get; init; }

    /// <summary>The first record of the passage. Equal to <see cref="Pointer"/> when the passage holds one record or a part of one.</summary>
    public required string FirstPointer { get; init; }

    /// <summary>The last record of the passage. Equal to <see cref="Pointer"/> when the passage holds one record or a part of one.</summary>
    public required string LastPointer { get; init; }
}
