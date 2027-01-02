// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Embeddings.Onnx;

/// <summary>An input or output a graph declares.</summary>
/// <param name="Name">Its name.</param>
/// <param name="ElementType">The number of the element type in the ONNX format; 0 when it is no tensor or has none.</param>
/// <param name="Shape">The sizes, null for a dimension that is not fixed; null when the graph says nothing about the shape.</param>
public sealed record OnnxGraphValue(string Name, int ElementType, long?[]? Shape);

/// <summary>
/// What a graph's own declarations say, read from its first and last bytes, before the file (which can be gigabytes) is downloaded.
/// </summary>
/// <param name="Inputs">What the graph expects to be fed; empty when none was found, also when far too little of the file was read.</param>
/// <param name="Outputs">What the graph gives back.</param>
/// <param name="Complete">
/// Whether the whole graph was read, not just <c>head</c> and <c>tail</c> of <see cref="Read"/>: false does not mean <see cref="Inputs"/> or
/// <see cref="Outputs"/> are wrong, only that a declaration between them could still add to either list. A model worth trusting is still
/// read in full before it is used, with <c>OnnxGraphFile</c> (once downloaded) or by loading it.
/// </param>
public sealed record PartialOnnxGraph(IReadOnlyList<OnnxGraphValue> Inputs, IReadOnlyList<OnnxGraphValue> Outputs, bool Complete)
{
    /// <summary>
    /// Reads a graph's declared inputs and outputs from its first and last bytes alone. Everything between <paramref name="head"/> and
    /// <paramref name="tail"/> is treated as missing: a declaration whose value falls there is left out, not guessed at. Not a general reader
    /// of ONNX files: weights, operators and the numeric precision, which a complete file gives, are not read this way.
    /// </summary>
    /// <param name="head">The first bytes of the file.</param>
    /// <param name="tail">The last bytes of the file; empty when none were read.</param>
    /// <param name="length">The whole file's length, so that <paramref name="tail"/> is placed correctly within it.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <exception cref="ArgumentException"><paramref name="head"/> or <paramref name="tail"/> is longer than <paramref name="length"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="length"/> is not a length an ONNX file can have.</exception>
    /// <exception cref="InvalidDataException">
    /// What was read is not a valid start of an ONNX file, or the whole file was read (<see cref="Complete"/> would be true) with no graph at
    /// all.
    /// </exception>
    public static PartialOnnxGraph Read(ReadOnlyMemory<byte> head, ReadOnlyMemory<byte> tail, long length, CancellationToken cancellationToken = default)
    {
        var graph = OnnxGraphFile.ReadPartial(head, tail, length, out var complete, cancellationToken);
        return new PartialOnnxGraph(
            [.. graph.Inputs.Select(ToPublic)], [.. graph.Outputs.Select(ToPublic)], complete);
    }

    private static OnnxGraphValue ToPublic(GraphValue value) => new(value.Name, value.ElementType, value.Shape);
}
