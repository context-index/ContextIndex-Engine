// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Collections.Frozen;
using System.Text.Json;
using ContextIndex.Engine.Embeddings.Onnx.Tokenizers;

namespace ContextIndex.Engine.Embeddings.Onnx;

/// <summary>Turns text into the token ids an embedding model expects, including the model's special tokens.</summary>
/// <remarks>
/// The tokenizers of <see cref="EmbeddingTokenizer.Load(string)"/> do not change after loading and are safe to use from several threads; an
/// implementation of an application should be, too. A member added to this interface later has a default body.
/// </remarks>
public interface IEmbeddingTokenizer
{
    /// <summary>Id used to pad batched inputs (the attention mask hides it).</summary>
    int PadId { get; }

    /// <summary>
    /// Encodes <paramref name="text"/> with the special tokens of the model (for example &lt;s&gt; … &lt;/s&gt; or a trailing
    /// end-of-text token). Longer texts are cut at the end so that the result, special tokens included, has at most
    /// <paramref name="maxTokens"/> ids; the special tokens are always kept. The length of the result is the number of tokens.
    /// </summary>
    /// <param name="text">The text, with the prefix of the model when it has one.</param>
    /// <param name="maxTokens">
    /// The largest number of ids. It must have room for the special tokens of the model; with less, the result is not usable.
    /// </param>
    /// <exception cref="InvalidDataException">The text has a character the model has no token for, or a pattern of the tokenizer takes too long on it.</exception>
    /// <exception cref="ArgumentException">The text is not valid Unicode, or an argument is wrong.</exception>
    int[] Encode(string text, int maxTokens);
}

/// <summary>Which token ids a tokenizer gives where a correction has changed them.</summary>
/// <remarks>
/// It makes a difference only for some files. None of the built-in <see cref="OnnxEmbeddingModels"/> is one of them.
/// <list type="bullet">
/// <item><description>Unigram files whose <c>pre_tokenizer</c> is <c>WhitespaceSplit</c> followed by <c>Metaspace</c>, for example
/// gte-multilingual-base, jina-embeddings-v3 or the original multilingual-e5-base and -large, and there only for texts with more than single
/// spaces between words.</description></item>
/// <item><description>BPE files with a <c>ByteLevel</c> step that does not name <c>use_regex</c>, with <c>add_prefix_space</c> after another
/// step, or with an added token that has <c>lstrip</c>, <c>rstrip</c>, <c>single_word</c> or <c>normalized</c>.</description></item>
/// </list>
/// </remarks>
public enum EmbeddingTokenizerIds
{
    /// <summary>The ids of the reference implementation (Hugging Face <c>tokenizers</c>), the ones the model was trained with.</summary>
    Reference = 0,

    /// <summary>
    /// The ids up to 0.1.0-preview.4, for vectors that are stored and shall not be computed again. They differ from those the model was trained
    /// with. A file that 0.1.0-preview.4 refused, such as one with <c>use_regex</c>, has no such vectors and gives the ids of
    /// <see cref="Reference"/>, so an application can use this value for all its models.
    /// </summary>
    Preview4 = 1,
}

/// <summary>Loads the tokenizer of a model from a Hugging Face <c>tokenizer.json</c>.</summary>
/// <remarks>
/// It needs no native library and loads no model. The ids are those the vectors of an index were made from: a correction that changes them for
/// a valid file is announced in the changelog under "Index rebuild required".
/// </remarks>
public static class EmbeddingTokenizer
{
    /// <summary>The tokenizer model types (<c>model.type</c> of <c>tokenizer.json</c>) with an implementation.</summary>
    public static IReadOnlySet<string> SupportedModelTypes { get; } = FrozenSet.Create(StringComparer.Ordinal, "Unigram", "BPE", "WordPiece");

    /// <summary>
    /// Selects the implementation from the tokenizer model type: <c>Unigram</c> (SentencePiece Unigram, XLM-RoBERTa family:
    /// multilingual-e5, bge-m3, snowflake-arctic-embed-l-v2.0), <c>BPE</c> (SentencePiece BPE with byte fallback such as
    /// Gemma, or byte-level BPE such as Qwen, GPT-2, RoBERTa and ModernBERT) or <c>WordPiece</c> (BERT family: bge, MiniLM, gte, MPNet).
    /// </summary>
    /// <param name="tokenizerJsonPath">The file. It is read completely and closed.</param>
    /// <exception cref="EmbeddingException">
    /// <see cref="EngineMessageCodes.EmbeddingModelInvalid"/> with the reason <c>tokenizer</c>: the file is missing, damaged or of a kind that is
    /// not supported. The inner exception says which.
    /// </exception>
    public static IEmbeddingTokenizer Load(string tokenizerJsonPath) => Load(tokenizerJsonPath, EmbeddingTokenizerIds.Reference);

    /// <summary>The same with the choice of the ids, for an index whose vectors were made before a correction.</summary>
    /// <param name="tokenizerJsonPath">The file. It is read completely and closed.</param>
    /// <param name="ids">Which ids the tokenizer gives, for example <see cref="OnnxEmbeddingModel.TokenizerIds"/>.</param>
    /// <exception cref="EmbeddingException">As for <see cref="Load(string)"/>.</exception>
    public static IEmbeddingTokenizer Load(string tokenizerJsonPath, EmbeddingTokenizerIds ids)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tokenizerJsonPath);
        if (!Enum.IsDefined(ids)) throw new ArgumentOutOfRangeException(nameof(ids));
        try
        {
            using var stream = File.OpenRead(tokenizerJsonPath);
            using var document = JsonDocument.Parse(stream, new JsonDocumentOptions { MaxDepth = 256 });
            return FromJson(document.RootElement, ids);
        }
        catch (Exception exception) when (IsInvalidFile(exception))
        {
            throw InvalidFile(exception);
        }
    }

    /// <summary>
    /// Whether the two choices of <see cref="EmbeddingTokenizerIds"/> can give other ids for a tokenizer file: only then are the vectors of a model
    /// with that file different from those the old splitting made, and only then does an application that stored vectors have to embed again, or
    /// keep <see cref="EmbeddingTokenizerIds.Preview4"/>. A file for which it is false gives the same ids with both.
    /// </summary>
    /// <remarks>
    /// The answer is about the file, not about a text: true means that some texts get other ids (see the table of the kinds in
    /// <see cref="EmbeddingTokenizerIds"/>), and for most of them nearly every text does. It reads the structure of the file only; no vocabulary is
    /// loaded. A file that the old version refused, and a <c>WordPiece</c> file, give false: nothing was stored with other ids.
    /// </remarks>
    /// <param name="tokenizerJsonPath">The file. It is read completely and closed.</param>
    /// <returns>True when <see cref="EmbeddingTokenizerIds.Reference"/> and <see cref="EmbeddingTokenizerIds.Preview4"/> can differ for the file.</returns>
    /// <exception cref="EmbeddingException">As for <see cref="Load(string)"/>: a missing, damaged or unsupported file.</exception>
    public static bool IdsDifferFromPreview4(string tokenizerJsonPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tokenizerJsonPath);
        try
        {
            using var stream = File.OpenRead(tokenizerJsonPath);
            using var document = JsonDocument.Parse(stream, new JsonDocumentOptions { MaxDepth = 256 });
            var root = document.RootElement;
            var type = ModelType(root);
            return type switch
            {
                "Unigram" => UnigramTokenizer.DiffersFromPreview4(root),
                "BPE" => BpeTokenizer.DiffersFromPreview4(root),
                "WordPiece" => false,
                _ => throw new InvalidDataException($"Unsupported tokenizer model type '{type ?? "(none)"}'."),
            };
        }
        catch (Exception exception) when (IsInvalidFile(exception))
        {
            throw InvalidFile(exception);
        }
    }

    /// <summary>The tokenizer of a parsed file. What it throws for a file it cannot use is <see cref="IsInvalidFile"/>.</summary>
    internal static IEmbeddingTokenizer FromJson(JsonElement root, EmbeddingTokenizerIds ids = EmbeddingTokenizerIds.Reference)
    {
        var type = ModelType(root);
        return type switch
        {
            "Unigram" => UnigramTokenizer.FromJson(root, ids),
            "BPE" => BpeTokenizer.FromJson(root, ids),
            "WordPiece" => WordPieceTokenizer.FromJson(root),
            _ => throw new InvalidDataException($"Unsupported tokenizer model type '{type ?? "(none)"}'."),
        };
    }

    /// <summary>
    /// The model type of a parsed file. Old files, such as those of GPT-2 and RoBERTa, do not name it; as in the reference, a vocabulary with
    /// merges is then BPE.
    /// </summary>
    internal static string? ModelType(JsonElement root)
    {
        if (!root.TryGetProperty("model", out var model)) return null;
        if (model.TryGetProperty("type", out var type) && type.ValueKind != JsonValueKind.Null) return type.GetString();
        return model.TryGetProperty("vocab", out var vocab) && vocab.ValueKind == JsonValueKind.Object
            && model.TryGetProperty("merges", out var merges) && merges.ValueKind == JsonValueKind.Array ? "BPE" : null;
    }

    /// <summary>What reading a missing or damaged file, or encoding with it, ends in.</summary>
    internal static bool IsInvalidFile(Exception exception) => exception is InvalidDataException or JsonException or KeyNotFoundException
        or InvalidOperationException or FormatException or ArgumentException or IndexOutOfRangeException or IOException or UnauthorizedAccessException;

    internal static EmbeddingException InvalidFile(Exception exception) =>
        new(EngineMessage.Create(EngineMessageCodes.EmbeddingModelInvalid, ("Reason", "tokenizer")), exception);
}
