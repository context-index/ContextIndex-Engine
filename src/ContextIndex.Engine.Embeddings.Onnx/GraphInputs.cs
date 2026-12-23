// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Text;

namespace ContextIndex.Engine.Embeddings.Onnx;

/// <summary>One size of a graph input: a number, a name for a size that is open, or neither.</summary>
internal readonly record struct GraphDimension(long? Size, string? Name);

/// <summary>An input of a graph file.</summary>
internal sealed record GraphInput(string Name, IReadOnlyList<GraphDimension> Dimensions);

/// <summary>
/// Reads the inputs of an ONNX file without ONNX Runtime, which would need the memory for all weights to tell them. The format is a protocol
/// buffer (https://github.com/onnx/onnx/blob/main/onnx/onnx.proto); everything but the inputs is skipped.
/// </summary>
internal static class GraphInputs
{
    private const int MaxInputs = 10_000;
    private const int MaxNameBytes = 4_096;

    // Field numbers of the format.
    private const int GraphField = 7;
    private const int InputField = 11;
    private const int ValueName = 1;
    private const int ValueType = 2;
    private const int TypeTensor = 1;
    private const int TensorShape = 2;
    private const int ShapeDimension = 1;
    private const int DimensionSize = 1;
    private const int DimensionName = 2;

    /// <exception cref="InvalidDataException">The graph is not an ONNX file, or it is damaged.</exception>
    public static IReadOnlyList<GraphInput> Read(DeviceGraph graph) =>
        graph.Bytes is { } bytes ? Read(new MemoryStream(bytes, writable: false)) : Read(graph.Path);

    /// <exception cref="InvalidDataException">The file is not an ONNX file, or it is damaged.</exception>
    public static IReadOnlyList<GraphInput> Read(string path)
    {
        using var file = File.OpenRead(path);
        return Read(file);
    }

    public static IReadOnlyList<GraphInput> Read(Stream file)
    {
        var inputs = new List<GraphInput>();
        foreach (var graph in Parts(file, file.Length, GraphField))
        {
            foreach (var input in Parts(file, graph, InputField))
            {
                if (inputs.Count == MaxInputs)
                {
                    throw new InvalidDataException("The graph has too many inputs.");
                }
                inputs.Add(ReadInput(file, input));
            }
        }
        return inputs;
    }

    private static GraphInput ReadInput(Stream file, long end)
    {
        var name = "";
        var dimensions = new List<GraphDimension>();
        foreach (var (field, _, fieldEnd) in Fields(file, end))
        {
            if (field == ValueName)
            {
                name = Text(file, fieldEnd);
            }
            else if (field == ValueType)
            {
                foreach (var tensor in Parts(file, fieldEnd, TypeTensor))
                {
                    foreach (var shape in Parts(file, tensor, TensorShape))
                    {
                        foreach (var dimension in Parts(file, shape, ShapeDimension))
                        {
                            dimensions.Add(ReadDimension(file, dimension));
                        }
                    }
                }
            }
        }
        return new GraphInput(name, dimensions);
    }

    private static GraphDimension ReadDimension(Stream file, long end)
    {
        var dimension = default(GraphDimension);
        foreach (var (field, number, fieldEnd) in Fields(file, end))
        {
            dimension = field switch
            {
                DimensionSize => new GraphDimension(number, null),
                DimensionName => new GraphDimension(null, Text(file, fieldEnd)),
                _ => dimension,
            };
        }
        return dimension;
    }

    /// <summary>The ends of the messages in one field. The stream is at the start of each when it is returned.</summary>
    private static IEnumerable<long> Parts(Stream file, long end, int wanted) =>
        Fields(file, end).Where(field => field.Field == wanted && field.Number is null).Select(field => field.End);

    /// <summary>
    /// The fields up to <paramref name="end"/>: a number, or a part of the file that begins at the position of the stream. What the caller
    /// does not read of a part is skipped.
    /// </summary>
    private static IEnumerable<(int Field, long? Number, long End)> Fields(Stream file, long end)
    {
        while (file.Position < end)
        {
            var tag = Varint(file);
            var field = (int)(tag >> 3 & int.MaxValue);
            switch (tag & 7)
            {
                case 0:
                    yield return (field, Varint(file), file.Position);
                    break;
                case 1:
                    file.Position += 8;
                    break;
                case 2:
                    var length = Varint(file);
                    if (length < 0 || length > end - file.Position)
                    {
                        throw Damaged();
                    }
                    var next = file.Position + length;
                    yield return (field, null, next);
                    file.Position = next;
                    break;
                case 5:
                    file.Position += 4;
                    break;
                default:
                    throw Damaged();
            }
        }
        if (file.Position != end)
        {
            throw Damaged();
        }
    }

    private static string Text(Stream file, long end)
    {
        var length = end - file.Position;
        if (length is < 0 or > MaxNameBytes)
        {
            throw Damaged();
        }
        var bytes = new byte[length];
        file.ReadExactly(bytes);
        return Encoding.UTF8.GetString(bytes);
    }

    private static long Varint(Stream file)
    {
        long value = 0;
        for (var shift = 0; shift < 64; shift += 7)
        {
            var next = file.ReadByte();
            if (next < 0)
            {
                throw Damaged();
            }
            value |= (long)(next & 127) << shift;
            if (next < 128)
            {
                return value;
            }
        }
        throw Damaged();
    }

    private static InvalidDataException Damaged() => new("The graph file is damaged.");
}
