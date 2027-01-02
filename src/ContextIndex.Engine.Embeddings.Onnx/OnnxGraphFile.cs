// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Text;

namespace ContextIndex.Engine.Embeddings.Onnx;

/// <summary>An input or output of a graph.</summary>
/// <param name="Name">Its name.</param>
/// <param name="ElementType">The number of the element type in the ONNX format; 0 when it is no tensor or has none.</param>
/// <param name="Shape">The sizes, null for one that is not fixed; null when the graph says nothing about the shape.</param>
internal sealed record GraphValue(string Name, int ElementType, long?[]? Shape);

/// <summary>
/// What an ONNX file says about itself, read without loading it. The file is a protocol buffer from a stranger: it is read as a stream of
/// fields, weights are skipped, and the number of fields, the depth of graphs in graphs, the length of a name and the sum of all names are
/// limited. Nothing in it is run, and no file it names is opened.
/// </summary>
internal sealed class OnnxGraphFile
{
    public const int Int64Type = 7;
    public const int FloatType = 1;
    public const int Float16Type = 10;

    /// <summary>A protocol buffer cannot be larger, and ONNX Runtime refuses one that is.</summary>
    private const long MaxFileBytes = int.MaxValue;
    private const int MaxGraphDepth = 16;
    private const int MaxValues = 4096;
    private const int MaxRank = 16;
    private const string MicrosoftDomain = "com.microsoft";

    private readonly ProtoReader _reader;
    private readonly List<GraphValue> _inputs = [];
    private readonly List<GraphValue> _outputs = [];
    private readonly HashSet<string> _weightNames = new(StringComparer.Ordinal);
    private readonly SortedSet<string> _weightFiles = new(StringComparer.Ordinal);
    private readonly HashSet<(string Domain, string Name)> _operators = [];
    private readonly HashSet<(string Domain, string Name)> _functions = [];
    private readonly Dictionary<int, double> _elements = [];
    private long? _blockBits;
    private bool _hasGraph;

    private OnnxGraphFile(ProtoReader reader) => _reader = reader;

    /// <summary>What the caller of the graph has to feed. Weights that older files also list as inputs are left out.</summary>
    public IReadOnlyList<GraphValue> Inputs { get; private set; } = [];

    public IReadOnlyList<GraphValue> Outputs => _outputs;

    /// <summary>The files the graph takes weights from, exactly as it names them: a name can be a path to anywhere.</summary>
    public IReadOnlyCollection<string> WeightFiles => _weightFiles;

    /// <summary>
    /// Operators that neither ONNX nor ONNX Runtime has and the file does not define itself, as <c>domain::name</c>. One that loads a compiled
    /// model from a path in the graph (<c>EPContext</c>) is among them.
    /// </summary>
    public IReadOnlyList<string> ForeignOperators { get; private set; } = [];

    /// <summary>The graph has a part that a provider has compiled.</summary>
    public bool IsCompiled => _operators.Contains((MicrosoftDomain, "EPContext"));

    /// <summary>The number format of most weights, for example <c>float16</c>; null when it is not known.</summary>
    public string? Precision { get; private set; }

    /// <exception cref="InvalidDataException">The file is no ONNX graph, is damaged or goes beyond a limit.</exception>
    public static OnnxGraphFile Read(string path, CancellationToken cancellationToken)
    {
        using var file = File.OpenHandle(path);
        var length = RandomAccess.GetLength(file);
        if (length > MaxFileBytes)
        {
            throw new InvalidDataException("The graph is larger than an ONNX file can be.");
        }
        var graph = new OnnxGraphFile(new ProtoReader((position, destination) => RandomAccess.Read(file, destination, position), length, cancellationToken));
        graph.ReadModel(length);
        graph.Finish();
        return graph;
    }

    /// <summary>
    /// The inputs and outputs of a graph read from its first and last bytes alone, everything between them treated as missing: a field whose
    /// value falls there is left out, not guessed at. Not a general reader: operators, weight files and the precision are not read this way,
    /// because they depend on parts <paramref name="head"/> and <paramref name="tail"/> do not reliably cover.
    /// </summary>
    /// <param name="head">The first bytes of the file.</param>
    /// <param name="tail">The last bytes of the file; empty when none were read.</param>
    /// <param name="length">The whole file's length, so that <paramref name="tail"/> is placed correctly within it.</param>
    /// <param name="complete">
    /// Whether every field up to the end of the graph was actually read, not just skipped over by its length: false does not mean
    /// <see cref="Inputs"/> or <see cref="Outputs"/> are wrong, only that a field between <paramref name="head"/> and <paramref name="tail"/>
    /// could add to them.
    /// </param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <exception cref="ArgumentException"><paramref name="head"/> or <paramref name="tail"/> is longer than <paramref name="length"/>.</exception>
    /// <exception cref="InvalidDataException">
    /// What was read is not a valid start of an ONNX file, or <paramref name="complete"/> would be true with no graph at all.
    /// </exception>
    internal static OnnxGraphFile ReadPartial(ReadOnlyMemory<byte> head, ReadOnlyMemory<byte> tail, long length, out bool complete, CancellationToken cancellationToken)
    {
        if (length is <= 0 or > MaxFileBytes)
        {
            throw new ArgumentOutOfRangeException(nameof(length));
        }
        if (head.Length > length)
        {
            throw new ArgumentException("The head is longer than the file.", nameof(head));
        }
        if (tail.Length > length)
        {
            throw new ArgumentException("The tail is longer than the file.", nameof(tail));
        }
        var graph = new OnnxGraphFile(new ProtoReader(PartialFill(head, tail, length), length, cancellationToken));
        var read = true;
        try
        {
            graph.ReadModel(length);
        }
        catch (GapException)
        {
            read = false;
        }
        graph.FinishPartial(read);
        complete = read;
        return graph;
    }

    // Serves bytes from head or tail by position; a position between them, never fetched, is reported as a gap instead of guessed at.
    private static Func<long, Span<byte>, int> PartialFill(ReadOnlyMemory<byte> head, ReadOnlyMemory<byte> tail, long length)
    {
        var tailStart = length - tail.Length;
        return (position, destination) =>
        {
            if (position < head.Length)
            {
                var count = (int)Math.Min(destination.Length, head.Length - position);
                head.Span.Slice((int)position, count).CopyTo(destination);
                return count;
            }
            if (position >= tailStart)
            {
                var offset = (int)(position - tailStart);
                var count = (int)Math.Min(destination.Length, tail.Length - offset);
                tail.Span.Slice(offset, count).CopyTo(destination);
                return count;
            }
            throw new GapException();
        };
    }

    /// <summary>Thrown by the fill of <see cref="PartialFill"/> for a position between the head and the tail, never by a real read.</summary>
    private sealed class GapException : Exception;

    private void Finish()
    {
        if (!_hasGraph)
        {
            throw new InvalidDataException("The file has no graph.");
        }
        Inputs = [.. _inputs.Where(input => !_weightNames.Contains(input.Name))];
        ForeignOperators =
        [
            .. _operators.Where(used => used.Domain == MicrosoftDomain || !_functions.Contains(used))
                .Select(used => $"{used.Domain}::{used.Name}").Order(StringComparer.Ordinal),
        ];
        Precision = _blockBits is { } bits ? $"int{bits}" : _elements.Count == 0 ? null : TypeName(_elements.MaxBy(entry => entry.Value).Key);
    }

    // Operators, weight files and the precision are not reported from a partial read: they depend on parts head and tail do not reliably cover.
    private void FinishPartial(bool complete)
    {
        if (complete && !_hasGraph)
        {
            throw new InvalidDataException("The file has no graph.");
        }
        Inputs = [.. _inputs.Where(input => !_weightNames.Contains(input.Name))];
    }

    private static string? TypeName(int elementType) => elementType switch
    {
        FloatType => "float32",
        Float16Type => "float16",
        2 or 3 => "int8",
        11 => "float64",
        16 => "bfloat16",
        21 or 22 => "int4",
        _ => null,
    };

    // The numbers are those of onnx.proto. Fields with another number or another kind of value are skipped, as every reader of the format does.
    private void ReadModel(long end)
    {
        while (_reader.Next(end, out var field, out var wire))
        {
            switch (field, wire)
            {
                case (7, ProtoReader.Bytes): // graph
                    _hasGraph = true;
                    ReadGraph(_reader.Enter(end), depth: 0, isMain: true);
                    break;
                case (20, ProtoReader.Bytes): // training_info
                    ReadTraining(_reader.Enter(end));
                    break;
                case (25, ProtoReader.Bytes): // functions
                    ReadFunction(_reader.Enter(end));
                    break;
                default:
                    _reader.Skip(wire, end);
                    break;
            }
        }
    }

    private void ReadTraining(long end)
    {
        while (_reader.Next(end, out var field, out var wire))
        {
            if (field is 1 or 2 && wire == ProtoReader.Bytes) // initialization, algorithm
            {
                ReadGraph(_reader.Enter(end), depth: 1, isMain: false);
            }
            else
            {
                _reader.Skip(wire, end);
            }
        }
    }

    private void ReadFunction(long end)
    {
        string name = "", domain = "";
        while (_reader.Next(end, out var field, out var wire))
        {
            switch (field, wire)
            {
                case (1, ProtoReader.Bytes):
                    name = _reader.Text(end);
                    break;
                case (7, ProtoReader.Bytes): // node
                    ReadNode(_reader.Enter(end), depth: 1);
                    break;
                case (10, ProtoReader.Bytes):
                    domain = _reader.Text(end);
                    break;
                case (11, ProtoReader.Bytes): // attribute_proto
                    ReadAttribute(_reader.Enter(end), depth: 1);
                    break;
                default:
                    _reader.Skip(wire, end);
                    break;
            }
        }
        _functions.Add((domain, name));
    }

    private void ReadGraph(long end, int depth, bool isMain)
    {
        if (depth > MaxGraphDepth)
        {
            throw new InvalidDataException("The graphs of the file are nested too deeply.");
        }
        while (_reader.Next(end, out var field, out var wire))
        {
            switch (field, wire)
            {
                case (1, ProtoReader.Bytes): // node
                    ReadNode(_reader.Enter(end), depth);
                    break;
                case (5, ProtoReader.Bytes): // initializer
                    AddWeightName(ReadTensor(_reader.Enter(end)), isMain);
                    break;
                case (11, ProtoReader.Bytes) when isMain:
                    Add(_inputs, ReadValue(_reader.Enter(end)));
                    break;
                case (12, ProtoReader.Bytes) when isMain:
                    Add(_outputs, ReadValue(_reader.Enter(end)));
                    break;
                case (15, ProtoReader.Bytes): // sparse_initializer
                    AddWeightName(ReadSparseTensor(_reader.Enter(end)), isMain);
                    break;
                default:
                    _reader.Skip(wire, end);
                    break;
            }
        }
    }

    private void AddWeightName(string name, bool isMain)
    {
        if (isMain)
        {
            _weightNames.Add(name);
        }
    }

    private static void Add(List<GraphValue> values, GraphValue value)
    {
        if (values.Count == MaxValues)
        {
            throw new InvalidDataException("The graph has too many inputs or outputs.");
        }
        values.Add(value);
    }

    private void ReadNode(long end, int depth)
    {
        string type = "", domain = "";
        long? bits = null;
        while (_reader.Next(end, out var field, out var wire))
        {
            switch (field, wire)
            {
                case (4, ProtoReader.Bytes):
                    type = _reader.Text(end);
                    break;
                case (5, ProtoReader.Bytes):
                    var (name, number) = ReadAttribute(_reader.Enter(end), depth);
                    bits = name == "bits" ? number : bits;
                    break;
                case (7, ProtoReader.Bytes):
                    domain = _reader.Text(end);
                    break;
                default:
                    _reader.Skip(wire, end);
                    break;
            }
        }
        if (domain is not ("" or "ai.onnx" or "ai.onnx.ml" or MicrosoftDomain or "com.microsoft.nchwc") || (domain == MicrosoftDomain && type == "EPContext"))
        {
            _operators.Add((domain, type));
        }
        if (domain == MicrosoftDomain && type == "MatMulNBits")
        {
            _blockBits = bits is 2 or 8 ? bits : 4;
        }
    }

    private (string Name, long Number) ReadAttribute(long end, int depth)
    {
        var name = "";
        var number = 0L;
        while (_reader.Next(end, out var field, out var wire))
        {
            switch (field, wire)
            {
                case (1, ProtoReader.Bytes):
                    name = _reader.Text(end);
                    break;
                case (3, ProtoReader.Varint):
                    number = _reader.Number(end);
                    break;
                case (5 or 10, ProtoReader.Bytes): // t, tensors
                    ReadTensor(_reader.Enter(end));
                    break;
                case (6 or 11, ProtoReader.Bytes): // g, graphs
                    ReadGraph(_reader.Enter(end), depth + 1, isMain: false);
                    break;
                case (22 or 23, ProtoReader.Bytes): // sparse_tensor, sparse_tensors
                    ReadSparseTensor(_reader.Enter(end));
                    break;
                default:
                    _reader.Skip(wire, end);
                    break;
            }
        }
        return (name, number);
    }

    private string ReadSparseTensor(long end)
    {
        var name = "";
        while (_reader.Next(end, out var field, out var wire))
        {
            if (field is 1 or 2 && wire == ProtoReader.Bytes) // values, indices
            {
                var tensor = ReadTensor(_reader.Enter(end));
                name = field == 1 ? tensor : name;
            }
            else
            {
                _reader.Skip(wire, end);
            }
        }
        return name;
    }

    private string ReadTensor(long end)
    {
        var name = "";
        var elementType = 0;
        var elements = 1d;
        bool isExternal = false, hasFile = false;
        while (_reader.Next(end, out var field, out var wire))
        {
            switch (field, wire)
            {
                case (1, ProtoReader.Varint): // dims, one by one or packed
                    elements *= Size(_reader.Number(end));
                    break;
                case (1, ProtoReader.Bytes):
                    for (var packed = _reader.Enter(end); _reader.Position < packed;)
                    {
                        elements *= Size(_reader.Number(packed));
                    }
                    break;
                case (2, ProtoReader.Varint):
                    elementType = (int)_reader.Number(end);
                    break;
                case (8, ProtoReader.Bytes):
                    name = _reader.Text(end);
                    break;
                case (13, ProtoReader.Bytes): // external_data
                    hasFile |= ReadExternalEntry(_reader.Enter(end));
                    break;
                case (14, ProtoReader.Varint): // data_location
                    isExternal = _reader.Number(end) == 1;
                    break;
                default:
                    _reader.Skip(wire, end);
                    break;
            }
        }
        if (isExternal && !hasFile)
        {
            throw new InvalidDataException("A tensor is in another file, but the graph does not say in which.");
        }
        if (elementType is > 0 and < 64)
        {
            _elements[elementType] = _elements.GetValueOrDefault(elementType) + elements;
        }
        return name;
    }

    private static double Size(long size) =>
        size >= 0 ? size : throw new InvalidDataException("A tensor has a negative size.");

    /// <summary>
    /// One key and value about the place of a tensor. The file counts also when the tensor does not say that it is external: the parts of a
    /// tensor can be spread over the file, and a reader that merges them would use it.
    /// </summary>
    private bool ReadExternalEntry(long end)
    {
        string key = "", value = "";
        while (_reader.Next(end, out var field, out var wire))
        {
            switch (field, wire)
            {
                case (1, ProtoReader.Bytes):
                    key = _reader.Text(end);
                    break;
                case (2, ProtoReader.Bytes):
                    value = _reader.Text(end);
                    break;
                default:
                    _reader.Skip(wire, end);
                    break;
            }
        }
        if (key != "location")
        {
            return false;
        }
        _weightFiles.Add(value);
        return true;
    }

    private GraphValue ReadValue(long end)
    {
        var name = "";
        var elementType = 0;
        List<long?>? shape = null;
        while (_reader.Next(end, out var field, out var wire))
        {
            switch (field, wire)
            {
                case (1, ProtoReader.Bytes):
                    name = _reader.Text(end);
                    break;
                case (2, ProtoReader.Bytes): // type
                    ReadType(_reader.Enter(end), ref elementType, ref shape);
                    break;
                default:
                    _reader.Skip(wire, end);
                    break;
            }
        }
        return new GraphValue(name, elementType, shape?.ToArray());
    }

    private void ReadType(long end, ref int elementType, ref List<long?>? shape)
    {
        while (_reader.Next(end, out var field, out var wire))
        {
            if ((field, wire) != (1, ProtoReader.Bytes)) // tensor_type
            {
                _reader.Skip(wire, end);
                continue;
            }
            var tensor = _reader.Enter(end);
            while (_reader.Next(tensor, out field, out wire))
            {
                switch (field, wire)
                {
                    case (1, ProtoReader.Varint):
                        elementType = (int)_reader.Number(tensor);
                        break;
                    case (2, ProtoReader.Bytes):
                        ReadShape(_reader.Enter(tensor), shape ??= []);
                        break;
                    default:
                        _reader.Skip(wire, tensor);
                        break;
                }
            }
        }
    }

    private void ReadShape(long end, List<long?> shape)
    {
        while (_reader.Next(end, out var field, out var wire))
        {
            if ((field, wire) != (1, ProtoReader.Bytes)) // dim
            {
                _reader.Skip(wire, end);
                continue;
            }
            if (shape.Count == MaxRank)
            {
                throw new InvalidDataException("An input or output has too many dimensions.");
            }
            long? size = null;
            var dimension = _reader.Enter(end);
            while (_reader.Next(dimension, out field, out wire))
            {
                if ((field, wire) == (1, ProtoReader.Varint) && _reader.Number(dimension) is var value)
                {
                    size = value > 0 ? value : null; // Some exporters write -1 or 0 for a size that is not fixed.
                }
                else if ((field, wire) != (1, ProtoReader.Varint))
                {
                    _reader.Skip(wire, dimension);
                }
            }
            shape.Add(size);
        }
    }
}

/// <summary>
/// The fields of a protocol buffer, one after the other, with limits on what a hostile source can cost. <paramref name="fill"/> gives the
/// bytes at a position, into a span no longer than asked for; a source with fewer than that (the end of the file, or a gap the caller does
/// not have) returns less, never more.
/// </summary>
internal sealed class ProtoReader(Func<long, Span<byte>, int> fill, long length, CancellationToken cancellationToken)
{
    public const int Varint = 0;
    public const int Bytes = 2;

    private const int Fixed64 = 1;
    private const int Fixed32 = 5;
    private const int BufferSize = 64 * 1024;
    private const int MaxTextBytes = 1024;

    /// <summary>Far above the graph of a large model, which has less than a million.</summary>
    private const int MaxFields = 10_000_000;
    private const int MaxAllTextBytes = 32 * 1024 * 1024;

    private readonly byte[] _buffer = new byte[BufferSize];
    private long _bufferStart;
    private int _bufferCount;
    private int _values;
    private int _text;

    public long Position { get; private set; }

    /// <summary>The next field of the message that ends at <paramref name="end"/>; false at its end.</summary>
    public bool Next(long end, out int field, out int wire)
    {
        field = wire = 0;
        if (Position == end)
        {
            return false;
        }
        var tag = Number(end);
        if (tag is < 8 or > uint.MaxValue)
        {
            throw Damaged();
        }
        field = (int)(tag >> 3);
        wire = (int)(tag & 7);
        return true;
    }

    /// <summary>A number of variable length.</summary>
    public long Number(long end)
    {
        if (++_values > MaxFields)
        {
            throw new InvalidDataException("The file has too many fields.");
        }
        if ((_values & 0xFFF) == 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
        }
        var value = 0UL;
        for (var shift = 0; shift < 70; shift += 7)
        {
            var next = ReadByte(end);
            value |= (ulong)(next & 0x7F) << shift;
            if (next < 0x80)
            {
                return (long)value;
            }
        }
        throw Damaged();
    }

    /// <summary>Goes into a field of bytes and returns where it ends, which is never behind the end of what it is in.</summary>
    public long Enter(long end)
    {
        var size = Number(end);
        return size >= 0 && size <= end - Position ? Position + size : throw Damaged();
    }

    public string Text(long end)
    {
        var last = Enter(end);
        var size = (int)Math.Min(last - Position, MaxTextBytes + 1);
        if (size > MaxTextBytes || (_text += size) > MaxAllTextBytes)
        {
            throw new InvalidDataException("The names in the file are too long.");
        }
        Span<byte> bytes = stackalloc byte[size];
        for (var i = 0; i < size; i++)
        {
            bytes[i] = ReadByte(last);
        }
        return Encoding.UTF8.GetString(bytes);
    }

    public void Skip(int wire, long end)
    {
        switch (wire)
        {
            case Varint:
                Number(end);
                break;
            case Bytes:
                Position = Enter(end);
                break;
            case Fixed64 or Fixed32:
                var size = wire == Fixed64 ? 8 : 4;
                Position = end - Position >= size ? Position + size : throw Damaged();
                break;
            default:
                // Groups, which the format does not use, and numbers without a meaning.
                throw Damaged();
        }
    }

    private byte ReadByte(long end)
    {
        if (Position >= end)
        {
            throw Damaged();
        }
        if (Position < _bufferStart || Position >= _bufferStart + _bufferCount)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _bufferStart = Position;
            _bufferCount = fill(Position, _buffer.AsSpan(0, (int)Math.Min(BufferSize, length - Position)));
            if (_bufferCount == 0)
            {
                throw Damaged(); // The file became shorter.
            }
        }
        return _buffer[Position++ - _bufferStart];
    }

    private static InvalidDataException Damaged() => new("The file is damaged or no ONNX graph.");
}
