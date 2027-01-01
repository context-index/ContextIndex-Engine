// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Text;

namespace ContextIndex.Engine.Chat.LlamaCpp.Tests;

/// <summary>Reasoning facts read from a GGUF file's chat template alone, without opening the model.</summary>
public sealed class LlamaCppReasoningFactsTests
{
    private static byte[] Text(string text) => [.. BitConverter.GetBytes((ulong)Encoding.UTF8.GetByteCount(text)), .. Encoding.UTF8.GetBytes(text)];

    private static byte[] Header(params byte[][] content) =>
        [.. "GGUF"u8, .. BitConverter.GetBytes(3), .. BitConverter.GetBytes(0UL), .. BitConverter.GetBytes((ulong)content.Length),
            .. content.SelectMany(bytes => bytes)];

    private static byte[] Value(string name, string value) => [.. Text(name), .. BitConverter.GetBytes(8), .. Text(value)];

    private static string Write(byte[] bytes)
    {
        var path = Path.Combine(Path.GetTempPath(), $"contextindex-engine-{Guid.NewGuid():N}.gguf");
        File.WriteAllBytes(path, bytes);
        return path;
    }

    [Fact]
    public void A_template_without_a_switch_always_reasons()
    {
        var path = Write(Header(Value("tokenizer.chat_template", "{{ '<think>' }}...{{ '</think>' }}")));
        try
        {
            var facts = LlamaCppReasoningFacts.Read(path);

            Assert.Equal(new LlamaCppReasoningFacts(true, true), facts);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void A_template_with_a_switch_can_turn_reasoning_on_and_off()
    {
        var path = Write(Header(Value("tokenizer.chat_template", "{% if enable_thinking %}{{ '<think>' }}{% endif %}...{{ '</think>' }}")));
        try
        {
            var facts = LlamaCppReasoningFacts.Read(path);

            Assert.Equal(new LlamaCppReasoningFacts(true, false), facts);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void A_template_without_a_reasoning_block_does_not_reason()
    {
        var path = Write(Header(Value("tokenizer.chat_template", "{{ messages }}")));
        try
        {
            var facts = LlamaCppReasoningFacts.Read(path);

            Assert.Equal(new LlamaCppReasoningFacts(false, false), facts);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void A_file_with_no_chat_template_does_not_reason()
    {
        var path = Write(Header());
        try
        {
            var facts = LlamaCppReasoningFacts.Read(path);

            Assert.Equal(new LlamaCppReasoningFacts(false, false), facts);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void No_file_reads_nothing()
    {
        Assert.Null(LlamaCppReasoningFacts.Read(Path.Combine(Path.GetTempPath(), $"contextindex-engine-{Guid.NewGuid():N}.gguf")));
    }
}
