// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Text.Json;
using System.Text.Json.Nodes;
using ContextIndex.Engine.Embeddings.Onnx.Tokenizers;

namespace ContextIndex.Engine.Embeddings.Onnx.Tests;

/// <summary>
/// <see cref="EmbeddingTokenizer.IdsDifferFromPreview4"/> tells per file whether <see cref="EmbeddingTokenizerIds.Reference"/> and
/// <see cref="EmbeddingTokenizerIds.Preview4"/> can give other ids. The answer is checked against the encoding itself: where it says "differs", some
/// text gets other ids; where it says "same", no text does.
/// </summary>
public sealed class TokenizerVersionTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("ci-engine-tokenizer-version-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string Write(string json)
    {
        var path = Path.Combine(_folder, $"{Guid.NewGuid():N}.json");
        File.WriteAllText(path, json);
        return path;
    }

    /// <summary>Whether some text gets other ids with <see cref="EmbeddingTokenizerIds.Preview4"/>, found by encoding.</summary>
    private static bool EncodingDiffers(string path, IEnumerable<string> texts)
    {
        var reference = EmbeddingTokenizer.Load(path, EmbeddingTokenizerIds.Reference);
        var preview4 = EmbeddingTokenizer.Load(path, EmbeddingTokenizerIds.Preview4);
        return texts.Any(text => !Preview4BpeIdsTests.Encode(reference, text, 4096).SequenceEqual(Preview4BpeIdsTests.Encode(preview4, text, 4096)));
    }

    /// <summary>A file whose BPE splitting differs: the type of the model is named and <c>use_regex</c> is not, as in all-distilroberta-v1.</summary>
    [Theory]
    [InlineData("gpt2")]
    [InlineData("roberta")]
    [InlineData("roberta-prefix-space")]
    public void A_file_with_other_splitting_is_reported_as_different(string kind)
    {
        var path = Write(Preview4BpeIdsTests.Variant(kind, "none"));
        Assert.True(EmbeddingTokenizer.IdsDifferFromPreview4(path));
        Assert.True(EncodingDiffers(path, Preview4BpeIdsTests.Texts(File.ReadAllText(path))));
    }

    /// <summary>The byte-level BPE of Qwen and the SentencePiece BPE of Gemma have one set of ids.</summary>
    [Theory]
    [InlineData("bytelevel-bpe")]
    [InlineData("sentencepiece-bpe")]
    public void A_file_with_the_same_splitting_is_reported_as_same(string kind)
    {
        var path = Write(Preview4BpeIdsTests.Variant(kind, "none"));
        Assert.False(EmbeddingTokenizer.IdsDifferFromPreview4(path));
        Assert.False(EncodingDiffers(path, Preview4BpeIdsTests.Texts(File.ReadAllText(path))));
    }

    /// <summary>Files as they are published (without the type of the model): the old version refused them, so there is one set of ids.</summary>
    [Theory]
    [MemberData(nameof(ReferenceTokenTests.Kinds), MemberType = typeof(ReferenceTokenTests))]
    public void A_published_file_the_old_version_refused_is_reported_as_same(string kind)
    {
        var path = ReferenceTokenTests.TokenizerFile(kind);
        Assert.False(EmbeddingTokenizer.IdsDifferFromPreview4(path));
        Assert.False(EncodingDiffers(path, ReferenceTokenTests.Expected(kind).Cases.Select(item => item.Text)));
    }

    public static MatrixTheoryData<string, string> Variants => Preview4BpeIdsTests.Variants;

    /// <summary>
    /// Every generated file, with 400 texts of parts that meet the changed rules: the answer is true exactly when a text gets other ids. A file
    /// the answer calls different but whose ids never differ would make an application embed its documents again for nothing.
    /// </summary>
    [Theory]
    [MemberData(nameof(Variants))]
    public void The_answer_is_true_exactly_when_a_text_gets_other_ids(string kind, string change)
    {
        var json = Preview4BpeIdsTests.Variant(kind, change);
        var path = Write(json);
        var answer = EmbeddingTokenizer.IdsDifferFromPreview4(path);
        var found = EncodingDiffers(path, Preview4BpeIdsTests.Texts(json));
        // A file with a normalizer and a token with "normalized" is called different without an example: the normalizer can change the text next
        // to a token, and the old version normalized the pieces between the tokens one by one. A file without one has no such case.
        if (change == "normalized" && kind is "bytelevel-bpe" or "sentencepiece-bpe") Assert.True(answer);
        else Assert.Equal(found, answer);
        Assert.True(answer || !found);
    }

    /// <summary>The Unigram files that split at white space first differ; those with the Metaspace step alone do not.</summary>
    [Fact]
    public void A_unigram_file_that_splits_at_white_space_is_reported_as_different()
    {
        var folder = Path.Combine(AppContext.BaseDirectory, "ReferenceData");
        var plain = Path.Combine(folder, "tokenizer-unigram.json");
        string[] texts = ["order  total", "a   b", "the order\nis  paid", " leading", "ok"];
        // As gte-multilingual-base: the normalizer does not fold spaces, which makes a difference for the splitting.
        var unfolded = (JsonObject)JsonNode.Parse(File.ReadAllText(plain))!;
        unfolded["normalizer"] = unfolded["normalizer"]!["normalizers"]![0]!.DeepClone();
        var unfoldedPlain = Write(unfolded.ToJsonString());

        Assert.False(EmbeddingTokenizer.IdsDifferFromPreview4(unfoldedPlain));
        Assert.False(EncodingDiffers(unfoldedPlain, texts));

        using var data = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "whitespace-split.json")));
        var group = data.RootElement.GetProperty("groups").EnumerateArray().Single(g => g.GetProperty("name").GetString() == "always");
        var root = JsonNode.Parse(unfolded.ToJsonString())!;
        root["pre_tokenizer"] = JsonNode.Parse(group.GetProperty("preTokenizer").GetRawText());
        var split = Write(root.ToJsonString());
        Assert.True(EmbeddingTokenizer.IdsDifferFromPreview4(split));
        Assert.True(EncodingDiffers(split, texts));
    }

    [Fact]
    public void A_wordpiece_file_is_reported_as_same()
    {
        Assert.False(EmbeddingTokenizer.IdsDifferFromPreview4(Path.Combine(AppContext.BaseDirectory, "ReferenceData", "tokenizer-wordpiece.json")));
    }

    [Fact]
    public void A_missing_or_unsupported_file_fails_as_loading_does()
    {
        Assert.Equal(EngineMessageCodes.EmbeddingModelInvalid,
            Assert.Throws<EmbeddingException>(() => EmbeddingTokenizer.IdsDifferFromPreview4(Path.Combine(_folder, "missing.json"))).ErrorCode);
        var other = Write("""{ "model": { "type": "WordLevel", "vocab": {} } }""");
        Assert.Throws<EmbeddingException>(() => EmbeddingTokenizer.IdsDifferFromPreview4(other));
        Assert.Throws<EmbeddingException>(() => EmbeddingTokenizer.IdsDifferFromPreview4(Write("not json")));
        Assert.Throws<ArgumentException>(() => EmbeddingTokenizer.IdsDifferFromPreview4(" "));
    }
}
