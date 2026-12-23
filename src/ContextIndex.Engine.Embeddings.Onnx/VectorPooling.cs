// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Embeddings.Onnx;

/// <summary>
/// The way from the token states of a model to one vector, as <see cref="OnnxEmbeddingProvider"/> computes it: <see cref="Pool"/>, then
/// <see cref="Finish"/>. For an application that runs the model itself.
/// </summary>
/// <remarks>It needs no native library. Every method checks its arguments and leaves them unchanged.</remarks>
public static class VectorPooling
{
    /// <summary>The vector of one text: the states of its tokens reduced to one, neither cut nor normalised.</summary>
    /// <param name="pooling">
    /// How. <see cref="EmbeddingPooling.Model"/> is refused: such a model returns the vector itself, which goes to <see cref="Finish"/> directly.
    /// </param>
    /// <param name="states">The output of the model, <c>[rows, paddedLength, dimensions]</c>. The real tokens of a row come first, then the padding.</param>
    /// <param name="row">The place of the text in the batch.</param>
    /// <param name="paddedLength">The tokens of every row, padding included.</param>
    /// <param name="tokens">The real tokens of this text: the length of what <see cref="IEmbeddingTokenizer.Encode"/> returned.</param>
    /// <param name="dimensions">The values per token.</param>
    /// <exception cref="ArgumentException">An argument is out of range, or <paramref name="states"/> is not a whole number of rows with this row in it.</exception>
    public static float[] Pool(EmbeddingPooling pooling, ReadOnlySpan<float> states, int row, int paddedLength, int tokens, int dimensions)
    {
        if (pooling is not (EmbeddingPooling.Mean or EmbeddingPooling.Cls or EmbeddingPooling.LastToken))
        {
            throw new ArgumentOutOfRangeException(nameof(pooling), pooling, "Only the mean, the first and the last token can be pooled here.");
        }
        ArgumentOutOfRangeException.ThrowIfNegative(row);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(paddedLength);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(tokens);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(tokens, paddedLength);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(dimensions);
        // As long: the product of two sizes can be larger than an int. Once a row fits, every later position does, too.
        var rowLength = (long)paddedLength * dimensions;
        if (states.Length % rowLength != 0)
        {
            throw new ArgumentException("The states are not a whole number of rows of this size.", nameof(states));
        }
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(row, states.Length / rowLength);
        return PoolingMath.Pool(pooling, states, row, paddedLength, tokens, dimensions);
    }

    /// <summary>
    /// The finished vector: the first <paramref name="dimensions"/> values, then normalised. Null for a vector that cannot be used, because its
    /// length is zero or not finite: all values are zero, one is not a number or infinite, or they are too small or too large to compute with.
    /// </summary>
    /// <param name="vector">The pooled vector. It is copied.</param>
    /// <param name="dimensions">The values to keep. Fewer than all only for a model that was trained for shorter vectors.</param>
    /// <param name="normalization">What happens to the values that are kept.</param>
    /// <exception cref="ArgumentException">An argument is out of range.</exception>
    public static float[]? Finish(ReadOnlySpan<float> vector, int dimensions, EmbeddingNormalization normalization)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(dimensions);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(dimensions, vector.Length);
        if (normalization is not (EmbeddingNormalization.None or EmbeddingNormalization.L2))
        {
            throw new ArgumentOutOfRangeException(nameof(normalization), normalization, "Unknown normalisation.");
        }
        return PoolingMath.Finish(vector[..dimensions].ToArray(), dimensions, normalization);
    }

    /// <summary>
    /// The cosine of the angle between two vectors, from -1 to 1 apart from rounding; they need not be normalised. 0 when one of them is all
    /// zero, otherwise not a number when a value is not finite.
    /// </summary>
    /// <param name="first">A vector.</param>
    /// <param name="second">A vector of the same length.</param>
    /// <exception cref="ArgumentException">The vectors are empty or have different lengths.</exception>
    public static double CosineSimilarity(ReadOnlySpan<float> first, ReadOnlySpan<float> second)
    {
        if (first.IsEmpty)
        {
            throw new ArgumentException("The vector is empty.", nameof(first));
        }
        if (first.Length != second.Length)
        {
            throw new ArgumentException("The vectors have different lengths.", nameof(second));
        }
        return PoolingMath.Cosine(first, second);
    }
}
