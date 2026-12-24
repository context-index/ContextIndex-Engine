// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Text.Json;
using System.Text.Json.Nodes;
using ContextIndex.Engine.Embeddings.Onnx.Tokenizers;
using ContextIndex.Engine.Testing;

namespace ContextIndex.Engine.Embeddings.Onnx.Tests;

/// <summary>
/// Unigram tokenizers that split at white space first (gte-multilingual, jina-embeddings-v3, multilingual-e5-large …) against ids of the
/// reference implementation, over a real table of characters. <c>ReferenceData/README.md</c> says how the ids were made.
/// </summary>
public sealed class WhitespaceSplitTests : IDisposable
{
    private static readonly string Reference = Path.Combine(AppContext.BaseDirectory, "ReferenceData");

    private static readonly string[] Names = ["always", "always-folded", "old-file", "first", "never", "without-split"];

    private readonly string _folder = Directory.CreateTempSubdirectory("ci-engine-whitespace-").FullName;

    public static TheoryData<string> Groups => [.. Names];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Golden(string Tokenizers, IReadOnlyList<Group> Groups);

    private sealed record Group(string Name, bool FoldsSpaces, JsonElement PreTokenizer, IReadOnlyList<Case> Cases);

    private sealed record Case(string Text, int MaxTokens, int[] Ids);

    private sealed class Source(string folder) : IEmbeddingModelSource
    {
        public ValueTask<string?> FindModelFolderAsync(string modelId, CancellationToken cancellationToken = default) => new(folder);
    }

    private static readonly Golden Data = JsonSerializer.Deserialize<Golden>(
        File.ReadAllText(Path.Combine(Reference, "whitespace-split.json")), JsonSerializerOptions.Web)!;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    /// <summary>Writes tokenizer-unigram.json with the steps of the group and returns its path.</summary>
    private string Write(Group group)
    {
        var root = JsonNode.Parse(File.ReadAllText(Path.Combine(Reference, "tokenizer-unigram.json")))!;
        root["pre_tokenizer"] = JsonNode.Parse(group.PreTokenizer.GetRawText());
        if (!group.FoldsSpaces)
        {
            root["normalizer"] = root["normalizer"]!["normalizers"]![0]!.DeepClone();
        }
        var path = Path.Combine(_folder, "tokenizer.json");
        File.WriteAllText(path, root.ToJsonString());
        return path;
    }

    [Theory]
    [MemberData(nameof(Groups))]
    public void Tokens_are_those_of_the_reference(string name)
    {
        Assert.Equal(Names, Data.Groups.Select(group => group.Name));
        var group = Data.Groups.Single(group => group.Name == name);
        Assert.True(group.Cases.Count > 100);
        var tokenizer = Assert.IsType<UnigramTokenizer>(EmbeddingTokenizer.Load(Write(group)));
        Assert.True(tokenizer.SplitsAtWhitespace);
        Assert.Multiple([.. group.Cases.Select(item => (Action)(() =>
        {
            var ids = tokenizer.Encode(item.Text, item.MaxTokens);
            Assert.True(item.Ids.SequenceEqual(ids),
                $"{JsonSerializer.Serialize(item.Text)}, {item.MaxTokens}: expected {string.Join(' ', item.Ids)}, was {string.Join(' ', ids)}.");
        }))]);
    }

    /// <summary>The definition decides for the provider, and the space stays the same: stored vectors keep their id.</summary>
    [Fact]
    [RequiresNative(NativeRuntimeTests.Package)]
    public async Task The_definition_of_the_model_chooses_the_ids()
    {
        Write(Data.Groups[0]);
        File.Copy(Path.Combine(Reference, "model.onnx"), Path.Combine(_folder, "model.onnx"));
        var model = new OnnxEmbeddingModel { Id = "reference", Revision = "1", ModelDimensions = 8, Pooling = EmbeddingPooling.Mean, MaxInputTokens = 32 };
        var preview4 = model with { TokenizerIds = EmbeddingTokenizerIds.Preview4 };
        Assert.Equal(model.Space.Id, preview4.Space.Id);

        string[] texts = ["the order", "the  order "];
        await using var current = new OnnxEmbeddingProvider(model, new Source(_folder));
        await using var before = new OnnxEmbeddingProvider(preview4, new Source(_folder));
        Assert.Equal([4, 4], (await current.EmbedAsync(texts, EmbeddingPurpose.Passage, Ct)).Select(result => result.Tokens));
        Assert.Equal([4, 6], (await before.EmbedAsync(texts, EmbeddingPurpose.Passage, Ct)).Select(result => result.Tokens));
    }
}
