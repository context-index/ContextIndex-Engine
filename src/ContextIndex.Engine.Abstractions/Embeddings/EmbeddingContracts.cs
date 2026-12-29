// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace ContextIndex.Engine.Embeddings;

/// <summary>What a text is embedded for. Many models expect another prefix for each.</summary>
public enum EmbeddingPurpose
{
    /// <summary>A search query.</summary>
    Query,

    /// <summary>A passage of the index.</summary>
    Passage,
}

/// <summary>How the token states of a model become one vector.</summary>
public enum EmbeddingPooling
{
    /// <summary>The average of all token states.</summary>
    Mean,

    /// <summary>The state of the first token.</summary>
    Cls,

    /// <summary>The state of the last token.</summary>
    LastToken,

    /// <summary>The model returns the finished vector itself.</summary>
    Model,
}

/// <summary>What happens to a pooled vector.</summary>
public enum EmbeddingNormalization
{
    /// <summary>The vector is kept as it is.</summary>
    None,

    /// <summary>The vector is scaled to length 1.</summary>
    L2,
}

/// <summary>
/// The identity of the vectors of a model. Only vectors with the same <see cref="Id"/> may be compared; the store keeps passage vectors
/// under it, so vectors of different spaces never meet in one ranking.
/// </summary>
public sealed record VectorSpace
{
    /// <summary>Creates the identity. Names must not be empty or contain <c>|</c> or control characters.</summary>
    /// <param name="modelId">The model.</param>
    /// <param name="revision">The exact version of the model files.</param>
    /// <param name="dimensions">The length of the vectors.</param>
    /// <param name="pooling">How token states become a vector.</param>
    /// <param name="normalization">What happens to the pooled vector.</param>
    /// <param name="inputFormat">What else changes the vector of a text, for example the passage prefix and the token limit.</param>
    /// <param name="textFormat">The version of the composed passage text; null: <see cref="EmbeddingText.Format"/>.</param>
    public VectorSpace(
        string modelId,
        string revision,
        int dimensions,
        EmbeddingPooling pooling,
        EmbeddingNormalization normalization,
        string inputFormat = "default",
        string? textFormat = null)
    {
        ModelId = Name(modelId, nameof(modelId));
        Revision = Name(revision, nameof(revision));
        InputFormat = Name(inputFormat, nameof(inputFormat));
        TextFormat = Name(textFormat ?? EmbeddingText.Format, nameof(textFormat));
        ArgumentOutOfRangeException.ThrowIfLessThan(dimensions, 1);
        Dimensions = dimensions;
        Pooling = pooling;
        Normalization = normalization;
        Id = string.Create(CultureInfo.InvariantCulture,
            $"{ModelId}|{Revision}|{dimensions}|{pooling}|{normalization}|{InputFormat}|{TextFormat}");
    }

    /// <summary>Reads the text form <see cref="Id"/> back, for example one that a store or a signed edition names.</summary>
    /// <param name="id">The text form.</param>
    /// <param name="space">The space with exactly this <see cref="Id"/>, or null.</param>
    /// <returns>False when the text is not the <see cref="Id"/> of a space.</returns>
    public static bool TryParse(string? id, [NotNullWhen(true)] out VectorSpace? space)
    {
        space = null;
        if (id?.Split('|') is not [var model, var revision, var length, var pooling, var normalization, var input, var text]
            || !int.TryParse(length, NumberStyles.None, CultureInfo.InvariantCulture, out var dimensions) || dimensions < 1
            || !Enum.TryParse<EmbeddingPooling>(pooling, out var pooled) || !Enum.IsDefined(pooled)
            || !Enum.TryParse<EmbeddingNormalization>(normalization, out var normalized) || !Enum.IsDefined(normalized)
            || new[] { model, revision, input, text }.Any(name => string.IsNullOrWhiteSpace(name) || name.Any(char.IsControl)))
        {
            return false;
        }
        var parsed = new VectorSpace(model, revision, dimensions, pooled, normalized, input, text);
        // Only the one spelling: "0384" or a number for a name is no id.
        space = parsed.Id == id ? parsed : null;
        return space is not null;
    }

    /// <summary>The model.</summary>
    public string ModelId { get; }

    /// <summary>The exact version of the model files.</summary>
    public string Revision { get; }

    /// <summary>The length of the vectors.</summary>
    public int Dimensions { get; }

    /// <summary>How token states become a vector.</summary>
    public EmbeddingPooling Pooling { get; }

    /// <summary>What happens to the pooled vector.</summary>
    public EmbeddingNormalization Normalization { get; }

    /// <summary>What else changes the vector of a text.</summary>
    public string InputFormat { get; }

    /// <summary>The version of the text that is embedded for a passage (<see cref="EmbeddingText"/>).</summary>
    public string TextFormat { get; }

    /// <summary>The stable text form. It is the model name of the store's vector members and of <see cref="VectorQuery"/>.</summary>
    public string Id { get; }

    /// <summary>The text form.</summary>
    public override string ToString() => Id;

    private static string Name(string value, string parameter)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value, parameter);
        return value.Contains('|') || value.Any(char.IsControl)
            ? throw new ArgumentException("The name contains '|' or a control character.", parameter)
            : value;
    }
}

/// <summary>The vector of one text, or why it has none.</summary>
public sealed record EmbeddingResult
{
    private EmbeddingResult()
    {
    }

    /// <summary>The vector; empty when <see cref="Error"/> is set.</summary>
    public ReadOnlyMemory<float> Vector { get; private init; }

    /// <summary>The tokens the model read, with its special tokens; 0 when unknown.</summary>
    public int Tokens { get; private init; }

    /// <summary>Why the text has no vector, or null. It never contains the text.</summary>
    public EngineMessage? Error { get; private init; }

    /// <summary>The device that computed the text, or failed at it; null when it is not known.</summary>
    public string? DeviceId { get; init; }

    /// <summary>
    /// The vector comes from a device whose vectors differ from those the index was built with (<see cref="DeviceVectorDecision.UseAndMark"/>).
    /// The engine does not store this: an application that wants to embed such passages again later records them.
    /// </summary>
    public bool Deviates { get; init; }

    /// <summary>
    /// The text failed in its first, batched attempt but then got a vector when it was tried alone, the way a failed batch is retried
    /// (<c>OnnxEmbeddingProvider</c>: "When a batch fails, its texts are tried one by one"). False when <see cref="Error"/> is set: a text
    /// that fails on its own retry too keeps its error, not this flag. An application that wants to know about a silently recovered partial
    /// failure checks this together with a null <see cref="Error"/>, for example to log or surface it.
    /// </summary>
    public bool RecoveredFromBatchFailure { get; init; }

    /// <summary>A computed vector.</summary>
    public static EmbeddingResult Success(ReadOnlyMemory<float> vector, int tokens = 0) =>
        vector.IsEmpty ? throw new ArgumentException("The vector is empty.", nameof(vector)) : new() { Vector = vector, Tokens = tokens };

    /// <summary>A text that could not be embedded.</summary>
    public static EmbeddingResult Failure(EngineMessage error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return new() { Error = error };
    }
}

/// <summary>Computes vectors with one model. Implementations are safe to call from several threads.</summary>
public interface IEmbeddingProvider
{
    /// <summary>The space of all vectors this provider returns. It never changes.</summary>
    VectorSpace Space { get; }

    /// <summary>Longer texts are cut to this many tokens.</summary>
    int MaxInputTokens { get; }

    /// <summary>How many passages one call should have to use the hardware well.</summary>
    int PreferredBatchSize { get; }

    /// <summary>
    /// Embeds texts; the results have the order of <paramref name="inputs"/>. A text that fails gets an
    /// <see cref="EmbeddingResult.Error"/> and does not affect the others. Throws <see cref="EmbeddingException"/> when the model cannot be
    /// used at all.
    /// </summary>
    ValueTask<IReadOnlyList<EmbeddingResult>> EmbedAsync(
        IReadOnlyList<string> inputs, EmbeddingPurpose purpose, CancellationToken cancellationToken = default);
}

/// <summary>
/// Host port that says where the files of an installed model are. The embedding packages do not install or download models.
/// <para>
/// The contract belongs to the embedding packages. <c>ContextIndex.Engine.Models</c> installs each verified model in the folder
/// <c>&lt;models folder&gt;/&lt;model id&gt;/</c>, where <c>FolderModelSource</c> of the package <c>ContextIndex.Engine.Embeddings.Onnx</c> finds
/// it. The Models package knows files and licences only. How a model is used (vector length, pooling, prefixes) stays with the embedding
/// provider. A host with other model folders implements the interface itself.
/// </para>
/// </summary>
public interface IEmbeddingModelSource
{
    /// <summary>The folder with the verified files of the model, or null when it is not installed.</summary>
    ValueTask<string?> FindModelFolderAsync(string modelId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Opens the model for loading, or returns null when it is not installed. Dispose the result when the model is loaded. A source over a
    /// folder that others can write compares the checksums here and keeps the files unchanged until then. Default: the folder of
    /// <see cref="FindModelFolderAsync"/>, neither checked nor held.
    /// </summary>
    async ValueTask<ModelFolderLease?> OpenModelAsync(string modelId, CancellationToken cancellationToken = default) =>
        await FindModelFolderAsync(modelId, cancellationToken) is { } folder ? new ModelFolderLease(folder) : null;
}

/// <summary>The folder of a model while it is loaded (<see cref="IEmbeddingModelSource.OpenModelAsync"/>).</summary>
/// <param name="folder">The folder with the files.</param>
/// <param name="checkedFiles">The files whose checksum was compared, relative with <c>/</c>; null when none is known.</param>
/// <param name="hold">What keeps the files unchanged; disposed with the lease.</param>
public sealed class ModelFolderLease(string folder, IReadOnlyCollection<string>? checkedFiles = null, IDisposable? hold = null) : IDisposable
{
    /// <summary>The folder with the files.</summary>
    public string Folder { get; } = folder;

    /// <summary>The files whose checksum was compared; null when the source knows no checksums. Load no other file then.</summary>
    public IReadOnlyCollection<string>? CheckedFiles { get; } = checkedFiles;

    /// <summary>Lets the files go. Afterwards an installer may replace them.</summary>
    public void Dispose() => hold?.Dispose();
}

/// <summary>An embedding model cannot be used, or an index has vectors of another model.</summary>
public sealed class EmbeddingException(EngineMessage message, Exception? innerException = null)
    : Exception(message.EnglishText, innerException), IEngineMessageException
{
    /// <summary>The message with its stable code.</summary>
    public EngineMessage EngineMessage { get; } = message;

    /// <inheritdoc/>
    public string ErrorCode => EngineMessage.Code;
}
