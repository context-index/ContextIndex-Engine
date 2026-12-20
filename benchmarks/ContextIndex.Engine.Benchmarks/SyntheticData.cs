// Copyright (c) 2026 Husam Ebish. Part of ContextIndex Engine.
// Licensed under the ContextIndex Engine Source Available License 1.0. See LICENSE.md.
// SPDX-FileCopyrightText: 2026 Husam Ebish
// SPDX-License-Identifier: LicenseRef-ContextIndex-Engine-1.0
using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using ContextIndex.Engine.Embeddings;
using ContextIndex.Engine.Sources;

namespace ContextIndex.Engine.Benchmarks;

/// <summary>
/// Vectors computed from the hash of the text, so that no model is needed and the time of one is not part of any number. Random: independent
/// directions, the hardest case for the ranking, because all scores are close together. Clustered: 200 groups of similar directions,
/// closer to what a model returns.
/// </summary>
internal sealed class SyntheticEmbeddings : IEmbeddingProvider
{
    public const int Dimensions = 384;

    private const int Clusters = 200;
    private const float Spread = 0.6f;

    private readonly float[][]? _centres;

    public SyntheticEmbeddings(string set)
    {
        _centres = set switch
        {
            "random" => null,
            "clustered" => [.. Enumerable.Range(0, Clusters).Select(i => Direction(new Random(i)))],
            _ => throw new ArgumentException("Unknown set of vectors: " + set, nameof(set)),
        };
        Space = new VectorSpace("synthetic-" + set, "1", Dimensions, EmbeddingPooling.Mean, EmbeddingNormalization.L2);
    }

    public VectorSpace Space { get; }

    public int MaxInputTokens => 512;

    public int PreferredBatchSize => 256;

    public ValueTask<IReadOnlyList<EmbeddingResult>> EmbedAsync(
        IReadOnlyList<string> inputs, EmbeddingPurpose purpose, CancellationToken cancellationToken = default)
    {
        var results = new EmbeddingResult[inputs.Count];
        for (var i = 0; i < results.Length; i++)
        {
            results[i] = EmbeddingResult.Success(Vector(inputs[i]));
        }
        return ValueTask.FromResult<IReadOnlyList<EmbeddingResult>>(results);
    }

    public float[] Vector(string text)
    {
        var seed = BinaryPrimitives.ReadInt32LittleEndian(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
        var random = new Random(seed);
        var vector = Direction(random);
        if (_centres is not null)
        {
            var centre = _centres[random.Next(Clusters)];
            for (var i = 0; i < vector.Length; i++)
            {
                vector[i] = centre[i] + Spread * vector[i];
            }
            Normalize(vector);
        }
        return vector;
    }

    /// <summary>A direction from the uniform distribution on the sphere.</summary>
    private static float[] Direction(Random random)
    {
        var vector = new float[Dimensions];
        for (var i = 0; i < vector.Length; i += 2)
        {
            var radius = Math.Sqrt(-2 * Math.Log(1 - random.NextDouble()));
            var (sin, cos) = Math.SinCos(2 * Math.PI * random.NextDouble());
            vector[i] = (float)(radius * cos);
            vector[i + 1] = (float)(radius * sin);
        }
        Normalize(vector);
        return vector;
    }

    private static void Normalize(float[] vector)
    {
        var norm = (float)Math.Sqrt(vector.Sum(value => (double)value * value));
        for (var i = 0; i < vector.Length; i++)
        {
            vector[i] /= norm;
        }
    }
}

/// <summary>
/// Documents made when they are read, with exactly ten passages of about 1,350 characters each (English, Arabic and German in turn): for the
/// measurements that need a number of passages, not files.
/// </summary>
internal sealed class PassageConnector(int passages) : ISourceConnector
{
    public const int PassagesPerDocument = 10;

    public string Id => "benchmark";

    public ValueTask<SourceScan> ScanAsync(CancellationToken cancellationToken = default) => ValueTask.FromResult(new SourceScan(
        [.. Enumerable.Range(0, passages / PassagesPerDocument).Select(i => new SourceEntry(i.ToString("D7", CultureInfo.InvariantCulture), "1"))]));

    public ValueTask<SourceContent> ReadAsync(SourceEntry entry, CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(SourceContent.FromText(TextOf(int.Parse(entry.Key, CultureInfo.InvariantCulture))));

    public static string TextOf(int number)
    {
        var random = new Random(number);
        var vocabulary = Vocabulary.All[number % 3];
        // Plain text is cut at the last blank line before 2,400 characters: one paragraph fits, two never do.
        return string.Join("\n\n", Enumerable.Range(0, PassagesPerDocument).Select(_ => vocabulary.Paragraph(random, 1_250)));
    }
}
