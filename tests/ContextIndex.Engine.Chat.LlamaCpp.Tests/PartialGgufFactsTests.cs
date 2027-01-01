// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Text;

namespace ContextIndex.Engine.Chat.LlamaCpp.Tests;

/// <summary>A model's architecture facts, read from the first bytes of a GGUF file alone, before it is downloaded.</summary>
public sealed class PartialGgufFactsTests
{
    private static byte[] Text(string text) => [.. BitConverter.GetBytes((ulong)Encoding.UTF8.GetByteCount(text)), .. Encoding.UTF8.GetBytes(text)];

    private static byte[] Header(ulong tensors, params byte[][] content) =>
        [.. "GGUF"u8, .. BitConverter.GetBytes(3), .. BitConverter.GetBytes(tensors), .. BitConverter.GetBytes((ulong)content.Length),
            .. content.SelectMany(bytes => bytes)];

    private static byte[] Value(string name, string value) => [.. Text(name), .. BitConverter.GetBytes(8), .. Text(value)];

    private static byte[] Number(string name, uint value) => [.. Text(name), .. BitConverter.GetBytes(4), .. BitConverter.GetBytes(value)];

    private static byte[] Texts(string name, IReadOnlyCollection<string> values) =>
        [.. Text(name), .. BitConverter.GetBytes(9), .. BitConverter.GetBytes(8), .. BitConverter.GetBytes((ulong)values.Count), .. values.SelectMany(Text)];

    private static byte[] Valid(int tokens = 5) =>
        Header(
            0,
            Value("general.architecture", "qwen3"),
            Number("qwen3.block_count", 28),
            Number("qwen3.embedding_length", 2048),
            Number("qwen3.attention.head_count", 16),
            Number("qwen3.attention.head_count_kv", 8),
            Number("qwen3.attention.key_length", 128),
            Number("qwen3.context_length", 262144),
            Texts("tokenizer.ggml.tokens", [.. Enumerable.Range(0, tokens).Select(i => $"t{i}")]));

    [Fact]
    public void The_whole_header_within_the_head_reads_every_fact()
    {
        var bytes = Valid();

        var facts = PartialGgufFacts.Read(bytes, bytes.Length);

        Assert.Equal(new PartialGgufFacts("qwen3", 262144, 28, 8, 128, 16, 2048, 5), facts);
    }

    [Fact]
    public void A_head_that_does_not_reach_the_whole_header_reads_nothing()
    {
        var bytes = Valid(tokens: 50_000);

        // Far short of the full header: the vocabulary alone is tens of kilobytes.
        var facts = PartialGgufFacts.Read(bytes.AsMemory(0, 64), bytes.Length);

        Assert.Null(facts);
    }

    [Fact]
    public void A_longer_head_than_was_first_tried_can_still_succeed()
    {
        var bytes = Valid(tokens: 50_000);

        var facts = PartialGgufFacts.Read(bytes, bytes.Length);

        Assert.NotNull(facts);
        Assert.Equal("qwen3", facts.Architecture);
        Assert.Equal(50_000, facts.VocabularyTokens);
    }

    [Fact]
    public void No_gguf_file_at_all_fails_when_the_head_is_the_whole_file()
    {
        var bytes = "not a gguf file"u8.ToArray();

        Assert.Throws<ChatFailureException>(() => PartialGgufFacts.Read(bytes, bytes.Length));
    }

    [Fact]
    public void A_fact_the_header_does_not_name_is_null()
    {
        var bytes = Header(0, Value("general.architecture", "llama"), Texts("tokenizer.ggml.tokens", ["a", "b"]));

        var facts = PartialGgufFacts.Read(bytes, bytes.Length);

        Assert.Equal(new PartialGgufFacts("llama", null, null, null, null, null, null, 2), facts);
    }
}
