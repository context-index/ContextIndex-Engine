// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Embeddings.Onnx;

/// <summary>
/// Texts of an application and the vectors a device computed for them earlier: what an application with a device check of its own has kept, so
/// that the engine can continue it (<see cref="OnnxEmbeddingOptions.ImportedProbes"/>) or compare a device with it
/// (<see cref="OnnxEmbeddingSession.CheckDevice"/>). It is copied and does not change.
/// </summary>
/// <remarks>It needs no native library.</remarks>
public sealed class EmbeddingProbeRecord
{
    /// <summary>The most texts of a record: every device computes all of them at a load.</summary>
    public const int MaxTexts = 64;

    /// <summary>Creates a record.</summary>
    /// <param name="texts">
    /// The texts exactly as the tokenizer got them, with the prefix of the model when the application had added it: the engine adds none. 1 to
    /// <see cref="MaxTexts"/>.
    /// </param>
    /// <param name="vectors">
    /// The finished vectors in the order of the texts, each computed alone, without the other texts in its batch. All have the length of the
    /// vector space.
    /// </param>
    /// <exception cref="ArgumentException">
    /// There is no text or too many, a text is null, the numbers of texts and vectors differ, or a vector is empty, has another length than the
    /// others, is all zero or has a value that is not finite.
    /// </exception>
    public EmbeddingProbeRecord(IReadOnlyList<string> texts, IReadOnlyList<ReadOnlyMemory<float>> vectors)
    {
        ArgumentNullException.ThrowIfNull(texts);
        ArgumentNullException.ThrowIfNull(vectors);
        string[] copiedTexts = [.. texts];
        float[][] copiedVectors = [.. vectors.Select(vector => vector.ToArray())];
        if (copiedTexts.Length is 0 or > MaxTexts || copiedTexts.Contains(null))
        {
            throw new ArgumentException($"A record has 1 to {MaxTexts} texts, none of them null.", nameof(texts));
        }
        if (copiedVectors.Length != copiedTexts.Length)
        {
            throw new ArgumentException("A record has one vector for each text.", nameof(vectors));
        }
        if (copiedVectors.Any(vector => vector.Length == 0 || vector.Length != copiedVectors[0].Length || !vector.All(float.IsFinite) || vector.All(value => value == 0)))
        {
            throw new ArgumentException("A vector is empty, has another length than the first one, is all zero or has a value that is not finite.", nameof(vectors));
        }
        Texts = Array.AsReadOnly(copiedTexts);
        Vectors = Array.AsReadOnly(Array.ConvertAll(copiedVectors, vector => new ReadOnlyMemory<float>(vector)));
    }

    /// <summary>The texts.</summary>
    public IReadOnlyList<string> Texts { get; }

    /// <summary>The vectors in the order of the texts.</summary>
    public IReadOnlyList<ReadOnlyMemory<float>> Vectors { get; }

    /// <summary>
    /// Compares the vectors of two records of the same texts, for example those of two devices. It opens no device.
    /// </summary>
    /// <param name="other">A record of the same texts in the same order, with vectors of the same length.</param>
    /// <exception cref="ArgumentException">The texts or the lengths of the vectors differ, so the numbers would say nothing about the devices.</exception>
    public EmbeddingCosines CompareWith(EmbeddingProbeRecord other)
    {
        ArgumentNullException.ThrowIfNull(other);
        if (!Texts.SequenceEqual(other.Texts, StringComparer.Ordinal))
        {
            throw new ArgumentException("The records have different texts.", nameof(other));
        }
        if (Vectors[0].Length != other.Vectors[0].Length)
        {
            throw new ArgumentException("The vectors of the records have different lengths.", nameof(other));
        }
        return Compare(other.Vectors.Select(vector => (ReadOnlyMemory<float>?)vector));
    }

    /// <summary>The cosines with vectors in the order of the texts and of the same length; null, a vector that cannot be used, counts 0.</summary>
    internal EmbeddingCosines Compare(IEnumerable<ReadOnlyMemory<float>?> current) => EmbeddingCosines.Of(
        [.. Vectors.Zip(current, (stored, vector) => vector is { } usable ? PoolingMath.Cosine(stored.Span, usable.Span) : 0)])!;

    /// <summary>The token ids of the texts; null when the tokenizer cannot encode one of them, so the record was made with another one.</summary>
    internal int[][]? Encode(IEmbeddingTokenizer tokenizer, int maxTokens)
    {
        try
        {
            return [.. Texts.Select(text => tokenizer.Encode(text, maxTokens))];
        }
        catch (Exception exception) when (EmbeddingTokenizer.IsInvalidFile(exception))
        {
            return null;
        }
    }
}
