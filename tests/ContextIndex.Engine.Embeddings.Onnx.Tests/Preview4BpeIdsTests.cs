// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ContextIndex.Engine.Embeddings.Onnx.Tokenizers;

namespace ContextIndex.Engine.Embeddings.Onnx.Tests;

/// <summary>
/// <see cref="EmbeddingTokenizerIds.Preview4"/> for BPE files: the ids are those of the released tokenizer (<see cref="Preview4BpeTokenizer"/>),
/// so that stored vectors still fit, while <see cref="EmbeddingTokenizerIds.Reference"/> keeps the ids of the reference implementation.
/// </summary>
public sealed class Preview4BpeIdsTests : IDisposable
{
    private const string WholeText = """{ "type": "ByteLevel", "add_prefix_space": false, "use_regex": false }""";

    private readonly string _file = Path.GetTempFileName();

    public void Dispose() => File.Delete(_file);

    /// <summary>A tiny byte-level BPE file. The added token has the id 9.</summary>
    private static string Json(string preTokenizer = WholeText, string token = "<m>", string flag = "special", string normalizer = "null", string type = "\"BPE\"") => $$"""
        {
          "added_tokens": [ { "id": 9, "content": "{{token}}", "{{flag}}": true } ],
          "normalizer": {{normalizer}},
          "pre_tokenizer": {{preTokenizer}},
          "model": { "type": {{type}},
            "vocab": { "a": 0, "b": 1, "Ġ": 2, "ab": 3, "Ġab": 4, "c": 5, "!": 7, "a!": 8, "<": 10, "m": 11, ">": 12 },
            "merges": [ "a b", "Ġ ab", "a !" ] }
        }
        """;

    private IEmbeddingTokenizer Load(string json, EmbeddingTokenizerIds ids)
    {
        File.WriteAllText(_file, json, Encoding.UTF8);
        return EmbeddingTokenizer.Load(_file, ids);
    }

    private static Preview4BpeTokenizer Released(string json)
    {
        using var document = JsonDocument.Parse(json);
        return Preview4BpeTokenizer.FromJson(document.RootElement);
    }

    /// <summary>One file per rule that has changed, with ids worked out by hand: a rule that is missing or mixed up fails its own case.</summary>
    public static TheoryData<string, string, string, int[], int[]> Rules => new()
    {
        { "use_regex is not named", Json("""{ "type": "ByteLevel", "add_prefix_space": false }"""), "a!", [0, 7], [8] },
        {
            "add_prefix_space after a split",
            Json("""
                { "type": "Sequence", "pretokenizers": [ { "type": "Split", "pattern": { "String": "!" }, "behavior": "Isolated" },
                                                         { "type": "ByteLevel", "add_prefix_space": true, "use_regex": false } ] }
                """),
            "ab!ab", [4, 2, 7, 4], [4, 7, 3]
        },
        { "lstrip", Json(flag: "lstrip"), "ab <m>ab", [3, 9, 3], [3, 2, 9, 3] },
        { "rstrip", Json(flag: "rstrip"), "ab<m> ab", [3, 9, 3], [3, 9, 4] },
        { "single_word", Json(flag: "single_word"), "ab<m>", [3, 10, 11, 12], [3, 9] },
        { "normalized", Json(token: "<M>", flag: "normalized", normalizer: """{ "type": "Lowercase" }"""), "ab<m>", [3, 9], [3, 10, 11, 12] },
        {
            "nothing left after the normalizer",
            Json("""{ "type": "ByteLevel", "add_prefix_space": true, "use_regex": false }""",
                normalizer: """{ "type": "Replace", "pattern": { "String": "!" }, "content": "" }"""),
            "!", [], [2]
        },
    };

    [Theory]
    [MemberData(nameof(Rules))]
    public void Each_changed_rule_has_both_ids(string rule, string json, string text, int[] reference, int[] preview4)
    {
        Assert.NotEmpty(rule);
        Assert.Equal(preview4, Released(json).Encode(text, 64));
        Assert.Equal(preview4, Load(json, EmbeddingTokenizerIds.Preview4).Encode(text, 64));
        Assert.Equal(reference, Load(json, EmbeddingTokenizerIds.Reference).Encode(text, 64));
        Assert.Equal(reference, EmbeddingTokenizer.Load(_file).Encode(text, 64));
    }

    /// <summary>No vectors exist for a file the old version refused, so an application can ask for the old ids for all its models.</summary>
    [Theory]
    [InlineData("""{ "type": "ByteLevel", "add_prefix_space": false, "use_regex": true }""", "\"BPE\"")]
    [InlineData("""{ "type": "Sequence", "pretokenizers": [ { "type": "ByteLevel", "add_prefix_space": false, "use_regex": true } ] }""", "\"BPE\"")]
    [InlineData("""{ "type": "ByteLevel", "add_prefix_space": false }""", "null")]
    public void A_file_the_old_version_refused_gets_the_reference_ids(string preTokenizer, string type)
    {
        var json = Json(preTokenizer, flag: "lstrip", type: type);
        Assert.Throws<InvalidDataException>(() => Released(json));
        Assert.Equal([0, 7, 9], Load(json, EmbeddingTokenizerIds.Preview4).Encode("a! <m>", 64));
    }

    /// <summary>The files of GPT-2, RoBERTa and ModernBERT as they are published: not read before, so there is one set of ids.</summary>
    [Theory]
    [MemberData(nameof(ReferenceTokenTests.Kinds), MemberType = typeof(ReferenceTokenTests))]
    public void Published_forms_that_were_refused_give_the_reference_ids(string kind)
    {
        Assert.ThrowsAny<Exception>(() => Released(File.ReadAllText(ReferenceTokenTests.TokenizerFile(kind))));
        AssertReference(kind, EmbeddingTokenizer.Load(ReferenceTokenTests.TokenizerFile(kind), EmbeddingTokenizerIds.Preview4));
    }

    /// <summary>
    /// The same files with the type of the model, the form of all-distilroberta-v1: the old version read them with other ids. The reference ids
    /// come from <c>ReferenceData</c>, the old ones from the released tokenizer.
    /// </summary>
    [Theory]
    [InlineData("gpt2")]
    [InlineData("roberta")]
    [InlineData("roberta-prefix-space")]
    public void A_file_with_changed_ids_gives_both_sets(string kind)
    {
        var json = Variant(kind, "none");
        AssertReference(kind, Load(json, EmbeddingTokenizerIds.Reference));

        var released = Released(json);
        var preview4 = Load(json, EmbeddingTokenizerIds.Preview4);
        Assert.Equal(released.PadId, preview4.PadId);
        var cases = ReferenceTokenTests.Expected(kind).Cases;
        Assert.All(cases, item => Assert.Equal(released.Encode(item.Text, item.MaxTokens), preview4.Encode(item.Text, item.MaxTokens)));
        // Without a difference this test would also pass with the switch left out.
        Assert.Contains(cases, item => !item.Ids.SequenceEqual(preview4.Encode(item.Text, item.MaxTokens)));
    }

    public static MatrixTheoryData<string, string> Variants => new(
        ["bytelevel-bpe", "sentencepiece-bpe", "gpt2", "roberta", "roberta-prefix-space"],
        ["none", "lstrip", "rstrip", "single_word", "normalized", "add_prefix_space"]);

    /// <summary>Generated files and texts, also cut ones: every id, and every text that cannot be encoded, is as in the released version.</summary>
    [Theory]
    [MemberData(nameof(Variants))]
    public void Generated_files_give_the_ids_of_the_released_version(string kind, string change)
    {
        var json = Variant(kind, change);
        var released = Released(json);
        var preview4 = Assert.IsType<BpeTokenizer>(Load(json, EmbeddingTokenizerIds.Preview4));
        Assert.Equal(released.PadId, preview4.PadId);
        Assert.Equal(released.SpecialTokenCount, preview4.SpecialTokenCount);
        foreach (var text in Texts(json))
        {
            foreach (var maxTokens in new[] { 4096, 7 })
            {
                var expected = Encode(released, text, maxTokens);
                var actual = Encode(preview4, text, maxTokens);
                Assert.True(expected.SequenceEqual(actual),
                    $"{JsonSerializer.Serialize(text)}, {maxTokens}: expected {string.Join(' ', expected)}, was {string.Join(' ', actual)}.");
            }
        }
    }

    /// <summary>The forms of the built-in models (Qwen, EmbeddingGemma) have one set of ids.</summary>
    [Theory]
    [InlineData("bytelevel-bpe")]
    [InlineData("sentencepiece-bpe")]
    public void The_forms_of_the_built_in_models_do_not_depend_on_the_choice(string kind)
    {
        var json = Variant(kind, "none");
        var reference = Load(json, EmbeddingTokenizerIds.Reference);
        var preview4 = Load(json, EmbeddingTokenizerIds.Preview4);
        Assert.All(Texts(json), text => Assert.Equal(Encode(reference, text, 4096), Encode(preview4, text, 4096)));
    }

    private static void AssertReference(string kind, IEmbeddingTokenizer tokenizer) =>
        Assert.All(ReferenceTokenTests.Expected(kind).Cases, item => Assert.Equal(item.Ids, tokenizer.Encode(item.Text, item.MaxTokens)));

    /// <summary>The ids, or -1 for a text the file has no tokens for.</summary>
    private static int[] Encode(IEmbeddingTokenizer tokenizer, string text, int maxTokens)
    {
        try
        {
            return tokenizer.Encode(text, maxTokens);
        }
        catch (Exception exception) when (exception is InvalidDataException or ArgumentException)
        {
            return [-1];
        }
    }

    /// <summary>A tokenizer of <c>ReferenceData</c> that names its type, with one flag set on every added token or on every ByteLevel step.</summary>
    private static string Variant(string kind, string change)
    {
        var root = JsonNode.Parse(File.ReadAllText(ReferenceTokenTests.TokenizerFile(kind)))!;
        root["model"]!["type"] = "BPE";
        if (change == "add_prefix_space")
        {
            var preTokenizer = root["pre_tokenizer"]!;
            IEnumerable<JsonNode?> steps = preTokenizer["pretokenizers"] is JsonArray list ? list : [preTokenizer];
            foreach (var step in steps.Where(step => (string?)step!["type"] == "ByteLevel")) step!["add_prefix_space"] = true;
        }
        else if (change != "none")
        {
            foreach (var token in root["added_tokens"]!.AsArray()) token![change] = true;
        }
        return root.ToJsonString();
    }

    /// <summary>The texts of the reference, and 400 texts of parts that meet the changed rules, always the same ones.</summary>
    private static IEnumerable<string> Texts(string json)
    {
        foreach (var item in ReferenceTokenTests.Expected("roberta").Cases) yield return item.Text;
        var added = JsonNode.Parse(json)!["added_tokens"]!.AsArray().Select(token => (string)token!["content"]!);
        string[] parts = [.. added, " ", "  ", "\n", "\t", "\u00a0", "the", "The", "order", "a", "'s", "!", "42", "é", "e\u0301", "订单", "😀", "_", "<", ">"];
        var random = new Random(20261224);
        for (var i = 0; i < 400; i++)
            yield return string.Concat(Enumerable.Range(0, random.Next(1, 12)).Select(_ => parts[random.Next(parts.Length)]));
    }
}
