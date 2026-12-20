// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Text;
using ContextIndex.Engine.Testing;

namespace ContextIndex.Engine.Chat.LlamaCpp.Tests;

/// <summary>
/// Damaged GGUF files with the real runtime on the processor. llama.cpp is native code in the process of the host: a crash there ends the
/// test process, so that the whole run fails.
/// </summary>
[Collection(nameof(Robustness))]
public sealed class GgufRobustnessTests
{
    private static byte[] Text(string text) => [.. BitConverter.GetBytes((ulong)text.Length), .. Encoding.UTF8.GetBytes(text)];

    private static byte[] Header(ulong tensors, ulong values, params byte[][] content) =>
        [.. "GGUF"u8, .. BitConverter.GetBytes(3), .. BitConverter.GetBytes(tensors), .. BitConverter.GetBytes(values), .. content.SelectMany(bytes => bytes)];

    /// <summary>A value of type text (8).</summary>
    private static byte[] Value(string name, string value) => [.. Text(name), .. BitConverter.GetBytes(8), .. Text(value)];

    private static byte[] Number(string name, uint value) => [.. Text(name), .. BitConverter.GetBytes(4), .. BitConverter.GetBytes(value)];

    private static byte[] Small() => Header(
        0, 8, Value("general.architecture", "llama"), Number("llama.context_length", 128), Number("llama.embedding_length", 8), Number("llama.block_count", 1),
        Number("llama.feed_forward_length", 16), Number("llama.attention.head_count", 1), Number("llama.vocab_size", 4), Value("tokenizer.ggml.model", "no_vocab"));

    [Fact]
    public async Task Damaged_models_have_a_code()
    {
        var path = Path.Combine(Path.GetTempPath(), $"contextindex-engine-{Guid.NewGuid():N}.gguf");
        (string, byte[])[] inputs =
        [
            ("no content", Header(0, 0)), ("countless tensors", Header(ulong.MaxValue, 0)), ("countless values", Header(0, ulong.MaxValue)),
            ("many tensors", Header(1UL << 40, 0)), ("many values", Header(0, 1UL << 40)),
            ("a huge name", Header(0, 1, BitConverter.GetBytes(1UL << 60))), ("a huge text", Header(0, 1, Text("a"), BitConverter.GetBytes(8), BitConverter.GetBytes(ulong.MaxValue))),
            ("a huge list", Header(0, 1, Text("a"), BitConverter.GetBytes(9), BitConverter.GetBytes(4), BitConverter.GetBytes(1UL << 61))),
            ("a list of lists", Header(0, 1, Text("a"), BitConverter.GetBytes(9), BitConverter.GetBytes(9), BitConverter.GetBytes(5UL))),
            ("an unknown type", Header(0, 1, Text("a"), BitConverter.GetBytes(99))), ("the same name twice", Header(0, 2, Value("a", "b"), Value("a", "b"))),
            ("alignment zero", Header(0, 1, Number("general.alignment", 0))), ("an unknown architecture", Header(0, 1, Value("general.architecture", "nonsense"))),
            ("zero heads", Header(0, 3, Value("general.architecture", "llama"), Number("llama.embedding_length", 8), Number("llama.attention.head_count", 0))),
            ("a tensor with huge dimensions", Header(
                1, 1, Value("general.architecture", "llama"), Text("token_embd.weight"), BitConverter.GetBytes(4), BitConverter.GetBytes(1UL << 62), BitConverter.GetBytes(1UL << 62),
                BitConverter.GetBytes(1UL << 62), BitConverter.GetBytes(1UL << 62), BitConverter.GetBytes(0), BitConverter.GetBytes(0UL))),
            ("a tensor with 99 dimensions", Header(1, 1, Value("general.architecture", "llama"), Text("t"), BitConverter.GetBytes(99))),
            ("a small model without tensors", Small()),
            .. HostileInput.Damaged(Small(), HostileInput.Rounds(100)),
        ];
        try
        {
            await HostileInput.ReadAllAsync("gguf, damaged", inputs, async (bytes, token) =>
            {
                await File.WriteAllBytesAsync(path, bytes, token);
                await using var model = await LlamaCppChatModel.OpenAsync(new LlamaCppModelOptions(path), token);
                await model.AskAsync(new ChatModelRequest([new ChatMessage(ChatRole.User, "x")]), token);
            }, exception => exception is ChatFailureException, TimeSpan.FromSeconds(120));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
