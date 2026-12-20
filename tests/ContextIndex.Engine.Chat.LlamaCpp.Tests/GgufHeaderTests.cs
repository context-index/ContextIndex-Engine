// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Text;

namespace ContextIndex.Engine.Chat.LlamaCpp.Tests;

/// <summary>
/// The check of the header without the native runtime. A file system answers every question for the length of a file, which is slow on a
/// network folder, so the reader asks it once.
/// </summary>
public sealed class GgufHeaderTests
{
    private const string FileEnds = "the file ends in the header";

    /// <summary>A text with its length in UTF-8 bytes, as GGUF stores it.</summary>
    private static byte[] Text(string text) => [.. BitConverter.GetBytes((ulong)Encoding.UTF8.GetByteCount(text)), .. Encoding.UTF8.GetBytes(text)];

    private static byte[] Header(ulong tensors, ulong values, params byte[][] content) =>
        [.. "GGUF"u8, .. BitConverter.GetBytes(3), .. BitConverter.GetBytes(tensors), .. BitConverter.GetBytes(values), .. content.SelectMany(bytes => bytes)];

    private static byte[] Value(string name, string value) => [.. Text(name), .. BitConverter.GetBytes(8), .. Text(value)];

    private static byte[] Number(string name, uint value) => [.. Text(name), .. BitConverter.GetBytes(4), .. BitConverter.GetBytes(value)];

    private static byte[] Texts(string name, IReadOnlyCollection<string> values) =>
        [.. Text(name), .. BitConverter.GetBytes(9), .. BitConverter.GetBytes(8), .. BitConverter.GetBytes((ulong)values.Count), .. values.SelectMany(Text)];

    /// <summary>A list of 32-bit floating point numbers.</summary>
    private static byte[] Scores(string name, int count) =>
        [.. Text(name), .. BitConverter.GetBytes(9), .. BitConverter.GetBytes(6), .. BitConverter.GetBytes((ulong)count), .. new byte[count * sizeof(float)]];

    /// <summary>A header that passes the check: every kind of value the reader skips, and one tensor.</summary>
    private static byte[] Valid(int tokens = 262)
    {
        string[] vocabulary = ["<unk>", "<s>", "</s>", "\u2581", "\u2581a", .. Enumerable.Range(0, tokens - 5).Select(i => $"t{i}")];
        return Header(
            1, 7, Value("general.architecture", "llama"), Value("tokenizer.ggml.model", "llama"), Texts("tokenizer.ggml.tokens", vocabulary),
            Scores("tokenizer.ggml.scores", tokens), Number("tokenizer.ggml.bos_token_id", 1), Texts("tokenizer.ggml.merges", ["\u2581 a"]),
            [.. Text("general.size"), .. BitConverter.GetBytes(10), .. BitConverter.GetBytes(1UL)],
            [.. Text("token_embd.weight"), .. BitConverter.GetBytes(2), .. BitConverter.GetBytes(8UL), .. BitConverter.GetBytes((ulong)tokens),
                .. BitConverter.GetBytes(0), .. BitConverter.GetBytes(0UL)]);
    }

    [Fact]
    public void The_length_of_the_file_is_asked_once()
    {
        // 262 tokens: the reader skipped each of them with its own question for the length.
        using var stream = new CountingStream(Valid());

        Assert.True(GgufHeader.Check(stream));
        Assert.Equal(1, stream.LengthCalls);
    }

    [Fact]
    public void A_long_vocabulary_asks_the_length_once()
    {
        var bytes = Valid(tokens: 150_000);
        using var stream = new CountingStream(bytes);

        Assert.True(GgufHeader.Check(stream));
        Assert.Equal(bytes.Length, stream.Position);
        Assert.Equal(1, stream.LengthCalls);
    }

    [Fact]
    public void A_file_that_is_cut_anywhere_ends_in_the_header()
    {
        var bytes = Valid();
        for (var length = 0; length < bytes.Length; length++)
        {
            using var stream = new CountingStream(bytes[..length]);

            var exception = Assert.Throws<ChatFailureException>(() => GgufHeader.Check(stream));

            Assert.Equal(EngineMessageCodes.ChatModelLoadFailed, exception.ErrorCode);
            Assert.Contains(FileEnds, exception.Message, StringComparison.Ordinal);
            Assert.Equal(1, stream.LengthCalls);
        }
    }

    [Fact]
    public void A_text_in_a_list_that_is_longer_than_the_file_ends_in_the_header()
    {
        using var stream = new CountingStream(Header(
            0, 1, Text("tokenizer.ggml.tokens"), BitConverter.GetBytes(9), BitConverter.GetBytes(8), BitConverter.GetBytes(1UL),
            BitConverter.GetBytes(1000UL), "a"u8.ToArray()));

        var exception = Assert.Throws<ChatFailureException>(() => GgufHeader.Check(stream));

        Assert.Equal(EngineMessageCodes.ChatModelLoadFailed, exception.ErrorCode);
        Assert.Contains(FileEnds, exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_file_on_disk_is_checked_as_before()
    {
        var path = Path.Combine(Path.GetTempPath(), $"contextindex-engine-{Guid.NewGuid():N}.gguf");
        try
        {
            var bytes = Valid();
            File.WriteAllBytes(path, bytes);
            Assert.True(GgufHeader.Check(path));

            File.WriteAllBytes(path, bytes[..^1]);
            var exception = Assert.Throws<ChatFailureException>(() => GgufHeader.Check(path));
            Assert.Contains(FileEnds, exception.Message, StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>Counts the questions for the length, which a file system answers one by one.</summary>
    private sealed class CountingStream(byte[] bytes) : MemoryStream(bytes, writable: false)
    {
        public int LengthCalls { get; private set; }

        public override long Length
        {
            get
            {
                LengthCalls++;
                return base.Length;
            }
        }
    }
}
