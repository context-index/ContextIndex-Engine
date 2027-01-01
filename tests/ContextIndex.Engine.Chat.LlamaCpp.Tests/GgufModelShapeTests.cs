// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Text;

namespace ContextIndex.Engine.Chat.LlamaCpp.Tests;

/// <summary>What a GGUF file's header states about its shape, read without opening it as a model.</summary>
public sealed class GgufModelShapeTests
{
    /// <summary>A text with its length in UTF-8 bytes, as GGUF stores it.</summary>
    private static byte[] Text(string text) => [.. BitConverter.GetBytes((ulong)Encoding.UTF8.GetByteCount(text)), .. Encoding.UTF8.GetBytes(text)];

    private static byte[] Number(string name, uint value) => [.. Text(name), .. BitConverter.GetBytes(4), .. BitConverter.GetBytes(value)];

    private static byte[] Header(params byte[][] values) =>
        [.. "GGUF"u8, .. BitConverter.GetBytes(3), .. BitConverter.GetBytes(0UL), .. BitConverter.GetBytes((ulong)values.Length), .. values.SelectMany(value => value)];

    private static byte[] Valid() => Header(
        [.. Text("general.architecture"), .. BitConverter.GetBytes(8), .. Text("qwen3")],
        Number("qwen3.block_count", 28), Number("qwen3.attention.head_count", 16), Number("qwen3.context_length", 40_960));

    [Fact]
    public void The_shape_is_read_from_a_stream()
    {
        using var stream = new MemoryStream(Valid());

        var shape = GgufModelShape.Read(stream);

        Assert.Equal(new GgufModelShape("qwen3", 28, 16, 40_960), shape);
    }

    [Fact]
    public void A_value_the_header_does_not_state_is_null()
    {
        var shape = GgufModelShape.Read(new MemoryStream(Header([.. Text("general.architecture"), .. BitConverter.GetBytes(8), .. Text("clip")])));

        Assert.Equal(new GgufModelShape("clip", null, null, null), shape);
    }

    [Fact]
    public void A_file_on_disk_is_read_as_a_stream_is()
    {
        var path = Path.Combine(Path.GetTempPath(), $"contextindex-engine-{Guid.NewGuid():N}.gguf");
        try
        {
            File.WriteAllBytes(path, Valid());

            Assert.Equal(new GgufModelShape("qwen3", 28, 16, 40_960), GgufModelShape.Read(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void No_gguf_file_is_refused()
    {
        var exception = Assert.Throws<ChatFailureException>(() => GgufModelShape.Read(new MemoryStream("not a gguf file"u8.ToArray())));

        Assert.Equal(EngineMessageCodes.ChatModelLoadFailed, exception.ErrorCode);
    }
}
