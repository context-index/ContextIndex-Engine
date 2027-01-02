// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Text;

namespace ContextIndex.Engine.Embeddings.Onnx.Tests;

/// <summary>The stored form of a definition. An index depends on it: read again, it must name the same space for as long as the index exists.</summary>
public sealed class ModelDefinitionTests
{
    /// <summary>
    /// What this version writes. Applications have stored it: a change of the format needs a new number in <c>format</c>, and this text must stay
    /// readable.
    /// </summary>
    private const string Stored = """
        {
          "format": 1,
          "id": "own",
          "revision": "r1",
          "modelDimensions": 8,
          "pooling": "LastToken",
          "normalization": "None",
          "maxInputTokens": 64,
          "queryPrefix": "q\n",
          "passagePrefix": "p: ",
          "shorterDimensions": [
            4,
            2
          ],
          "cutDimensions": 4,
          "modelFile": "model_q4.onnx",
          "tokenizerFile": "tokenizer.json",
          "tokenizerIds": "Preview4",
          "weightFiles": [
            "model_q4.onnx_data"
          ],
          "spaceVariant": "q4",
          "precision": null,
          "distinguishTokenizerIdsInSpace": false
        }
        """;

    private static readonly OnnxEmbeddingModel Full = new()
    {
        Id = "own", Revision = "r1", ModelDimensions = 8, Pooling = EmbeddingPooling.LastToken, Normalization = EmbeddingNormalization.None,
        MaxInputTokens = 64, QueryPrefix = "q\n", PassagePrefix = "p: ", ShorterDimensions = [4, 2], CutDimensions = 4, ModelFile = "model_q4.onnx",
        TokenizerIds = EmbeddingTokenizerIds.Preview4, WeightFiles = ["model_q4.onnx_data"], SpaceVariant = "q4",
    };

    private static string Text => Stored.ReplaceLineEndings("\n");

    private static OnnxEmbeddingModel Parse(string json) => OnnxEmbeddingModel.Parse(Encoding.UTF8.GetBytes(json));

    [Fact]
    public void The_stored_form_does_not_change()
    {
        Assert.Equal(Text, Full.ToJson());
        var read = Parse(Text);
        Assert.Equal(Full.Space, read.Space);
        Assert.Equal(Full.ShorterDimensions, read.ShorterDimensions);
        Assert.Equal(Full.WeightFiles, read.WeightFiles);
        Assert.Equal(Full, read with { ShorterDimensions = Full.ShorterDimensions, WeightFiles = Full.WeightFiles });
    }

    /// <summary>
    /// Precision carries no information a space depends on, so a definition written before it existed is read without it, not refused: it
    /// is not one of the values "overlooked" that could give the vectors another space.
    /// </summary>
    [Fact]
    public void A_definition_without_a_precision_is_read_as_not_known()
    {
        var read = Parse(Text.Replace(",\n          \"precision\": null", "", StringComparison.Ordinal));
        Assert.Null(read.Precision);
        Assert.Equal(Full.Space, read.Space);

        var withPrecision = Parse(Text.Replace("\"precision\": null", "\"precision\": \"int8\"", StringComparison.Ordinal));
        Assert.Equal("int8", withPrecision.Precision);
    }

    /// <summary>
    /// Opting in to naming the token ids in the space changes nothing for a definition written before the option existed: it is read as not
    /// opted in, the same space as always.
    /// </summary>
    [Fact]
    public void A_definition_without_the_tokenizer_ids_opt_in_is_read_as_not_opted_in()
    {
        var read = Parse(Text.Replace(",\n          \"distinguishTokenizerIdsInSpace\": false", "", StringComparison.Ordinal));
        Assert.False(read.DistinguishTokenizerIdsInSpace);
        Assert.Equal(Full.Space, read.Space);
    }

    /// <summary>
    /// Opting in separates the space of <see cref="EmbeddingTokenizerIds.Reference"/> from <see cref="EmbeddingTokenizerIds.Preview4"/>; not
    /// opting in keeps them the same, whichever ids are chosen, so a stored index never changes space under an application that did not ask for it.
    /// </summary>
    [Fact]
    public void Opting_in_names_the_tokenizer_ids_in_the_space()
    {
        var reference = Full with { TokenizerIds = EmbeddingTokenizerIds.Reference, DistinguishTokenizerIdsInSpace = false };
        var preview4 = Full with { TokenizerIds = EmbeddingTokenizerIds.Preview4, DistinguishTokenizerIdsInSpace = false };
        Assert.Equal(reference.Space.Id, preview4.Space.Id);

        var referenceOptedIn = reference with { DistinguishTokenizerIdsInSpace = true };
        var preview4OptedIn = preview4 with { DistinguishTokenizerIdsInSpace = true };
        Assert.NotEqual(referenceOptedIn.Space.Id, preview4OptedIn.Space.Id);
        Assert.NotEqual(reference.Space.Id, referenceOptedIn.Space.Id);

        // Round-trips through the definition file.
        Assert.Equal(referenceOptedIn.Space.Id, Parse(referenceOptedIn.ToJson()).Space.Id);
        Assert.Equal(preview4OptedIn.Space.Id, Parse(preview4OptedIn.ToJson()).Space.Id);
    }

    [Fact]
    public void Every_model_of_the_engine_keeps_its_space()
    {
        foreach (var model in OnnxEmbeddingModels.All)
        {
            var read = Parse(model.ToJson());
            Assert.Equal(model.Space.Id, read.Space.Id);
            Assert.Equal(model, read with { ShorterDimensions = model.ShorterDimensions });
            Assert.Equal(model.ShorterDimensions, read.ShorterDimensions);
        }
        // Also without lists of its own: then the two are equal as they are.
        Assert.Equal(OnnxEmbeddingModels.All[0], Parse(OnnxEmbeddingModels.All[0].ToJson()));
    }

    [Fact]
    public void The_weight_files_are_no_part_of_the_space() =>
        Assert.Equal(Full.Space.Id, (Full with { WeightFiles = [] }).Space.Id);

    /// <summary>A value that is overlooked could give the vectors another space, so nothing is guessed.</summary>
    [Theory]
    [InlineData("\"format\": 1", "\"format\": 2")]
    [InlineData("\"format\": 1,", "")]
    [InlineData("\"format\": 1", "\"format\": 1, \"new\": 1")]
    [InlineData("\"format\": 1", "\"format\": 1, \"id\": \"other\"")]
    [InlineData("\"maxInputTokens\": 64,", "")]
    [InlineData("\"maxInputTokens\": 64", "\"maxinputtokens\": 64")]
    [InlineData("\"maxInputTokens\": 64", "\"maxInputTokens\": 7")]
    [InlineData("\"maxInputTokens\": 64", "\"maxInputTokens\": \"64\"")]
    [InlineData("\"modelDimensions\": 8", "\"modelDimensions\": -8")]
    [InlineData("\"modelDimensions\": 8", "\"modelDimensions\": 99999999999")]
    [InlineData("\"LastToken\"", "\"Max\"")]
    [InlineData("\"LastToken\"", "2")]
    [InlineData("\"LastToken\"", "\"2\"")]
    [InlineData("\"LastToken\"", "\"lasttoken\"")]
    [InlineData("\"LastToken\"", "\"Cls, LastToken\"")]
    [InlineData("\"None\"", "null")]
    [InlineData("\"p: \"", "null")]
    [InlineData("\"q\\n\"", "\"\\ud800\"")]
    [InlineData("\"own\"", "\"a|b\"")]
    [InlineData("\"cutDimensions\": 4", "\"cutDimensions\": 3")]
    [InlineData("\"tokenizer.json\"", "\"../tokenizer.json\"")]
    [InlineData("\"tokenizerIds\": \"Preview4\",", "")]
    [InlineData("\"Preview4\"", "\"Preview5\"")]
    [InlineData("\"model_q4.onnx_data\"", "\"../model_q4.onnx_data\"")]
    [InlineData("\"model_q4.onnx_data\"", "null")]
    [InlineData("\"spaceVariant\": \"q4\"", "\"spaceVariant\": \"q 4\"")]
    public void A_definition_that_is_not_understood_is_refused(string part, string replacement)
    {
        Assert.Contains(part, Text, StringComparison.Ordinal);
        AssertRefused(Text.Replace(part, replacement, StringComparison.Ordinal));
    }

    [Fact]
    public void Text_that_is_no_definition_is_refused()
    {
        foreach (var text in new[] { "", "null", "[]", "7", "{", Text[..^3], Text + "x", new string('[', 100_000), Text + new string(' ', 1_000_000) })
        {
            AssertRefused(text);
        }
        AssertRefused([0xFF, 0xFE, 0x00]);
    }

    [Fact]
    public void A_wrong_definition_is_not_written()
    {
        Assert.Throws<ArgumentException>((Full with { CutDimensions = 3 }).ToJson);
        Assert.Throws<ArgumentException>((Full with { WeightFiles = null! }).ToJson);
        Assert.ThrowsAny<ArgumentException>((Full with { MaxInputTokens = 1 }).ToJson);
        Assert.Throws<ArgumentException>((Full with { Pooling = (EmbeddingPooling)9 }).ToJson);
    }

    private static void AssertRefused(string json) => AssertRefused(Encoding.UTF8.GetBytes(json));

    private static void AssertRefused(byte[] json)
    {
        var exception = Assert.Throws<EmbeddingException>(() => OnnxEmbeddingModel.Parse(json));
        Assert.Equal(EngineMessageCodes.EmbeddingModelInvalid, exception.ErrorCode);
        Assert.Contains("(definition)", exception.Message, StringComparison.Ordinal);
    }
}
