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
    /// <summary>A text with its length in UTF-8 bytes, as GGUF stores it ("\u2581" is one character but 3 bytes).</summary>
    private static byte[] Text(string text) => [.. BitConverter.GetBytes((ulong)Encoding.UTF8.GetByteCount(text)), .. Encoding.UTF8.GetBytes(text)];

    private static byte[] Header(ulong tensors, ulong values, params byte[][] content) =>
        [.. "GGUF"u8, .. BitConverter.GetBytes(3), .. BitConverter.GetBytes(tensors), .. BitConverter.GetBytes(values), .. content.SelectMany(bytes => bytes)];

    /// <summary>A value of type text (8).</summary>
    private static byte[] Value(string name, string value) => [.. Text(name), .. BitConverter.GetBytes(8), .. Text(value)];

    private static byte[] Number(string name, uint value) => [.. Text(name), .. BitConverter.GetBytes(4), .. BitConverter.GetBytes(value)];

    private static byte[] Small() => Header(
        0, 8, Value("general.architecture", "llama"), Number("llama.context_length", 128), Number("llama.embedding_length", 8), Number("llama.block_count", 1),
        Number("llama.feed_forward_length", 16), Number("llama.attention.head_count", 1), Number("llama.vocab_size", 4), Value("tokenizer.ggml.model", "no_vocab"));

    /// <summary>A list of numbers with 4 bytes each.</summary>
    private static byte[] Numbers(string name, int type, int count, int value = 1) =>
        [.. Text(name), .. BitConverter.GetBytes(9), .. BitConverter.GetBytes(type), .. BitConverter.GetBytes((ulong)count),
            .. Enumerable.Repeat(BitConverter.GetBytes(value), count).SelectMany(bytes => bytes)];

    private static byte[] Texts(string name, params string[] values) =>
        [.. Text(name), .. BitConverter.GetBytes(9), .. BitConverter.GetBytes(8), .. BitConverter.GetBytes((ulong)values.Length), .. values.SelectMany(Text)];

    /// <summary>A model with a small vocabulary that llama.cpp opens, without weights. The lists may have a wrong number of items.</summary>
    internal static byte[] WithVocabulary(string model = "llama", int scores = 262, int types = 262, uint bos = 1, int scoreType = 6, int tokenType = 5)
    {
        string[] tokens = ["<unk>", "<s>", "</s>", .. Enumerable.Range(0, 256).Select(i => $"<0x{i:X2}>"), "\u2581", "a", "\u2581a"];
        return Header(
            0, 16, Value("general.architecture", "llama"), Number("llama.context_length", 128), Number("llama.embedding_length", 8), Number("llama.block_count", 1),
            Number("llama.feed_forward_length", 16), Number("llama.attention.head_count", 1), Value("tokenizer.ggml.model", model), Value("tokenizer.ggml.pre", "default"),
            Texts("tokenizer.ggml.tokens", tokens), Numbers("tokenizer.ggml.scores", scoreType, scores), Numbers("tokenizer.ggml.token_type", tokenType, types, 1),
            Number("tokenizer.ggml.bos_token_id", bos), Number("tokenizer.ggml.eos_token_id", 2), Number("tokenizer.ggml.unknown_token_id", 0),
            Texts("tokenizer.ggml.merges", "a a"),
            Value("tokenizer.chat_template", "{% for m in messages %}<|im_start|>{{m.role}}\n{{m.content}}<|im_end|>\n{% endfor %}"));
    }

    /// <summary>
    /// The models with a vocabulary pass the check of the header, so that llama.cpp reads them in <see cref="Damaged_models_have_a_code"/>.
    /// Those with lists that do not fit are refused by the check, each with its own reason. No native runtime is needed.
    /// </summary>
    [Fact]
    public void The_models_with_a_vocabulary_reach_llama_cpp()
    {
        foreach (var model in new[] { "llama", "bert", "gpt2", "t5", "nonsense" })
        {
            using var stream = new MemoryStream(WithVocabulary(model), writable: false);
            Assert.True(GgufHeader.Check(stream), model);
        }
        (string Reason, byte[] Bytes)[] refused =
        [
            ("a list of the vocabulary does not fit the tokens", WithVocabulary(scores: 1)),
            ("a list of the vocabulary does not fit the tokens", WithVocabulary(types: 1)),
            ("a list of the vocabulary does not fit the tokens", WithVocabulary(scoreType: 5)),
            ("a list of the vocabulary does not fit the tokens", WithVocabulary(tokenType: 6)),
            ("a special token is not in the vocabulary", WithVocabulary(bos: 5000)),
        ];
        foreach (var (reason, bytes) in refused)
        {
            using var stream = new MemoryStream(bytes, writable: false);

            var exception = Assert.Throws<ChatFailureException>(() => GgufHeader.Check(stream));

            Assert.Equal(EngineMessageCodes.ChatModelLoadFailed, exception.ErrorCode);
            Assert.Contains(reason, exception.Message, StringComparison.Ordinal);
        }
    }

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
            ("a vocabulary without weights", WithVocabulary()), ("word pieces", WithVocabulary("bert")), ("byte pairs", WithVocabulary("gpt2")), ("unigrams", WithVocabulary("t5")),
            ("an unknown vocabulary", WithVocabulary("nonsense")), ("too few scores", WithVocabulary(scores: 1)), ("too few types", WithVocabulary(types: 1)),
            ("scores of another type", WithVocabulary(scoreType: 5)), ("types of another type", WithVocabulary(tokenType: 6)), ("a first token that is not there", WithVocabulary(bos: 5000)),
            .. HostileInput.Damaged(Small(), HostileInput.Rounds(100)),
            .. HostileInput.Damaged(WithVocabulary(), HostileInput.Rounds(200), seed: 8).Select(input => ("vocabulary, " + input.Name, input.Bytes)),
        ];
        try
        {
            var number = 0;
            await HostileInput.ReadAllAsync("gguf, damaged", inputs, async (bytes, token) =>
            {
                // The process may end: then the last line of the log names the input.
                HostileInput.Report($"gguf, reading {inputs[number++].Item1}");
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
