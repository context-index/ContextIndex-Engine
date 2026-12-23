// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Text;
using System.Text.Json;
using ContextIndex.Engine.Embeddings.Onnx.Tokenizers;

namespace ContextIndex.Engine.Embeddings.Onnx.Tests;

/// <summary>
/// The tokenizers over small synthetic <c>tokenizer.json</c> files. The expected ids of the word-piece cases come from the reference
/// implementation (Hugging Face <c>tokenizers</c>).
/// </summary>
public sealed class TokenizerTests : IDisposable
{
    private readonly string _file = Path.GetTempFileName();

    /// <summary>Byte-level BPE (Qwen style) with a token at the end.</summary>
    private const string ByteLevelJson = """
        {
          "added_tokens": [ { "id": 9, "content": "<|endoftext|>", "special": true } ],
          "normalizer": { "type": "NFC" },
          "pre_tokenizer": { "type": "Sequence", "pretokenizers": [
            { "type": "Split", "pattern": { "Regex": " ?\\p{L}+|\\s+" }, "behavior": "Isolated", "invert": false },
            { "type": "ByteLevel", "add_prefix_space": false, "trim_offsets": false, "use_regex": false } ] },
          "post_processor": { "type": "TemplateProcessing",
            "single": [ { "Sequence": { "id": "A", "type_id": 0 } }, { "SpecialToken": { "id": "<|endoftext|>", "type_id": 0 } } ],
            "special_tokens": { "<|endoftext|>": { "id": "<|endoftext|>", "ids": [9], "tokens": ["<|endoftext|>"] } } },
          "model": { "type": "BPE", "byte_fallback": false, "unk_token": null,
            "vocab": { "a": 0, "b": 1, "Ġ": 2, "ab": 3, "Ġab": 4, "c": 5 },
            "merges": [ "a b", "Ġ ab" ] }
        }
        """;

    /// <summary>SentencePiece BPE with byte tokens (Gemma style).</summary>
    private const string SentencePieceJson = """
        {
          "added_tokens": [ { "id": 0, "content": "<bos>", "special": true }, { "id": 1, "content": "<eos>", "special": true },
                            { "id": 2, "content": "<pad>", "special": true }, { "id": 3, "content": "\n\n", "special": false } ],
          "normalizer": { "type": "Replace", "pattern": { "String": " " }, "content": "▁" },
          "pre_tokenizer": { "type": "Split", "pattern": { "String": " " }, "behavior": "MergedWithPrevious", "invert": false },
          "post_processor": { "type": "TemplateProcessing",
            "single": [ { "SpecialToken": { "id": "<bos>", "type_id": 0 } }, { "Sequence": { "id": "A", "type_id": 0 } }, { "SpecialToken": { "id": "<eos>", "type_id": 0 } } ],
            "special_tokens": { "<bos>": { "id": "<bos>", "ids": [0], "tokens": ["<bos>"] }, "<eos>": { "id": "<eos>", "ids": [1], "tokens": ["<eos>"] } } },
          "model": { "type": "BPE", "byte_fallback": true, "unk_token": "<unk>", "fuse_unk": true,
            "vocab": { "<bos>": 0, "<eos>": 1, "<pad>": 2, "\n\n": 3, "<unk>": 4, "h": 5, "i": 6, "▁": 7, "hi": 8, "▁hi": 9,
                       "<0xC3>": 10, "<0xA9>": 11 },
            "merges": [ ["h", "i"], ["▁", "hi"] ] }
        }
        """;

    /// <summary>A BERT tokenizer with a tiny vocabulary.</summary>
    private const string SyntheticJson = """
        {
          "version": "1.0", "truncation": null, "padding": null,
          "added_tokens": [
            { "id": 0, "content": "[PAD]", "single_word": false, "lstrip": false, "rstrip": false, "normalized": false, "special": true },
            { "id": 1, "content": "[UNK]", "single_word": false, "lstrip": false, "rstrip": false, "normalized": false, "special": true },
            { "id": 2, "content": "[CLS]", "single_word": false, "lstrip": false, "rstrip": false, "normalized": false, "special": true },
            { "id": 3, "content": "[SEP]", "single_word": false, "lstrip": false, "rstrip": false, "normalized": false, "special": true },
            { "id": 4, "content": "[MASK]", "single_word": false, "lstrip": false, "rstrip": false, "normalized": false, "special": true } ],
          "normalizer": { "type": "BertNormalizer", "clean_text": true, "handle_chinese_chars": true, "strip_accents": null, "lowercase": true },
          "pre_tokenizer": { "type": "BertPreTokenizer" },
          "post_processor": { "type": "TemplateProcessing",
            "single": [ { "SpecialToken": { "id": "[CLS]", "type_id": 0 } }, { "Sequence": { "id": "A", "type_id": 0 } }, { "SpecialToken": { "id": "[SEP]", "type_id": 0 } } ],
            "special_tokens": { "[CLS]": { "id": "[CLS]", "ids": [2], "tokens": ["[CLS]"] }, "[SEP]": { "id": "[SEP]", "ids": [3], "tokens": ["[SEP]"] } } },
          "model": { "type": "WordPiece", "unk_token": "[UNK]", "continuing_subword_prefix": "##", "max_input_chars_per_word": 100,
            "vocab": { "[PAD]": 0, "[UNK]": 1, "[CLS]": 2, "[SEP]": 3, "[MASK]": 4, "order": 5, "##s": 6, "cancel": 7, "##led": 8, "the": 9, "was": 10,
                       ".": 11, ",": 12, "!": 13, "cafe": 14, "resume": 15, "straße": 16, "ορ": 17, "##ος": 18,
                       "οδος": 19, "订": 20, "单": 21, "a": 22, "##b": 23, "##c": 24, "ab": 25, "test": 26, "?": 27 } }
        }
        """;

    /// <summary>SentencePiece Unigram (XLM-RoBERTa style).</summary>
    private const string UnigramJson = """
        {
          "added_tokens": [ { "id": 0, "content": "<s>", "special": true }, { "id": 1, "content": "<pad>", "special": true },
                            { "id": 2, "content": "</s>", "special": true }, { "id": 3, "content": "<unk>", "special": true } ],
          "normalizer": { "type": "Replace", "pattern": { "Regex": " {2,}" }, "content": " " },
          "model": { "type": "Unigram", "unk_id": 3,
            "vocab": [ ["<s>", 0], ["<pad>", 0], ["</s>", 0], ["<unk>", 0], ["▁", -3], ["▁ab", -2], ["a", -4], ["b", -4], ["ab", -2.5], ["▁a", -5], ["😀", -4] ] }
        }
        """;

    /// <summary>Reference ids of the synthetic tokenizer (Hugging Face tokenizers 0.23, truncation keeps [CLS] and [SEP]).</summary>
    public static TheoryData<string, int, int[]> SyntheticCases => new()
    {
        { "The orders was cancelled!", 4096, [2, 9, 5, 6, 10, 7, 8, 13, 3] },
        { "The orders was cancelled!", 5, [2, 9, 5, 6, 3] },
        // Accents stripped with the lower case; ß is no accent; a word that cannot be matched completely is [UNK].
        { "Café, Résumé? STRASSE Straße", 4096, [2, 14, 12, 15, 27, 1, 16, 3] },
        // Lower case per character, as the reference (Σ becomes σ, not the final ς).
        { "ΟΔΟΣ ορος", 4096, [2, 1, 17, 18, 3] },
        // CJK ideographs are words of their own.
        { "订单 abc abd", 4096, [2, 20, 21, 25, 24, 1, 3] },
        { "订单 abc abd", 5, [2, 20, 21, 25, 3] },
        // Special tokens written in the text stay whole.
        { "[MASK] order [SEP]x", 4096, [2, 4, 5, 3, 1, 3] },
        { "zzz order", 4096, [2, 1, 5, 3] },
        // Words longer than max_input_chars_per_word are [UNK].
        { string.Concat(Enumerable.Repeat("ab", 60)), 4096, [2, 1, 3] },
    };

    public void Dispose() => File.Delete(_file);

    private IEmbeddingTokenizer Load(string json)
    {
        File.WriteAllText(_file, json, Encoding.UTF8);
        return EmbeddingTokenizer.Load(_file);
    }

    private void AssertRefused(string json)
    {
        var exception = Assert.Throws<EmbeddingException>(() => Load(json));
        Assert.Equal(EngineMessageCodes.EmbeddingModelInvalid, exception.ErrorCode);
        Assert.IsType<InvalidDataException>(exception.InnerException);
    }

    [Theory]
    [MemberData(nameof(SyntheticCases))]
    public void Word_piece_matches_the_reference(string text, int maxTokens, int[] expected)
    {
        var tokenizer = Assert.IsType<WordPieceTokenizer>(Load(SyntheticJson));
        Assert.Equal(expected, tokenizer.Encode(text, maxTokens));
        Assert.Equal(0, tokenizer.PadId);
    }

    [Fact]
    public void Byte_level_bpe_merges_by_rank_and_keeps_the_end_token()
    {
        var tokenizer = Assert.IsType<BpeTokenizer>(Load(ByteLevelJson));
        Assert.Equal(9, tokenizer.PadId);
        Assert.Equal([3, 4, 5, 9], tokenizer.Encode("ab abc", 64));
        Assert.Equal([3, 9], tokenizer.Encode("ab abc", 2));
        Assert.Equal([3, 9, 9], tokenizer.Encode("ab<|endoftext|>", 64));
        Assert.Throws<InvalidDataException>(() => tokenizer.Encode("z", 64));
    }

    [Fact]
    public void Sentence_piece_bpe_uses_byte_tokens_and_added_tokens()
    {
        var tokenizer = Load(SentencePieceJson);
        Assert.Equal(2, tokenizer.PadId);
        Assert.Equal([0, 8, 9, 1], tokenizer.Encode("hi hi", 64));
        Assert.Equal([0, 8, 10, 11, 3, 8, 1], tokenizer.Encode("hié\n\nhi", 64));
        Assert.Equal([0, 4, 1], tokenizer.Encode("zz", 64));
    }

    [Fact]
    public void Unigram_takes_the_most_likely_pieces()
    {
        var tokenizer = Assert.IsType<UnigramTokenizer>(Load(UnigramJson));
        Assert.Equal(1, tokenizer.PadId);
        Assert.Equal([0, 5, 2], tokenizer.Encode("ab", 64));
        // Spaces are collapsed; "▁ab" + "ab" is likelier than single letters; unknown characters in a row are one token.
        Assert.Equal([0, 5, 8, 5, 2], tokenizer.Encode("abab   ab", 64));
        Assert.Equal([0, 5, 3, 2], tokenizer.Encode("abzz", 64));
        Assert.Equal([0, 5, 10, 2], tokenizer.Encode("ab😀", 64));
        Assert.Equal([0, 5, 2, 2], tokenizer.Encode("ab</s>", 64));
        Assert.Equal([0, 5, 2], tokenizer.Encode("ab ab ab", 3));
    }

    /// <summary>The steps of gte-multilingual, over the vocabulary of <see cref="UnigramJson"/>.</summary>
    private static readonly string WhitespaceSplitJson = UnigramJson.Replace(
        """ "normalizer": { "type": "Replace", "pattern": { "Regex": " {2,}" }, "content": " " },""",
        """ "pre_tokenizer": { "type": "Sequence", "pretokenizers": [ { "type": "WhitespaceSplit" }, { "type": "Metaspace", "replacement": "▁" } ] },""",
        StringComparison.Ordinal);

    /// <summary>The ids of the reference, and the ones up to 0.1.0-preview.4, which stay available for stored vectors.</summary>
    [Theory]
    [InlineData("ab ab", new[] { 0, 5, 5, 2 }, new[] { 0, 5, 5, 2 })]
    [InlineData("ab  ab", new[] { 0, 5, 5, 2 }, new[] { 0, 5, 4, 5, 2 })]
    [InlineData("ab ", new[] { 0, 5, 2 }, new[] { 0, 5, 4, 2 })]
    [InlineData("  ab", new[] { 0, 5, 2 }, new[] { 0, 4, 5, 2 })]
    [InlineData("ab\n\nab", new[] { 0, 5, 5, 2 }, new[] { 0, 5, 3, 8, 2 })]
    [InlineData("  ", new[] { 0, 2 }, new[] { 0, 4, 4, 2 })]
    public void White_space_gives_no_tokens_when_the_file_splits_at_it(string text, int[] reference, int[] preview4)
    {
        Assert.Equal(reference, Load(WhitespaceSplitJson).Encode(text, 64));
        Assert.Equal(reference, EmbeddingTokenizer.Load(_file, EmbeddingTokenizerIds.Reference).Encode(text, 64));
        Assert.Equal(preview4, EmbeddingTokenizer.Load(_file, EmbeddingTokenizerIds.Preview4).Encode(text, 64));
    }

    /// <summary>Only the two steps in this order are known to give these ids; everything else keeps the ids it had.</summary>
    [Theory]
    [InlineData("""{ "type": "Sequence", "pretokenizers": [ { "type": "Metaspace" }, { "type": "WhitespaceSplit" } ] }""")]
    [InlineData("""{ "type": "Sequence", "pretokenizers": [ { "type": "WhitespaceSplit" } ] }""")]
    [InlineData("""{ "type": "Sequence", "pretokenizers": [ { "type": "WhitespaceSplit" }, { "type": "Metaspace", "replacement": "_" } ] }""")]
    [InlineData("""{ "type": "Sequence", "pretokenizers": [ 1, 2 ] }""")]
    [InlineData("""{ "type": "Sequence" }""")]
    [InlineData("""{ "type": "Metaspace" }""")]
    [InlineData("null")]
    public void Other_steps_keep_their_ids(string preTokenizer)
    {
        var tokenizer = Assert.IsType<UnigramTokenizer>(Load(UnigramJson.Replace(
            "\"model\":", $"\"pre_tokenizer\": {preTokenizer}, \"model\":", StringComparison.Ordinal)));
        Assert.False(tokenizer.SplitsAtWhitespace);
        Assert.Equal([0, 5, 5, 4, 2], tokenizer.Encode("ab  ab ", 64));
    }

    [Fact]
    public void The_choice_of_the_ids_changes_no_other_tokenizer()
    {
        string[] texts = ["", " ", "ab  ab ", "hi  hi\n\nhi ", " the  order "];
        foreach (var json in new[] { SyntheticJson, SentencePieceJson, UnigramJson })
        {
            var tokenizer = Load(json);
            var preview4 = EmbeddingTokenizer.Load(_file, EmbeddingTokenizerIds.Preview4);
            Assert.All(texts, text => Assert.Equal(tokenizer.Encode(text, 64), preview4.Encode(text, 64)));
        }
        Assert.Throws<ArgumentOutOfRangeException>(() => EmbeddingTokenizer.Load(_file, (EmbeddingTokenizerIds)2));
    }

    /// <summary>The table of characters is binary data of the model file: a size or a position outside it must not end in a crash later.</summary>
    [Theory]
    [InlineData("")]
    [InlineData("00")]
    [InlineData("00000080")]
    [InlineData("FFFFFFFF")]
    [InlineData("FCFFFF7F")]
    [InlineData("0800000000000000")]
    [InlineData("0300000000000000")]
    public void A_damaged_table_of_characters_is_refused(string table) =>
        AssertRefused(WithTable(Convert.FromHexString(table)));

    [Fact]
    public void Positions_outside_the_table_of_characters_change_nothing()
    {
        // The root leads to "a" (0x61), which has a leaf outside the table or a text outside the pool.
        static byte[] Table(uint letter, uint leaf)
        {
            var units = new uint[0x63];
            units[0x61] = letter;
            units[0x62] = leaf;
            return [.. BitConverter.GetBytes(units.Length * 4), .. units.SelectMany(BitConverter.GetBytes), (byte)'b', 0];
        }
        const uint HasLeaf = 1 << 8;
        Assert.Equal([0, 5, 2], Load(WithTable(Table(0, 0))).Encode("ab", 64));
        // 0x61 ^ 3 = 0x62: the letter a becomes "b".
        Assert.Equal([0, 4, 7, 7, 2], Load(WithTable(Table(0x61 | HasLeaf | (3 << 10), 0))).Encode("ab", 64));
        Assert.Equal([0, 5, 2], Load(WithTable(Table(0x61 | HasLeaf | (0x1FFFFF << 10), 0))).Encode("ab", 64));
        Assert.Equal([0, 5, 2], Load(WithTable(Table(0x61 | HasLeaf | (3 << 10), 0x7FFFFFFF))).Encode("ab", 64));
    }

    private static string WithTable(byte[] table) => UnigramJson.Replace(
        "{ \"type\": \"Replace\", \"pattern\": { \"Regex\": \" {2,}\" }, \"content\": \" \" }",
        $"{{ \"type\": \"Precompiled\", \"precompiled_charsmap\": \"{Convert.ToBase64String(table)}\" }}", StringComparison.Ordinal);

    /// <summary>An unpaired surrogate, control characters and a very long word must give an answer or a clean error, never a crash.</summary>
    [Fact]
    public void Odd_texts_are_encoded()
    {
        string[] texts = ["", " ", "\0", "\u200F\u202E", new string('a', 200_000), string.Concat(Enumerable.Repeat("😀", 5_000))];
        foreach (var json in new[] { SyntheticJson, SentencePieceJson, UnigramJson, WhitespaceSplitJson })
        {
            var tokenizer = Load(json);
            Assert.All(texts, text => Assert.InRange(tokenizer.Encode(text, 64).Length, 2, 64));
        }
        foreach (var kind in ReferenceTokenTests.AllKinds)
        {
            var tokenizer = EmbeddingTokenizer.Load(ReferenceTokenTests.TokenizerFile(kind));
            foreach (var text in texts)
            {
                Assert.InRange(tokenizer.Encode(text, 64).Length, 0, 64);
            }
            // ModernBERT brings text into the form NFC, which an unpaired surrogate does not have.
            if (kind != "modernbert") Assert.NotEmpty(tokenizer.Encode("\uD800", 64));
        }
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{ "model": { "type": "WordLevel" } }""")]
    [InlineData("""{ "model": { "vocab": { "a": 0 } } }""")]
    [InlineData("""{ "model": { "vocab": [ "a" ], "merges": [] } }""")]
    public void Unknown_tokenizers_are_refused(string json) => AssertRefused(json);

    /// <summary>The pieces of the ByteLevel pre-tokenizer of the reference (Hugging Face tokenizers 0.23.2), separated by |.</summary>
    [Theory]
    [InlineData("I'm we'll I'M ''s 's !'s", "I|'m| we|'ll| I|'|M| ''|s| '|s| !'|s")]
    [InlineData("a  b\n\n c\t", "a| | b|\n\n| c|\t")]
    [InlineData("  \nabc  ", "  |\n|abc|  ")]
    [InlineData("\n a", "\n| a")]
    [InlineData("a \u00a0b", "a| |\u00a0|b")]
    [InlineData("a\u200bb \u2028x", "a|\u200b|b| |\u2028|x")]
    [InlineData("𝐀𝐁c 𠀀好 😀!", "𝐀𝐁c| 𠀀好| 😀!")]
    [InlineData("²½٣x", "²½٣|x")]
    [InlineData("e\u0301x", "e|\u0301|x")]
    [InlineData("\u001c\u001d a\u0085b", "\u001c\u001d| a|\u0085|b")]
    [InlineData("\u180ea", "\u180e|a")]
    [InlineData("don't", "don|'t")]
    [InlineData("", "")]
    public void The_words_of_gpt2_are_those_of_the_reference(string text, string expected) =>
        Assert.Equal(expected, string.Join('|', ByteLevelWords.Split(text)));

    /// <summary>The words need no time limit: no text makes finding them slow.</summary>
    [Theory]
    [InlineData(" ")]
    [InlineData("\n")]
    [InlineData("'")]
    [InlineData(" '")]
    [InlineData("a")]
    [InlineData("\uD800")]
    [InlineData("a \n")]
    public void Words_of_a_very_long_text_are_found(string part)
    {
        var text = string.Concat(Enumerable.Repeat(part, 1_000_000));
        Assert.Equal(text.Length, ByteLevelWords.Split(text).Sum(word => word.Length));
    }

    /// <summary>A token that takes the white space after it looks at each run once, also when the run consists of such tokens.</summary>
    [Fact]
    public void Tokens_that_take_white_space_are_found_in_a_long_run()
    {
        var tokens = new AddedVocabulary([new AddedToken("\t", 1, TakesSpaceBefore: true, TakesSpaceAfter: true)]);
        Assert.Equal(1_000_000, tokens.Split(new string('\t', 1_000_000)).Count());
    }

    /// <summary>A pattern of the normalizer that never ends on an added token is noticed while the file is loaded.</summary>
    [Fact]
    public void A_slow_pattern_on_an_added_token_is_refused() => AssertRefused($$"""
        {
          "added_tokens": [ { "id": 1, "content": "{{new string('a', 60)}}!", "normalized": true } ],
          "normalizer": { "type": "Replace", "pattern": { "Regex": "^(a+)+$" }, "content": "" },
          "model": { "type": "BPE", "vocab": { "a": 0 }, "merges": [] }
        }
        """);

    [Fact]
    public void Unknown_steps_are_refused_instead_of_giving_other_ids() =>
        AssertRefused(SyntheticJson.Replace("\"BertPreTokenizer\"", "\"Metaspace\"", StringComparison.Ordinal));

    /// <summary>Real tokenizers against ids of the reference, when the files are given.</summary>
    [Theory]
    [InlineData("multilingual-e5-small")]
    [InlineData("embeddinggemma-300m")]
    [InlineData("qwen3-embedding-0.6b")]
    [InlineData("snowflake-arctic-embed-l-v2.0")]
    [InlineData("gte-multilingual-base")]
    [InlineData("gpt2")]
    [InlineData("roberta-base")]
    [InlineData("all-distilroberta-v1")]
    [InlineData("jina-embeddings-v2-base-code")]
    [InlineData("ModernBERT-base")]
    [InlineData("gte-modernbert-base")]
    public void Real_tokenizers_match_the_reference(string model)
    {
        var models = Environment.GetEnvironmentVariable("CONTEXTINDEX_TEST_MODELS_ROOT");
        var golden = Environment.GetEnvironmentVariable("CONTEXTINDEX_TEST_TOKENIZER_IDS");
        Assert.SkipWhen(models is null || golden is null,
            "Set CONTEXTINDEX_TEST_MODELS_ROOT (model folders) and CONTEXTINDEX_TEST_TOKENIZER_IDS (ids of the reference; tools/tokenizer-reference-data writes them).");
        var file = Path.Combine(models, model, "tokenizer.json");
        var ids = Path.Combine(golden, model + ".json");
        Assert.SkipUnless(File.Exists(file) && File.Exists(ids), $"{file} or {ids} is missing.");
        var tokenizer = EmbeddingTokenizer.Load(file);
        var cases = JsonSerializer.Deserialize<List<GoldenCase>>(
            File.ReadAllText(ids), JsonSerializerOptions.Web)!;
        Assert.NotEmpty(cases);
        Assert.All(cases, item => Assert.Equal(item.Ids, tokenizer.Encode(item.Text, item.MaxTokens ?? 512)));
    }

    private sealed record GoldenCase(string Text, int? MaxTokens, int[] Ids);
}
