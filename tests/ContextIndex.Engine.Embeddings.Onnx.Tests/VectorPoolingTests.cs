// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using ContextIndex.Engine.Testing;
using Microsoft.ML.OnnxRuntime;

namespace ContextIndex.Engine.Embeddings.Onnx.Tests;

/// <summary>The public pooling: the same results as inside the provider, with checked arguments.</summary>
public sealed class VectorPoolingTests
{
    // Two texts of padded length 3 with 2 dimensions; the second one has 2 real tokens.
    private static readonly float[] States = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 100, 100];

    private static readonly string Folder = Path.Combine(AppContext.BaseDirectory, "ReferenceData");

    [Theory]
    [InlineData(EmbeddingPooling.Cls, 0, 3, 1, 2)]
    [InlineData(EmbeddingPooling.Cls, 1, 2, 7, 8)]
    [InlineData(EmbeddingPooling.LastToken, 0, 3, 5, 6)]
    [InlineData(EmbeddingPooling.LastToken, 1, 2, 9, 10)]
    [InlineData(EmbeddingPooling.Mean, 0, 3, 3, 4)]
    [InlineData(EmbeddingPooling.Mean, 1, 2, 8, 9)]
    public void Pooling_reads_the_real_tokens_of_its_row(EmbeddingPooling pooling, int row, int tokens, float x, float y) =>
        Assert.Equal([x, y], VectorPooling.Pool(pooling, States, row, 3, tokens, 2));

    [Theory]
    [InlineData(EmbeddingPooling.Model, 0, 3, 3, 2, "pooling")]
    [InlineData((EmbeddingPooling)9, 0, 3, 3, 2, "pooling")]
    [InlineData(EmbeddingPooling.Mean, -1, 3, 3, 2, "row")]
    [InlineData(EmbeddingPooling.Mean, 2, 3, 3, 2, "row")]
    [InlineData(EmbeddingPooling.Mean, 0, 0, 1, 2, "paddedLength")]
    [InlineData(EmbeddingPooling.Mean, 0, 3, 0, 2, "tokens")]
    [InlineData(EmbeddingPooling.LastToken, 0, 3, 4, 2, "tokens")]
    [InlineData(EmbeddingPooling.Mean, 0, 3, 3, 0, "dimensions")]
    [InlineData(EmbeddingPooling.Mean, 0, 3, 3, -2, "dimensions")]
    // 12 values are no whole number of rows of 5 x 2.
    [InlineData(EmbeddingPooling.Mean, 0, 5, 3, 2, "states")]
    // Products that are 0 or small in 32 bits.
    [InlineData(EmbeddingPooling.Mean, 0, 65_536, 1, 65_536, "states")]
    [InlineData(EmbeddingPooling.Mean, 0, int.MaxValue, 1, int.MaxValue, "states")]
    [InlineData(EmbeddingPooling.Mean, 1 << 30, 2, 1, 2, "row")]
    public void Wrong_sizes_are_refused(EmbeddingPooling pooling, int row, int paddedLength, int tokens, int dimensions, string argument)
    {
        var exception = Assert.ThrowsAny<ArgumentException>(() => VectorPooling.Pool(pooling, States, row, paddedLength, tokens, dimensions));
        Assert.Equal(argument, exception.ParamName);
    }

    [Fact]
    public void An_output_without_a_row_is_refused() =>
        Assert.Throws<ArgumentOutOfRangeException>("row", () => VectorPooling.Pool(EmbeddingPooling.Mean, [], 0, 3, 3, 2));

    [Fact]
    public void Finishing_cuts_then_normalises_and_leaves_the_argument_unchanged()
    {
        float[] pooled = [3, 4, 12];
        var cut = VectorPooling.Finish(pooled, 2, EmbeddingNormalization.L2)!;
        Assert.Equal(0.6f, cut[0], 5);
        Assert.Equal(0.8f, cut[1], 5);
        Assert.Equal(3f / 13, VectorPooling.Finish(pooled, 3, EmbeddingNormalization.L2)![0], 5);
        var kept = VectorPooling.Finish(pooled, 3, EmbeddingNormalization.None)!;
        Assert.Equal(pooled, kept);
        kept[0] = 100;
        Assert.Equal([3f, 4f, 12f], pooled);
    }

    [Theory]
    [InlineData(0f, 0f)]
    [InlineData(1f, float.NaN)]
    [InlineData(1f, float.PositiveInfinity)]
    [InlineData(1e30f, 1e30f)]
    [InlineData(1e-30f, 1e-30f)]
    public void A_vector_without_a_usable_length_is_null(float x, float y)
    {
        Assert.Null(VectorPooling.Finish([x, y], 2, EmbeddingNormalization.L2));
        Assert.Null(VectorPooling.Finish([x, y], 2, EmbeddingNormalization.None));
    }

    [Fact]
    public void Finishing_checks_its_arguments()
    {
        Assert.Throws<ArgumentOutOfRangeException>("dimensions", () => VectorPooling.Finish([1, 2], 0, EmbeddingNormalization.L2));
        Assert.Throws<ArgumentOutOfRangeException>("dimensions", () => VectorPooling.Finish([1, 2], 3, EmbeddingNormalization.L2));
        Assert.Throws<ArgumentOutOfRangeException>("dimensions", () => VectorPooling.Finish([], 1, EmbeddingNormalization.L2));
        Assert.Throws<ArgumentOutOfRangeException>("normalization", () => VectorPooling.Finish([1, 2], 2, (EmbeddingNormalization)9));
    }

    [Fact]
    public void Similarity_compares_directions()
    {
        Assert.Equal(1, VectorPooling.CosineSimilarity([1, 2], [2, 4]), 12);
        Assert.Equal(0, VectorPooling.CosineSimilarity([1, 0], [0, 1]), 12);
        Assert.Equal(-1, VectorPooling.CosineSimilarity([1, 2], [-1, -2]), 12);
        Assert.Equal(0, VectorPooling.CosineSimilarity([0, 0], [1, 2]));
        Assert.True(double.IsNaN(VectorPooling.CosineSimilarity([1, float.NaN], [1, 2])));
        Assert.Throws<ArgumentException>("second", () => VectorPooling.CosineSimilarity([1, 2], [1, 2, 3]));
        Assert.Throws<ArgumentException>("second", () => VectorPooling.CosineSimilarity([1, 2], [1]));
        Assert.Throws<ArgumentException>("first", () => VectorPooling.CosineSimilarity([], []));
    }

    public static TheoryData<string, EmbeddingPooling> Runs
    {
        get
        {
            var runs = new TheoryData<string, EmbeddingPooling>();
            foreach (var kind in ReferenceVectorTests.Kinds)
            {
                foreach (var pooling in Enum.GetValues<EmbeddingPooling>())
                {
                    runs.Add(kind.Data, pooling);
                }
            }
            return runs;
        }
    }

    /// <summary>
    /// An application with a session of its own and the two building blocks gets the vectors of the provider, bit for bit: it can share an
    /// index with it.
    /// </summary>
    [Theory]
    [MemberData(nameof(Runs))]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task The_building_blocks_give_the_vectors_of_the_provider(string kind, EmbeddingPooling pooling)
    {
        const int MaxTokens = 32;
        string[] texts = ["the red house", "Straße Ωμέγα 订单 😀", "", string.Concat(Enumerable.Repeat("a long text ", 40))];
        var model = new OnnxEmbeddingModel
        {
            Id = "reference", Revision = "1", ModelDimensions = 8, Pooling = pooling, MaxInputTokens = MaxTokens, TokenizerFile = $"tokenizer-{kind}.json",
        };
        // The provider comes first: it switches the telemetry of ONNX Runtime off.
        await using var provider = new OnnxEmbeddingProvider(model, new ReferenceFolder());
        var expected = await provider.EmbedAsync(texts, EmbeddingPurpose.Passage, TestContext.Current.CancellationToken);

        var tokenizer = EmbeddingTokenizer.Load(Path.Combine(Folder, model.TokenizerFile));
        using var options = new SessionOptions { IntraOpNumThreads = 1, InterOpNumThreads = 1 };
        using var session = new InferenceSession(Path.Combine(Folder, model.ModelFile), options);
        foreach (var (text, result) in texts.Zip(expected))
        {
            Assert.Null(result.Error);
            var tokens = tokenizer.Encode(text, MaxTokens);
            Assert.Equal(tokens.Length, result.Tokens);
            using var ids = OrtValue.CreateTensorValueFromMemory(tokens.Select(token => (long)token).ToArray(), [1, tokens.Length]);
            using var mask = OrtValue.CreateTensorValueFromMemory(Enumerable.Repeat(1L, tokens.Length).ToArray(), [1, tokens.Length]);
            using var run = new RunOptions();
            using var outputs = session.Run(
                run, ["input_ids", "attention_mask"], [ids, mask], [pooling == EmbeddingPooling.Model ? "sentence_embedding" : "last_hidden_state"]);
            var states = outputs[0].GetTensorDataAsSpan<float>();
            var vector = VectorPooling.Finish(
                pooling == EmbeddingPooling.Model ? states : VectorPooling.Pool(pooling, states, 0, tokens.Length, tokens.Length, 8),
                8, EmbeddingNormalization.L2);
            Assert.Equal(result.Vector.ToArray(), vector);
        }
    }

    private sealed class ReferenceFolder : IEmbeddingModelSource
    {
        public ValueTask<string?> FindModelFolderAsync(string modelId, CancellationToken cancellationToken = default) => new(Folder);
    }
}
