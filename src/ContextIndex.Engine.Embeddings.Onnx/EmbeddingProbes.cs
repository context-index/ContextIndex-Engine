// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0

namespace ContextIndex.Engine.Embeddings.Onnx;

/// <summary>
/// The probe vectors of an index: the vectors of three short texts that an <see cref="IProbeVectorStore"/> keeps, to find out whether a device
/// computes the same vectors as the one that made the index. <see cref="OnnxEmbeddingSession.ComputeProbes"/> computes them.
/// </summary>
/// <remarks>It needs no native library.</remarks>
public static class EmbeddingProbes
{
    /// <summary>The version of the stored probes; a change of <see cref="Texts"/> or <see cref="Stored"/> needs a new one.</summary>
    private const string Version = "p1";

    /// <summary>The texts a device computes when a model is loaded.</summary>
    internal static readonly string[] Texts =
    [
        "x",
        "How is an order placed?",
        "Bestellungen werden erst nach der Zahlungsbestätigung versendet; die Rückgabefrist beträgt dreißig Tage.",
        "تُشحن الطلبات بعد تأكيد الدفع.",
        "SELECT o.id, o.total FROM orders o JOIN customers c ON c.id = o.customer_id WHERE c.country = 'CH' ORDER BY o.total DESC;",
    ];

    /// <summary>The texts whose vectors are stored: one sentence each in English, German and Arabic.</summary>
    internal static readonly Range Stored = 1..4;

    /// <summary>
    /// The key of the probe vectors in an <see cref="IProbeVectorStore"/>: the one <see cref="OnnxEmbeddingProvider.ProbeKey"/> has for a model
    /// with this space.
    /// </summary>
    /// <param name="space">The space of the vectors, for example <see cref="OnnxEmbeddingModel.Space"/>.</param>
    public static string KeyFor(VectorSpace space)
    {
        ArgumentNullException.ThrowIfNull(space);
        return $"{space.Id}|{Version}";
    }

    /// <summary>
    /// The smallest cosine between the vectors of the same text; the provider refuses a device below 0.99. 0 when they cannot be compared:
    /// another number of vectors or none, other lengths, or a value that is not a number.
    /// </summary>
    /// <param name="stored">The vectors of the store.</param>
    /// <param name="current">The vectors of the device, from <see cref="OnnxEmbeddingSession.ComputeProbes"/>.</param>
    public static double Compare(IReadOnlyList<ReadOnlyMemory<float>> stored, IReadOnlyList<ReadOnlyMemory<float>> current)
    {
        ArgumentNullException.ThrowIfNull(stored);
        ArgumentNullException.ThrowIfNull(current);
        if (stored.Count == 0 || stored.Count != current.Count)
        {
            return 0;
        }
        var smallest = stored.Zip(current, (a, b) => a.Length != b.Length ? 0 : PoolingMath.Cosine(a.Span, b.Span)).Min();
        return double.IsNaN(smallest) ? 0 : smallest;
    }

    /// <summary>The token ids of the texts in this range.</summary>
    /// <exception cref="EmbeddingException">The tokenizer cannot encode them: its file is damaged.</exception>
    internal static int[][] Encode(IEmbeddingTokenizer tokenizer, int maxTokens, Range texts)
    {
        try
        {
            return [.. Texts[texts].Select(text => tokenizer.Encode(text, maxTokens))];
        }
        catch (Exception exception) when (EmbeddingTokenizer.IsInvalidFile(exception))
        {
            throw EmbeddingTokenizer.InvalidFile(exception);
        }
    }
}
