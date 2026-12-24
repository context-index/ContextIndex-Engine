// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Text.Json;
using ContextIndex.Engine.Embeddings.Onnx.Tokenizers;
using ContextIndex.Engine.Testing;
using Microsoft.ML.OnnxRuntime;

namespace ContextIndex.Engine.Embeddings.Onnx.Tests;

/// <summary>
/// The same text gives the same tokens and the same vector as in the code the tokenizers and the pooling were imported from. The expected
/// values in <c>ReferenceData</c> were written by that code, not by the engine; its README says how. A failure here means that vectors an
/// application has stored no longer fit: correct the code, not the files.
/// </summary>
public sealed class ReferenceVectorTests
{
    private const float Tolerance = 1e-6f;

    private static readonly string Folder = Path.Combine(AppContext.BaseDirectory, "ReferenceData");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    internal static readonly string[] AllKinds = ["wordpiece", "bytelevel-bpe", "sentencepiece-bpe", "unigram"];

    public static TheoryData<string> Kinds => [.. AllKinds];

    public static TheoryData<string, EmbeddingPooling, bool> Runs
    {
        get
        {
            var runs = new TheoryData<string, EmbeddingPooling, bool>();
            foreach (var kind in AllKinds)
            {
                foreach (var pooling in Enum.GetValues<EmbeddingPooling>())
                {
                    runs.Add(kind, pooling, false);
                    runs.Add(kind, pooling, true);
                }
            }
            return runs;
        }
    }

    private sealed record Reference(int PadId, IReadOnlyList<Case> Cases);

    private sealed record Case(string Name, int MaxTokens, string Text, int[] Ids, IReadOnlyDictionary<string, float[]> Vectors);

    private static Reference Read(string kind) => JsonSerializer.Deserialize<Reference>(
        File.ReadAllText(Path.Combine(Folder, $"expected-{kind}.json")), JsonSerializerOptions.Web)!;

    private sealed class ReferenceFolder : IEmbeddingModelSource
    {
        public ValueTask<string?> FindModelFolderAsync(string modelId, CancellationToken cancellationToken = default) => new(Folder);
    }

    /// <summary>The processor, but with padded batches like a GPU.</summary>
    private sealed class BatchDevice : IExecutionProviderModule
    {
        public string DeviceId => "batch:0";

        public bool UsesBatches => true;

        public void Configure(SessionOptions options)
        {
        }
    }

    /// <summary>The processor as a device that knows its input sizes in advance, like an NPU.</summary>
    private sealed class ShapedDevice(bool batches, params EmbeddingInputShape[] shapes) : IExecutionProviderModule
    {
        public string DeviceId => "shaped:0";

        public bool UsesBatches => batches;

        public IReadOnlyList<EmbeddingInputShape> Shapes => shapes;

        public void Configure(SessionOptions options)
        {
        }
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public void Tokens_are_those_of_the_imported_code(string kind)
    {
        var reference = Read(kind);
        var tokenizer = EmbeddingTokenizer.Load(Path.Combine(Folder, $"tokenizer-{kind}.json"));
        Assert.Equal(reference.PadId, tokenizer.PadId);
        Assert.Equal(18, reference.Cases.Count);
        Assert.Multiple([.. reference.Cases.Select(item => (Action)(() =>
            Assert.True(item.Ids.SequenceEqual(tokenizer.Encode(item.Text, item.MaxTokens)), $"Other tokens for the text \"{item.Name}\".")))]);
    }

    /// <summary>The whole path of the provider, one text per inference and in padded batches.</summary>
    [Theory]
    [MemberData(nameof(Runs))]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task Vectors_are_those_of_the_imported_code(string kind, EmbeddingPooling pooling, bool batches)
    {
        foreach (var group in Read(kind).Cases.GroupBy(item => item.MaxTokens))
        {
            var model = new OnnxEmbeddingModel
            {
                Id = "reference", Revision = "1", ModelDimensions = 8, Pooling = pooling, MaxInputTokens = group.Key, TokenizerFile = $"tokenizer-{kind}.json",
            };
            await using var provider = new OnnxEmbeddingProvider(
                model, new ReferenceFolder(), batches ? new OnnxEmbeddingOptions { Devices = [new BatchDevice()] } : null);
            var cases = group.ToList();
            var results = await provider.EmbedAsync([.. cases.Select(item => item.Text)], EmbeddingPurpose.Passage, Ct);
            Assert.True(Assert.Single(provider.Devices).BatchIndependent);
            foreach (var (item, result) in cases.Zip(results))
            {
                Assert.Null(result.Error);
                Assert.Equal(item.Ids.Length, result.Tokens);
                var expected = item.Vectors[pooling.ToString()];
                Assert.Equal(expected.Length, result.Vector.Length);
                for (var i = 0; i < expected.Length; i++)
                {
                    Assert.True(Math.Abs(expected[i] - result.Vector.Span[i]) <= Tolerance,
                        $"\"{item.Name}\", value {i}: expected {expected[i]:R}, was {result.Vector.Span[i]:R}.");
                }
            }
        }
    }

    /// <summary>Fixed input sizes change neither the vectors of the imported code nor those of the run without them.</summary>
    [Theory]
    [MemberData(nameof(Runs))]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task Vectors_in_fixed_shapes_are_those_of_the_imported_code(string kind, EmbeddingPooling pooling, bool batches)
    {
        foreach (var group in Read(kind).Cases.GroupBy(item => item.MaxTokens))
        {
            var model = new OnnxEmbeddingModel
            {
                Id = "reference", Revision = "1", ModelDimensions = 8, Pooling = pooling, MaxInputTokens = group.Key, TokenizerFile = $"tokenizer-{kind}.json",
            };
            // Three shapes for the texts of 1 to 89 tokens, and one that is exactly as long as the limit of the cut texts.
            EmbeddingInputShape[] shapes = group.Key == 12 ? [new(2, 12)] : [new(4, 16), new(3, 48), new(2, 128)];
            var cases = group.ToList();
            string[] texts = [.. cases.Select(item => item.Text)];
            await using var free = new OnnxEmbeddingProvider(model, new ReferenceFolder());
            await using var shaped = new OnnxEmbeddingProvider(
                model, new ReferenceFolder(), new OnnxEmbeddingOptions { Devices = [new ShapedDevice(batches, shapes)] });
            var expected = await free.EmbedAsync(texts, EmbeddingPurpose.Passage, Ct);
            var actual = await shaped.EmbedAsync(texts, EmbeddingPurpose.Passage, Ct);

            Assert.True(Assert.Single(shaped.Devices).BatchIndependent);
            for (var i = 0; i < cases.Count; i++)
            {
                Assert.Null(actual[i].Error);
                Assert.Equal("shaped:0", actual[i].DeviceId);
                Assert.Equal(expected[i].Tokens, actual[i].Tokens);
                AssertClose(cases[i].Name, cases[i].Vectors[pooling.ToString()], actual[i].Vector.Span);
                AssertClose(cases[i].Name, expected[i].Vector.Span, actual[i].Vector.Span);
            }
        }
    }

    private static void AssertClose(string name, ReadOnlySpan<float> expected, ReadOnlySpan<float> actual)
    {
        Assert.Equal(expected.Length, actual.Length);
        for (var i = 0; i < expected.Length; i++)
        {
            Assert.True(Math.Abs(expected[i] - actual[i]) <= Tolerance, $"\"{name}\", value {i}: expected {expected[i]:R}, was {actual[i]:R}.");
        }
    }
}
