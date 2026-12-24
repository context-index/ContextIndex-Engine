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
    /// another number of vectors or none, other lengths, or a value that is not a number. A pair with a vector that is all zero is left out: it stands
    /// for a text the tokenizer of the model cannot encode. When no pair is left, they cannot be compared.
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
        var smallest = double.PositiveInfinity;
        foreach (var (a, b) in stored.Zip(current))
        {
            if (a.Length != b.Length || a.IsEmpty)
            {
                return 0;
            }
            if (!a.Span.ContainsAnyExcept(0f) || !b.Span.ContainsAnyExcept(0f))
            {
                continue;
            }
            // A value that is not a number wins over every other one.
            smallest = Math.Min(smallest, PoolingMath.Cosine(a.Span, b.Span));
        }
        return double.IsFinite(smallest) ? smallest : 0;
    }

    /// <summary>
    /// The token ids of the texts. A text the tokenizer has no tokens for is left out: that says nothing about the texts of the application, which
    /// get their own errors.
    /// </summary>
    /// <param name="tokenizer">The tokenizer of the model.</param>
    /// <param name="maxTokens">The longest input of the model.</param>
    /// <param name="storedOnly">Only the texts whose vectors are stored; the others are not looked at.</param>
    /// <exception cref="EmbeddingException">The tokenizer fails in a way it does not have for a text: its file is damaged.</exception>
    internal static EncodedProbes Encode(IEmbeddingTokenizer tokenizer, int maxTokens, bool storedOnly = false)
    {
        var encoded = new List<int[]>();
        var places = new int?[Texts.Length];
        var (start, count) = (storedOnly ? Stored : ..).GetOffsetAndLength(Texts.Length);
        for (var i = start; i < start + count; i++)
        {
            try
            {
                encoded.Add(tokenizer.Encode(Texts[i], maxTokens));
                places[i] = encoded.Count - 1;
            }
            catch (Exception exception) when (exception is InvalidDataException or ArgumentException)
            {
                // See above. These are the two errors IEmbeddingTokenizer.Encode has for a text.
            }
            catch (Exception exception) when (EmbeddingTokenizer.IsInvalidFile(exception))
            {
                throw EmbeddingTokenizer.InvalidFile(exception);
            }
        }
        return new EncodedProbes([.. encoded], places[Stored], count - encoded.Count, count);
    }
}

/// <summary>The probe texts a tokenizer can encode.</summary>
/// <param name="Texts">Their token ids.</param>
/// <param name="Stored">The place in <paramref name="Texts"/> of each text whose vector is stored; null for one that is left out.</param>
/// <param name="Skipped">How many were left out.</param>
/// <param name="Total">How many were asked for.</param>
internal sealed record EncodedProbes(int[][] Texts, int?[] Stored, int Skipped, int Total)
{
    /// <summary>At least one of the stored texts is there, so a device can be compared with an index.</summary>
    public bool Comparable => Stored.Any(place => place is not null);

    /// <summary>What was left out; null when nothing was.</summary>
    public EngineMessage? Problem => Skipped == 0
        ? null
        : EngineMessage.Create(EngineMessageCodes.EmbeddingProbeTextsFailed, ("Failed", Skipped), ("Total", Total));

    /// <summary>The vectors to store, out of those of <see cref="Texts"/>. Zeros for a text that was left out, so the others keep their places.</summary>
    public float[]?[] StoredOf(float[]?[] vectors, int dimensions) =>
        [.. Stored.Select(place => place is { } index ? vectors[index] : new float[dimensions])];
}
