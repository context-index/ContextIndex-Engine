// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Embeddings.Onnx;

/// <summary>One byte range of a model file already fetched, for example with an HTTP range request, for <see cref="OnnxGraphInspector.Inspect"/>.</summary>
/// <param name="Offset">Where the range starts in the whole file.</param>
/// <param name="Bytes">The bytes of the range; its length must not reach past the file's own length.</param>
public readonly record struct OnnxByteRange(long Offset, ReadOnlyMemory<byte> Bytes);

/// <summary>
/// What <see cref="OnnxGraphInspector.Inspect"/> found out about an ONNX graph from byte ranges of its file, without downloading the rest of it.
/// </summary>
/// <param name="Inputs">What the graph wants to be fed, by name; empty when none were inside the ranges given.</param>
/// <param name="Outputs">The names of the graph's outputs.</param>
/// <param name="Operators">The operators the graph uses, as <c>domain::name</c>, that neither ONNX nor ONNX Runtime has and the file does not
/// define itself (<c>OnnxGraphFile.ForeignOperators</c>); also those inside a part of the graph that was outside the ranges given.</param>
/// <param name="IsComplete">
/// True when every declaration the graph has was inside the ranges given, so <see cref="Inputs"/>, <see cref="Outputs"/> and
/// <see cref="Operators"/> are the whole, final answer; false when a part of the graph fell outside them, in which case more of the file (or
/// all of it) is needed before relying on an empty list meaning there is nothing of that kind.
/// </param>
public sealed record OnnxGraphInspection(IReadOnlyList<string> Inputs, IReadOnlyList<string> Outputs, IReadOnlyList<string> Operators, bool IsComplete);

/// <summary>
/// Reads the inputs, outputs and operators an ONNX graph declares from byte ranges of its file alone, read as data only exactly as
/// <see cref="EmbeddingModelReader"/> does, but before the whole file is downloaded: a caller fetches some ranges of it (for example the
/// first megabyte and the last few kilobytes, with HTTP range requests) and hands them here instead of waiting for a full download to use
/// <see cref="EmbeddingModelReader.ReadAsync"/> or <see cref="ModelFileCheck.CheckAsync"/>.
/// </summary>
public static class OnnxGraphInspector
{
    /// <summary>
    /// Reads what it can from the given ranges of an ONNX graph file. The ranges need not be contiguous or cover the file: a declaration
    /// that falls outside them is left out of the result rather than guessed, and <see cref="OnnxGraphInspection.IsComplete"/> says whether
    /// everything the graph has was inside them.
    /// </summary>
    /// <param name="length">The length of the whole file (for example from the <c>Content-Length</c> of the response the ranges came from).</param>
    /// <param name="ranges">At least one range; two with the same bytes are both used, the first one for a byte they share.</param>
    /// <param name="cancellationToken">Stops the reading.</param>
    /// <exception cref="ArgumentException"><paramref name="length"/> is negative, there is no range, or a range reaches past it.</exception>
    /// <exception cref="InvalidDataException">The ranges given are damaged or are no part of an ONNX graph.</exception>
    public static OnnxGraphInspection Inspect(long length, IReadOnlyList<OnnxByteRange> ranges, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        ArgumentNullException.ThrowIfNull(ranges);
        if (ranges.Count == 0 || ranges.Any(range => range.Offset < 0 || range.Bytes.Length > length - range.Offset))
        {
            throw new ArgumentException("There must be at least one range, and none of them may reach past the file's own length.", nameof(ranges));
        }
        var graph = OnnxGraphFile.ReadFromRanges(length, ranges, cancellationToken);
        return new OnnxGraphInspection(
            [.. graph.Inputs.Select(input => input.Name)], [.. graph.Outputs.Select(output => output.Name)], graph.ForeignOperators, graph.IsComplete);
    }
}
