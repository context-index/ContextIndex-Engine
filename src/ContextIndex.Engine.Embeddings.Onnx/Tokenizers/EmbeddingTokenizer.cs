// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Text.Json;

namespace ContextIndex.Engine.Embeddings.Onnx.Tokenizers;

/// <summary>Turns text into the token ids an embedding model expects, including the model's special tokens.</summary>
/// <remarks>Implementations are immutable after loading and safe to use from several threads.</remarks>
internal interface IEmbeddingTokenizer
{
    /// <summary>Id used to pad batched inputs (the attention mask hides it).</summary>
    int PadId { get; }

    /// <summary>
    /// Encodes <paramref name="text"/> with the special tokens of the model (for example &lt;s&gt; … &lt;/s&gt; or a trailing
    /// end-of-text token). Longer texts are truncated at the end so that the result, special tokens included, has at most
    /// <paramref name="maxTokens"/> ids; the special tokens are always kept.
    /// </summary>
    int[] Encode(string text, int maxTokens);
}

/// <summary>Loads the tokenizer of a model from a Hugging Face <c>tokenizer.json</c>.</summary>
internal static class EmbeddingTokenizer
{
    /// <summary>The tokenizer model types (<c>model.type</c> of <c>tokenizer.json</c>) with an implementation.</summary>
    public static readonly IReadOnlySet<string> SupportedModelTypes = new HashSet<string>(StringComparer.Ordinal) { "Unigram", "BPE", "WordPiece" };

    /// <summary>
    /// Selects the implementation from the tokenizer model type: <c>Unigram</c> (SentencePiece Unigram, XLM-RoBERTa family:
    /// multilingual-e5, bge-m3, snowflake-arctic-embed-l-v2.0), <c>BPE</c> (SentencePiece BPE with byte fallback such as
    /// Gemma, or byte-level BPE such as Qwen) or <c>WordPiece</c> (BERT family: bge, MiniLM, gte, MPNet).
    /// </summary>
    public static IEmbeddingTokenizer Load(string tokenizerJsonPath)
    {
        using var stream = File.OpenRead(tokenizerJsonPath);
        using var document = JsonDocument.Parse(stream, new JsonDocumentOptions { MaxDepth = 256 });
        var root = document.RootElement;
        var type = root.TryGetProperty("model", out var model) && model.TryGetProperty("type", out var t) ? t.GetString() : null;
        return type switch
        {
            "Unigram" => UnigramTokenizer.FromJson(root),
            "BPE" => BpeTokenizer.FromJson(root),
            "WordPiece" => WordPieceTokenizer.FromJson(root),
            _ => throw new InvalidDataException($"Unsupported tokenizer model type '{type ?? "(none)"}' in {Path.GetFileName(tokenizerJsonPath)}."),
        };
    }
}
