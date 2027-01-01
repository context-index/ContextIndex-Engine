// Copyright (c) 2026-2027 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026-2027 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

using System.Numerics.Tensors;

namespace ContextIndex.Engine.Embeddings.Onnx;

/// <summary>Pooling, cutting and normalisation of model outputs.</summary>
internal static class PoolingMath
{
    /// <summary>
    /// Pools row <paramref name="row"/> of a <c>[rows, paddedLength, dimensions]</c> output whose first <paramref name="tokens"/>
    /// positions are real tokens.
    /// </summary>
    public static float[] Pool(EmbeddingPooling pooling, ReadOnlySpan<float> states, int row, int paddedLength, int tokens, int dimensions)
    {
        var offset = row * paddedLength * dimensions;
        var vector = new float[dimensions];
        switch (pooling)
        {
            case EmbeddingPooling.Cls:
                states.Slice(offset, dimensions).CopyTo(vector);
                break;
            case EmbeddingPooling.LastToken:
                states.Slice(offset + (tokens - 1) * dimensions, dimensions).CopyTo(vector);
                break;
            case EmbeddingPooling.Mean:
                for (var token = 0; token < tokens; token++)
                {
                    TensorPrimitives.Add(vector, states.Slice(offset + token * dimensions, dimensions), vector);
                }
                TensorPrimitives.Divide(vector, tokens, vector);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(pooling), pooling, "The model pools itself.");
        }
        return vector;
    }

    /// <summary>
    /// Keeps the first <paramref name="dimensions"/> values and normalises them. Null when the result contains a value that is not finite, or,
    /// without <paramref name="allowZero"/>, has no direction (all zero): that combination is always a real bug (a driver or a model file that
    /// fails silently), never a deliberate zero vector, so it is refused whatever <paramref name="allowZero"/> says.
    /// </summary>
    public static float[]? Finish(float[] vector, int dimensions, EmbeddingNormalization normalization, bool allowZero = false)
    {
        if (dimensions < vector.Length)
        {
            vector = vector[..dimensions];
        }
        var norm = TensorPrimitives.Norm(vector);
        if (!float.IsFinite(norm))
        {
            return null;
        }
        if (norm == 0)
        {
            return allowZero ? vector : null;
        }
        if (normalization == EmbeddingNormalization.L2)
        {
            TensorPrimitives.Divide(vector, norm, vector);
        }
        return vector;
    }

    public static double Cosine(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
    {
        double dot = 0, squaresA = 0, squaresB = 0;
        for (var i = 0; i < a.Length; i++)
        {
            dot += (double)a[i] * b[i];
            squaresA += (double)a[i] * a[i];
            squaresB += (double)b[i] * b[i];
        }
        return squaresA == 0 || squaresB == 0 ? 0 : dot / Math.Sqrt(squaresA * squaresB);
    }
}
