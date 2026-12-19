// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace ContextIndex.Engine.Embeddings.Onnx;

/// <summary>How an ONNX embedding model is used: its files, vectors and prefixes.</summary>
public sealed record OnnxEmbeddingModel
{
    /// <summary>The id the <see cref="IEmbeddingModelSource"/> knows the model by.</summary>
    public required string Id { get; init; }

    /// <summary>The exact version of the files; part of the <see cref="VectorSpace"/>.</summary>
    public required string Revision { get; init; }

    /// <summary>The length of the vectors the model returns.</summary>
    public required int ModelDimensions { get; init; }

    /// <summary>How token states become a vector.</summary>
    public required EmbeddingPooling Pooling { get; init; }

    /// <summary>What happens to the pooled vector.</summary>
    public EmbeddingNormalization Normalization { get; init; } = EmbeddingNormalization.L2;

    /// <summary>Longer texts are cut to this many tokens, special tokens included. Time and memory grow with its square.</summary>
    public int MaxInputTokens { get; init; } = 512;

    /// <summary>The text put before a query.</summary>
    public string QueryPrefix { get; init; } = "";

    /// <summary>The text put before a passage.</summary>
    public string PassagePrefix { get; init; } = "";

    /// <summary>Shorter vector lengths the model was trained for.</summary>
    public IReadOnlyList<int> ShorterDimensions { get; init; } = [];

    /// <summary>The length vectors are cut to, one of <see cref="ShorterDimensions"/>; null keeps all.</summary>
    public int? CutDimensions { get; init; }

    /// <summary>The name of the model file in the folder of the model.</summary>
    public string ModelFile { get; init; } = "model.onnx";

    /// <summary>The name of the tokenizer file (Hugging Face <c>tokenizer.json</c>) in the folder of the model.</summary>
    public string TokenizerFile { get; init; } = "tokenizer.json";

    /// <summary>The space of the vectors. The passage prefix and the token limit are part of it, because they change the vectors.</summary>
    public VectorSpace Space => new(
        Id, Revision, CutDimensions ?? ModelDimensions, Pooling, Normalization,
        string.Create(CultureInfo.InvariantCulture,
            $"t{MaxInputTokens}-{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(PassagePrefix)))[..8]}"));

    internal void Validate()
    {
        _ = Space;
        ArgumentOutOfRangeException.ThrowIfLessThan(MaxInputTokens, 8);
        if (CutDimensions is { } cut && !ShorterDimensions.Contains(cut))
        {
            throw new ArgumentException("The model was not trained for the chosen vector length.");
        }
        foreach (var file in new[] { ModelFile, TokenizerFile })
        {
            if (string.IsNullOrWhiteSpace(file) || file is "." or ".." || file.AsSpan().IndexOfAny("/\\:") >= 0)
            {
                throw new ArgumentException("A model file must be a plain file name.");
            }
        }
    }
}

/// <summary>The embedding models of ContextIndex. The ids are those of its model catalog.</summary>
public static class OnnxEmbeddingModels
{
    private const string GemmaRevision = "5090578d9565bb06545b4552f76e6bc2c93e4a66";
    private const string E5Revision = "761b726dd34fb83930e26aab4e9ac3899aa1fa78";

    /// <summary>All models, the small default model first.</summary>
    public static IReadOnlyList<OnnxEmbeddingModel> All { get; } =
    [
        E5("multilingual-e5-small"),
        E5("multilingual-e5-small-fp16"),
        Gemma("embeddinggemma-300m"),
        Gemma("embeddinggemma-300m-fp32"),
        new()
        {
            Id = "qwen3-embedding-0.6b",
            Revision = "c25a394dd583836952667c12f008335071b3f43d",
            ModelDimensions = 1024,
            MaxInputTokens = 1024,
            Pooling = EmbeddingPooling.LastToken,
            QueryPrefix = "Instruct: Given a search query, retrieve relevant passages that answer the query\nQuery:",
            ShorterDimensions = [768, 512, 256, 128],
        },
        new()
        {
            Id = "bge-m3",
            Revision = "5617a9f61b028005a4858fdac845db406aefb181",
            ModelDimensions = 1024,
            MaxInputTokens = 1024,
            Pooling = EmbeddingPooling.Cls,
        },
        new()
        {
            Id = "snowflake-arctic-embed-l-v2.0",
            Revision = "ac6544c8a46e00af67e330e85a9028c66b8cfd9a",
            ModelDimensions = 1024,
            MaxInputTokens = 1024,
            Pooling = EmbeddingPooling.Cls,
            QueryPrefix = "query: ",
            ShorterDimensions = [256],
        },
    ];

    /// <summary>The model with this id, or null.</summary>
    public static OnnxEmbeddingModel? Find(string id) => All.FirstOrDefault(model => model.Id == id);

    private static OnnxEmbeddingModel E5(string id) => new()
    {
        Id = id,
        Revision = E5Revision,
        ModelDimensions = 384,
        Pooling = EmbeddingPooling.Mean,
        QueryPrefix = "query: ",
        PassagePrefix = "passage: ",
    };

    private static OnnxEmbeddingModel Gemma(string id) => new()
    {
        Id = id,
        Revision = GemmaRevision,
        ModelDimensions = 768,
        MaxInputTokens = 1024,
        Pooling = EmbeddingPooling.Model,
        QueryPrefix = "task: search result | query: ",
        PassagePrefix = "title: none | text: ",
        ShorterDimensions = [512, 256, 128],
    };
}

/// <summary>Models in one folder each below a root folder: <c>&lt;root&gt;/&lt;model id&gt;/</c>.</summary>
public sealed class FolderModelSource : IEmbeddingModelSource
{
    private readonly string _root;

    /// <summary>Creates a source over a root folder, which need not exist yet.</summary>
    public FolderModelSource(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        _root = Path.GetFullPath(root);
    }

    /// <inheritdoc/>
    public ValueTask<string?> FindModelFolderAsync(string modelId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modelId);
        cancellationToken.ThrowIfCancellationRequested();
        // Only plain names: an id can never lead out of the root folder.
        if (!modelId.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_') || modelId.StartsWith('.') || modelId.EndsWith('.'))
        {
            return ValueTask.FromResult<string?>(null);
        }
        var folder = Path.Combine(_root, modelId);
        return ValueTask.FromResult(Directory.Exists(folder) ? folder : null);
    }
}
