// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Buffers.Binary;
using System.Text;

namespace ContextIndex.Engine.Chat.LlamaCpp;

/// <summary>
/// Checks the header of a GGUF file. llama.cpp ends the whole process when some values are missing or have another type or number than it
/// expects. This cannot make a file from a stranger safe, but a damaged or unsuitable one is refused with a reason.
/// </summary>
internal static class GgufHeader
{
    private const ulong MaxEntries = 1_000_000;
    private const int MaxNameBytes = 64 * 1024;
    private const int MaxDimensions = 4;

    private enum Kind
    {
        UInt8, Int8, UInt16, Int16, UInt32, Int32, Float32, Bool, Text, List, UInt64, Int64, Float64,
    }

    /// <summary>The text (if it is short), the type of the items and their number.</summary>
    private sealed record Value(Kind Type, string? Text = null, long? Number = null, Kind Items = default, ulong Count = 0);

    /// <returns>True, so that it can be used as a call with a result.</returns>
    /// <exception cref="ChatFailureException">The file is no GGUF file with a vocabulary that llama.cpp can open.</exception>
    public static bool Check(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 64 * 1024);
        return Check(stream);
    }

    /// <summary>Checks the header that starts at the position of <paramref name="stream"/>, which must be able to seek.</summary>
    /// <exception cref="ChatFailureException">The content is no GGUF file with a vocabulary that llama.cpp can open.</exception>
    internal static bool Check(Stream stream)
    {
        CheckVocabulary(Read(stream));
        return true;
    }

    /// <summary>Checks the header of an image projector (<c>mmproj</c>) file: a GGUF file of the architecture <c>clip</c>.</summary>
    /// <exception cref="ChatFailureException">With <see cref="EngineMessageCodes.ChatProjectorLoadFailed"/>.</exception>
    public static bool CheckProjector(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 64 * 1024);
        return CheckProjector(stream);
    }

    /// <summary>Checks the header of an image projector that starts at the position of <paramref name="stream"/>.</summary>
    /// <exception cref="ChatFailureException">With <see cref="EngineMessageCodes.ChatProjectorLoadFailed"/>.</exception>
    internal static bool CheckProjector(Stream stream)
    {
        Dictionary<string, Value> values;
        try
        {
            values = Read(stream);
        }
        catch (ChatFailureException failure) when (failure.ErrorCode == EngineMessageCodes.ChatModelLoadFailed)
        {
            throw new ChatFailureException(new EngineMessage(EngineMessageCodes.ChatProjectorLoadFailed, failure.EngineMessage.Args), failure);
        }
        if (values.GetValueOrDefault("general.architecture") is not { Type: Kind.Text, Text: "clip" })
        {
            throw new ChatFailureException(EngineMessage.Create(EngineMessageCodes.ChatProjectorLoadFailed, ("Error", "it is no image projector")));
        }
        return true;
    }

    private static Dictionary<string, Value> Read(Stream stream)
    {
        var reader = new Reader(stream);
        if (reader.UInt32() != 0x46554747)
        {
            throw Invalid("it is no GGUF file");
        }
        if (reader.UInt32() is not (2 or 3))
        {
            throw Invalid("an unknown version of GGUF");
        }
        var tensors = reader.Count(MaxEntries);
        var values = new Dictionary<string, Value>(StringComparer.Ordinal);
        for (var left = reader.Count(MaxEntries); left > 0; left--)
        {
            if (!values.TryAdd(reader.Name(), reader.Value()))
            {
                throw Invalid("a value stands twice in the header");
            }
        }
        for (; tensors > 0; tensors--)
        {
            reader.Name();
            var dimensions = reader.UInt32();
            if (dimensions > MaxDimensions)
            {
                throw Invalid("a tensor has too many dimensions");
            }
            // The dimensions, the type and the offset: llama.cpp checks them itself.
            reader.Skip((dimensions * sizeof(ulong)) + sizeof(uint) + sizeof(ulong));
        }
        return values;
    }

    private static ChatFailureException Invalid(string reason) =>
        new(EngineMessage.Create(EngineMessageCodes.ChatModelLoadFailed, ("Error", reason)));

    private static void CheckVocabulary(Dictionary<string, Value> values)
    {
        if (values.GetValueOrDefault("general.architecture")?.Type != Kind.Text)
        {
            throw Invalid("the architecture is missing");
        }
        // Without a vocabulary the model loads, but the first text to count ends the process.
        if (values.GetValueOrDefault("tokenizer.ggml.model") is not { Type: Kind.Text, Text: not (null or "" or "none" or "no_vocab") })
        {
            throw Invalid("the model has no vocabulary");
        }
        if (values.GetValueOrDefault("tokenizer.ggml.tokens") is not { Type: Kind.List, Items: Kind.Text, Count: > 0 and <= int.MaxValue } tokens)
        {
            throw Invalid("the vocabulary is empty");
        }
        // llama.cpp reads one of these per token without looking at their number.
        CheckList("tokenizer.ggml.scores", tokens.Count, Kind.Float32);
        CheckList("tokenizer.ggml.token_type", tokens.Count, Kind.Int32, Kind.UInt32);
        CheckList("tokenizer.ggml.merges", null, Kind.Text);
        foreach (var (name, value) in values)
        {
            if (name.StartsWith("tokenizer.ggml.", StringComparison.Ordinal) && name.EndsWith("_token_id", StringComparison.Ordinal)
                && (value.Type != Kind.UInt32 || (value.Number >= (long)tokens.Count && value.Number != uint.MaxValue)))
            {
                throw Invalid("a special token is not in the vocabulary");
            }
        }
        if (values.GetValueOrDefault("tokenizer.chat_template") is { Type: not Kind.Text })
        {
            throw Invalid("the chat template is no text");
        }

        void CheckList(string name, ulong? count, params ReadOnlySpan<Kind> types)
        {
            if (values.TryGetValue(name, out var list)
                && (list.Type != Kind.List || !types.Contains(list.Items) || (count is { } expected && list.Count != expected)))
            {
                throw Invalid("a list of the vocabulary does not fit the tokens");
            }
        }
    }

    /// <summary>Reads little-endian values and never beyond the end of the file, whatever a length says.</summary>
    /// <remarks>
    /// The length of the file is asked once. A file system answers every call to <see cref="Stream.Length"/>, and a header has one text per
    /// token (about 150,000 for Qwen): on a network folder that took more than 30 minutes.
    /// </remarks>
    private sealed class Reader(Stream stream)
    {
        private readonly byte[] _bytes = new byte[sizeof(ulong)];
        private readonly long _length = stream.Length;

        public uint UInt32() => BinaryPrimitives.ReadUInt32LittleEndian(Bytes(sizeof(uint)));

        public ulong Count(ulong maximum)
        {
            var count = BinaryPrimitives.ReadUInt64LittleEndian(Bytes(sizeof(ulong)));
            return count <= maximum ? count : throw Invalid("the header names too many entries");
        }

        public string Name() => Text(MaxNameBytes) ?? throw Invalid("a name is too long");

        public Value Value()
        {
            var type = Type();
            switch (type)
            {
                case Kind.Text:
                    return new Value(type, Text(MaxNameBytes));
                case Kind.List:
                    var items = Type();
                    var count = Count(long.MaxValue);
                    if (items == Kind.List)
                    {
                        throw Invalid("a list of lists is not supported");
                    }
                    if (items != Kind.Text)
                    {
                        var size = (ulong)SizeOf(items);
                        Skip(count <= long.MaxValue / size ? count * size : ulong.MaxValue);
                    }
                    else
                    {
                        // Every text has at least its length, so the loop ends with the file.
                        for (var i = 0UL; i < count; i++)
                        {
                            Skip(Count(long.MaxValue));
                        }
                    }
                    return new Value(type, Items: items, Count: count);
                case Kind.UInt32:
                    return new Value(type, Number: UInt32());
                default:
                    Skip((ulong)SizeOf(type));
                    return new Value(type);
            }
        }

        public void Skip(ulong bytes)
        {
            if (bytes > (ulong)(_length - stream.Position))
            {
                throw Invalid("the file ends in the header");
            }
            stream.Seek((long)bytes, SeekOrigin.Current);
        }

        private static int SizeOf(Kind type) => type switch
        {
            Kind.UInt8 or Kind.Int8 or Kind.Bool => 1,
            Kind.UInt16 or Kind.Int16 => 2,
            Kind.UInt32 or Kind.Int32 or Kind.Float32 => 4,
            _ => 8,
        };

        private Kind Type()
        {
            var type = UInt32();
            return type <= (uint)Kind.Float64 ? (Kind)type : throw Invalid("an unknown type");
        }

        /// <summary>A text, or null for one longer than <paramref name="maximum"/>, which is skipped.</summary>
        private string? Text(int maximum)
        {
            var length = Count(long.MaxValue);
            if (length > (ulong)maximum)
            {
                Skip(length);
                return null;
            }
            var bytes = new byte[length];
            ReadExactly(bytes);
            return Encoding.UTF8.GetString(bytes);
        }

        private ReadOnlySpan<byte> Bytes(int count)
        {
            ReadExactly(_bytes.AsSpan(0, count));
            return _bytes.AsSpan(0, count);
        }

        private void ReadExactly(Span<byte> bytes)
        {
            if (stream.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false) < bytes.Length)
            {
                throw Invalid("the file ends in the header");
            }
        }
    }
}
