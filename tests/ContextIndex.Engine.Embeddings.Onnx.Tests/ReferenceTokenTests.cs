// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Text.Json;

namespace ContextIndex.Engine.Embeddings.Onnx.Tests;

/// <summary>
/// Byte-level BPE with <c>use_regex</c> gives the ids of the reference implementation (Hugging Face <c>tokenizers</c>). It wrote the expected
/// ids in <c>ReferenceData</c>; the README there says how.
/// </summary>
public sealed class ReferenceTokenTests
{
    internal static readonly string[] AllKinds = ["gpt2", "roberta", "roberta-prefix-space", "modernbert"];

    public static TheoryData<string> Kinds => [.. AllKinds];

    internal sealed record Reference(int PadId, IReadOnlyList<Case> Cases);

    internal sealed record Case(string Name, int MaxTokens, string Text, int[] Ids);

    internal static string TokenizerFile(string kind) => Path.Combine(AppContext.BaseDirectory, "ReferenceData", $"tokenizer-{kind}.json");

    internal static Reference Expected(string kind) => JsonSerializer.Deserialize<Reference>(
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "ReferenceData", $"expected-{kind}.json")), JsonSerializerOptions.Web)!;

    [Theory]
    [MemberData(nameof(Kinds))]
    public void Tokens_are_those_of_the_reference(string kind)
    {
        var reference = Expected(kind);
        var tokenizer = EmbeddingTokenizer.Load(TokenizerFile(kind));
        Assert.Equal(reference.PadId, tokenizer.PadId);
        Assert.Equal(101, reference.Cases.Count);
        Assert.Multiple([.. reference.Cases.Select(item => (Action)(() =>
        {
            var ids = tokenizer.Encode(item.Text, item.MaxTokens);
            Assert.True(item.Ids.SequenceEqual(ids), $"\"{item.Name}\": expected {string.Join(' ', item.Ids)}, was {string.Join(' ', ids)}.");
        }))]);
    }
}
