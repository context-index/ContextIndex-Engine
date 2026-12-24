// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Text;

namespace ContextIndex.Engine.Chat.LlamaCpp.Tests;

/// <summary>What a GGUF file says about the memory its layers take, with made-up files.</summary>
public sealed class ModelMemoryTests
{
    /// <summary>A text with its length in UTF-8 bytes, as GGUF stores it.</summary>
    private static byte[] Text(string text) => [.. BitConverter.GetBytes((ulong)Encoding.UTF8.GetByteCount(text)), .. Encoding.UTF8.GetBytes(text)];

    private static byte[] Number(string name, uint value) => [.. Text(name), .. BitConverter.GetBytes(4), .. BitConverter.GetBytes(value)];

    private static byte[] Small(string name, ushort value) => [.. Text(name), .. BitConverter.GetBytes(2), .. BitConverter.GetBytes(value)];

    private static byte[] Numbers(string name, params int[] values) =>
        [.. Text(name), .. BitConverter.GetBytes(9), .. BitConverter.GetBytes(5), .. BitConverter.GetBytes((ulong)values.Length), .. values.SelectMany(BitConverter.GetBytes)];

    private static byte[] Tokens(int count) =>
        [.. Text("tokenizer.ggml.tokens"), .. BitConverter.GetBytes(9), .. BitConverter.GetBytes(8), .. BitConverter.GetBytes((ulong)count),
            .. Enumerable.Range(0, count).SelectMany(token => Text("t" + token))];

    private static byte[][] Shape(uint layers = 2) =>
    [
        [.. Text("general.architecture"), .. BitConverter.GetBytes(8), .. Text("llama")],
        Number("llama.block_count", layers), Number("llama.embedding_length", 64), Number("llama.attention.head_count", 4), Tokens(1000),
    ];

    /// <summary>A file with tensors one after the other; each size is a multiple of the alignment of 32 bytes.</summary>
    private static byte[] Gguf(byte[][] values, params (string Name, int Bytes)[] tensors)
    {
        var offset = 0;
        var list = new List<byte>();
        foreach (var (name, bytes) in tensors)
        {
            list.AddRange([.. Text(name), .. BitConverter.GetBytes(1), .. BitConverter.GetBytes((ulong)bytes), .. BitConverter.GetBytes(0), .. BitConverter.GetBytes((ulong)offset)]);
            offset += bytes;
        }
        byte[] header =
        [
            .. "GGUF"u8, .. BitConverter.GetBytes(3), .. BitConverter.GetBytes((ulong)tensors.Length), .. BitConverter.GetBytes((ulong)values.Length),
            .. values.SelectMany(value => value), .. list,
        ];
        return [.. header, .. new byte[((header.Length + 31) / 32 * 32) - header.Length], .. new byte[offset]];
    }

    private static readonly (string, int)[] Tensors =
        [("token_embd.weight", 640), ("blk.0.attn_q.weight", 96), ("blk.0.ffn_up.weight", 32), ("blk.1.attn_q.weight", 256), ("output_norm.weight", 32), ("output.weight", 320)];

    private static LlamaModelMemory? Read(byte[] file, int contextTokens = 256, int parallel = 1, long projector = 0)
    {
        using var stream = new MemoryStream(file);
        return LlamaModelMemory.Create(GgufHeader.ReadSizes(stream), contextTokens, parallel, projector);
    }

    [Fact]
    public void The_weights_of_each_layer_come_from_the_file()
    {
        var memory = Read(Gguf(Shape(), Tensors))!;
        Assert.Equal([128L, 256L], memory.LayerBytes);
        Assert.Equal((352L, 3), (memory.OutputBytes, memory.Layers));
        // 256 tokens, 4 heads with 16 numbers for the key and 16 for the value, 2 bytes each.
        Assert.Equal(256L * 4 * 32 * 2, memory.ContextBytesPerLayer);
        // The driver, and a batch of 512, 4 bytes, the larger one of the vocabulary and the attention (256 x 4), and 8 times the width.
        Assert.Equal((300L << 20) + (512L * 4 * (1024 + (8 * 64))), memory.FixedBytes);
    }

    [Fact]
    public void A_model_without_an_output_of_its_own_needs_its_embeddings_twice() =>
        Assert.Equal(640 + 32, Read(Gguf(Shape(), Tensors[..^1]))!.OutputBytes);

    [Fact]
    public void All_answers_at_once_and_the_projector_are_counted()
    {
        var one = Read(Gguf(Shape(), Tensors), contextTokens: 257)!;
        var two = Read(Gguf(Shape(), Tensors), contextTokens: 512, parallel: 2, projector: 7)!;
        Assert.Equal(one.ContextBytesPerLayer * 2, two.ContextBytesPerLayer);
        // The driver is there once.
        Assert.Equal(((one.FixedBytes - LlamaModelMemory.RuntimeBytes) * 2) + LlamaModelMemory.RuntimeBytes + 7, two.FixedBytes);
    }

    [Fact]
    public void Of_a_value_per_layer_the_largest_one_counts()
    {
        var memory = Read(Gguf([.. Shape(), Numbers("llama.attention.head_count_kv", 0, 2), Number("llama.attention.key_length", 32)], Tensors))!;
        Assert.Equal(256L * 2 * (32 + 16) * 2, memory.ContextBytesPerLayer);
    }

    [Fact]
    public void More_layers_never_take_less_and_the_output_is_counted_with_the_first_one()
    {
        var memory = new LlamaModelMemory([10, 500, 20], 100, 3, 1000);
        Assert.Equal([0L, 1103, 1526, 1629, 1639], Enumerable.Range(0, 5).Select(memory.BytesFor));
        Assert.Equal([0, 0, 1, 2, 4], new long[] { 0, 1102, 1103, 1526, 1639 }.Select(memory.LayersWithin));
    }

    [Fact]
    public void A_file_that_does_not_say_enough_has_no_sizes()
    {
        Assert.Null(Read(Gguf(Shape()[..2], Tensors)));
        Assert.Null(Read(Gguf(Shape(layers: 0), Tensors)));
        Assert.Null(Read(Gguf(Shape(), ("blk.x.weight", 32))));
        // A tensor that begins behind the end of the file.
        var cut = Gguf(Shape(), Tensors)[..^640];
        Assert.Throws<ChatFailureException>(() => Read(cut));
    }

    [Fact]
    public void The_other_parts_of_a_model_are_read_too()
    {
        var folder = Directory.CreateTempSubdirectory("ci-engine-parts-");
        try
        {
            var first = Path.Combine(folder.FullName, "model-00001-of-00002.gguf");
            File.WriteAllBytes(first, Gguf([.. Shape(), Small("split.count", 2)], Tensors[..3]));
            Assert.Null(LlamaModelMemory.Read(new LlamaCppModelOptions(first), 256));
            File.WriteAllBytes(Path.Combine(folder.FullName, "model-00002-of-00002.gguf"), Gguf([Small("split.count", 2)], Tensors[3..]));
            var memory = LlamaModelMemory.Read(new LlamaCppModelOptions(first), 256)!;
            Assert.Equal([128L, 256L], memory.LayerBytes);
            Assert.Equal(352L, memory.OutputBytes);
            // A part under another name cannot be found.
            var other = Path.Combine(folder.FullName, "other.gguf");
            File.Copy(first, other);
            Assert.Null(LlamaModelMemory.Read(new LlamaCppModelOptions(other), 256));
        }
        finally
        {
            folder.Delete(true);
        }
    }
}
